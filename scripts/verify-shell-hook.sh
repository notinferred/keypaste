#!/usr/bin/env bash
# Proves the shipped shell hook loads a mapped folder's stage into a real interactive shell, on a real terminal, from a
# real `keypaste approve`, and keeps the values out of every place a shell writes: its trace, its history and the
# temporary directory (THREATS.md T-65, SECURITY.md law 4).
#
# Each shell runs under script(1), which gives it the terminal an interactive shell has; the hook refuses anything else.
# The person's answers reach `keypaste approve` on its standard input, `t` allowing a load in that terminal.
#
# NEGATIVE CONTROL: this fails if entering the folder loads nothing or the wrong value, if `keypaste stage` does not
# switch it, if a lock leaves it loaded or loses the earlier value, if a `-c` shell loads anything, or if a value shows
# in the trace, the history, the temporary directory or the audit log. bash must run; zsh runs where installed, and
# CI installs it. These checks must never be skipped or soft-passed.
#
# Usage:  scripts/verify-shell-hook.sh
# Env:    KEYPASTE_BIN  path to the keypaste binary  (default: the Release build)

set -euo pipefail

# shellcheck source=scripts/lib/common.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/common.sh"
DIE_PREFIX='verify-shell-hook: FAILED - '

require script
kp=$(keypaste_bin)
kp=$(cd "$(dirname "$kp")" && pwd -P)/$(basename "$kp")

readonly MASTER='shell-hook-gate-master-pw'
readonly DEV="sk_dev_'quoted' \"double\" \$(touch pwned) \`id\` 100%"
readonly STAGING='sk_staging_gate_5d02'
readonly EARLIER='earlier-gate-value'

# A short physical path: the approver's socket lives in TMPDIR, at most 104 characters on macOS, and the shell reports
# its directory with every link resolved.
work=$(cd "$(mktemp -d /tmp/kph.XXXXXX)" && pwd -P)
APPROVER_PID=""
cleanup() {
  if [ -n "$APPROVER_PID" ]; then kill "$APPROVER_PID" 2>/dev/null || true; wait "$APPROVER_PID" 2>/dev/null || true; fi
  rm -rf "$work"
}
trap cleanup EXIT

export TMPDIR="$work/tmp" KEYPASTE_HOME="$work/home" KEYPASTE_VAULT="$work/vault.kdbx" HOME="$work/user"
PATH="$(dirname "$kp"):$PATH"
unset CLAUDECODE CODEX_SANDBOX CODEX_SANDBOX_NETWORK_DISABLED
mkdir -p "$TMPDIR" "$KEYPASTE_HOME" "$HOME" "$work/acme/sub"

printf '%s\n%s\n' "$MASTER" "$MASTER" | "$kp" init "$KEYPASTE_VAULT" >/dev/null || die "could not create the vault"
printf '%s\n%s\n' "$MASTER" "$DEV" | "$kp" project set acme KP_SECRET >/dev/null || die "could not set dev"
printf '%s\n%s\n' "$MASTER" "$STAGING" | "$kp" project set --stage staging acme KP_SECRET >/dev/null || die "could not set staging"
printf '{"projects":[{"vault":"%s","project":"acme","directory":"%s"}]}\n' "$KEYPASTE_VAULT" "$work/acme" >"$KEYPASTE_HOME/projects.json"

# script(1)'s way of running one command line on a terminal of its own.
on_terminal() {
  if [ "$(uname -s)" = Darwin ]; then
    script -q /dev/null "$@"
  else
    local line="" word
    for word in "$@"; do line+="'${word//\'/\'\\\'\'}' "; done
    script -qfec "$line" /dev/null
  fi
}

type_slowly() {
  local line
  sleep 3
  while IFS= read -r line; do
    case "$line" in
      '@pause '*) sleep "${line#@pause }" ;;
      *) printf '%s\n' "$line"; sleep 1 ;;
    esac
  done <"$1"
  sleep 3
}

# The person allows each load the gate expects, in order; anything more would read the end of the input and deny.
start_approver() {
  mkfifo "$work/answers"
  "$kp" approve --approval-timeout 30 <"$work/answers" >/dev/null 2>"$work/approver.err" &
  APPROVER_PID=$!
  exec 7>"$work/answers"
  printf '%s\n' "$MASTER" >&7
  for _ in $(seq 1 100); do grep -q 'listening on' "$work/approver.err" && return 0; sleep 0.2; done
  die "keypaste approve never started listening: $(cat "$work/approver.err")"
}

stop_approver() {
  exec 7>&-
  kill "$APPROVER_PID" 2>/dev/null || true
  wait "$APPROVER_PID" 2>/dev/null || true
  APPROVER_PID=""
  rm -f "$work/answers"
}

check_shell() {
  local shell="$1" program; shift
  program=$(command -v "$shell")
  step "$shell"

  local rc_args=()
  case "$shell" in
    zsh)
      export ZDOTDIR="$HOME"
      # shellcheck disable=SC2016 # the startup file is for the shell under test to expand
      printf '%s\n' "PROMPT='%% '" 'HISTFILE=$ZDOTDIR/.zsh_history' 'SAVEHIST=100' 'HISTSIZE=100' 'eval "$(keypaste hook init zsh)"' >"$HOME/.zshrc"
      # -d skips the system's startup files, whose compinit on Ubuntu stops to ask about the scratch home.
      rc_args=(-d -i)
      ;;
    bash)
      export HISTFILE="$HOME/.bash_history"
      # shellcheck disable=SC2016 # the startup file is for the shell under test to expand
      printf '%s\n' "PS1='\$ '" 'eval "$(keypaste hook init bash)"' >"$HOME/.bashrc"
      rc_args=(--noprofile --rcfile "$HOME/.bashrc" -i)
      ;;
  esac

  start_approver
  local before
  # shellcheck disable=SC2012 # the names are only compared and shown, never used as paths
  before=$(ls -A "$TMPDIR" | sort)

  # A -c shell reads the same startup file and never reaches a prompt, so nothing loads and nobody is asked.
  on_terminal "$program" "${rc_args[@]}" -c "cd '$work/acme'; printf 'C<%s>\n' \"\${KP_SECRET-}\"" >"$work/$shell-c.out" </dev/null || true
  [ "$(grep -ao 'C<[^>]*>' "$work/$shell-c.out")" = 'C<>' ] || die "$shell -c loaded something: $(cat "$work/$shell-c.out")"
  [ "$(grep -c "\"keypaste hook $shell\"" "$KEYPASTE_HOME/audit.jsonl" 2>/dev/null || true)" -eq 0 ] || die "$shell -c asked the approver"

  printf 't\nt\n' >&7
  printf '%s\n' \
    "export KP_SECRET=$EARLIER" \
    "cd '$work/acme/sub'" \
    "printf 'V1<%s>\n' \"\$KP_SECRET\"" \
    'set -x' 'cd ..' 'set +x' \
    'keypaste stage staging' \
    "printf 'V2<%s>\n' \"\$KP_SECRET\"" \
    'keypaste lock' '@pause 5' 'true' '@pause 2' \
    "printf 'V3<%s>\n' \"\$KP_SECRET\"" \
    'exit' >"$work/$shell.in"
  # Typed a line at a time, as a shell drops what arrives before it first reads its terminal.
  type_slowly "$work/$shell.in" | on_terminal "$program" "${rc_args[@]}" >"$work/$shell.out" 2>&1 || true
  tr -d '\r' <"$work/$shell.out" >"$work/$shell.txt"

  grep -qF "V1<$DEV>" "$work/$shell.txt" || die "$shell: entering the folder did not load dev: $(cat "$work/$shell.txt")"
  grep -qF "V2<$STAGING>" "$work/$shell.txt" || die "$shell: keypaste stage did not load staging: $(cat "$work/$shell.txt")"
  grep -qF "V3<$EARLIER>" "$work/$shell.txt" || die "$shell: the lock did not unload and put the earlier value back: $(cat "$work/$shell.txt")"
  [ ! -e "$work/acme/pwned" ] && [ ! -e "$work/acme/sub/pwned" ] || die "$shell: a value ran as code"

  # The only lines holding a value are the gate's own; tracing the hook shows none.
  if grep -F -e 'sk_dev_' -e "$STAGING" "$work/$shell.txt" | grep -v -e 'V[12]<'; then
    die "$shell: a value showed outside the lines that print it"
  fi
  if grep -rlF -e 'sk_dev_' -e "$STAGING" "$HOME" "$TMPDIR" 2>/dev/null; then die "$shell: a value was written to a file"; fi
  # Nothing new: the approver's own sockets and pipes there come and go with it.
  local added
  # shellcheck disable=SC2012 # the names are only compared and shown, never used as paths
  added=$(comm -13 <(printf '%s\n' "$before") <(ls -A "$TMPDIR" | sort))
  [ -z "$added" ] || die "$shell: the temporary directory gained $added"

  stop_approver
  grep -F -e 'sk_dev_' -e "$STAGING" "$KEYPASTE_HOME/audit.jsonl" && die "$shell: a value reached the audit log"
  [ "$(grep -c "\"keypaste hook $shell\"" "$KEYPASTE_HOME/audit.jsonl" || true)" -ge 2 ] \
    || die "$shell: the loads were not recorded in the audit log"
  echo "ok: $shell loads on entering, switches stage, unloads on lock and keeps values out of trace, history and files"
}

require bash
check_shell bash
if command -v zsh >/dev/null 2>&1; then check_shell zsh; else echo "note: zsh is not installed here; CI installs it"; fi
echo "verify-shell-hook: PASSED"
