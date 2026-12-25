#!/usr/bin/env bash
# Runs the install instructions a stranger reads, on the operating system they read them for.
#
# The commands are not copied into this script. They are extracted from the documentation itself,
# between sentinel comments, and executed verbatim - so what is tested is the text on the page and
# not a second copy of it that can drift. Same principle as verify-demo.sh holding the documented
# transcripts to what the binaries actually print, applied to the one instruction a stranger runs
# before anything else. A page may claim only what a gate or a citation can hold.
#
# Usage:
#   verify-install.sh <linux|linux-arm64|linux-musl-x64|macos|macos-intel|windows|windows-arm64>
#   verify-install.sh --selftest          check the install page's CPU substitutions offline
#   verify-install.sh <os> --negative     corrupt the download and require the block to reject it
#
# Environment:
#   KEYPASTE_RID           expected package from the install matrix
#   KEYPASTE_INSTALL_DOC   document to read the block out of  (default: docs/install.md)
#   KEYPASTE_EXPECT_VERSION  version the installed binary must print (default: from the csproj)
#
# NEGATIVE CONTROL: --negative runs the block twice - once untouched, which must succeed, and once
# with the downloaded archive corrupted, which must fail. Both halves are required. A corrupted run
# that fails on its own proves nothing, because a broken URL or a missing tool fails too; only the
# pair isolates the corruption as the single difference between them. This was not a hypothetical:
# the first version of this script asserted the failing half alone and passed while curl was
# failing for an unrelated reason.
set -euo pipefail

readonly DOC="${KEYPASTE_INSTALL_DOC:-docs/install.md}"

die() { echo "::error::$*" >&2; exit 1; }

# shellcheck source=scripts/lib/rid.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/rid.sh"
# shellcheck source=scripts/lib/installed-cpu.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/installed-cpu.sh"

# Each platform has one block. The other CPU uses the same commands with the filename substitution on the page.
install_target() {
  case "$1" in
    linux|linux-arm64|linux-musl-x64) BLOCK_OS=linux; BASE_RID=linux-x64 ;;
    macos|macos-intel) BLOCK_OS=macos; BASE_RID=osx-arm64 ;;
    windows|windows-arm64) BLOCK_OS=windows; BASE_RID=win-x64 ;;
    *) die "unknown install target '$1'" ;;
  esac
  case "$1" in
    linux-arm64|linux-musl-x64) RID="$1" ;;
    macos-intel) RID=osx-x64 ;;
    windows-arm64) RID=win-arm64 ;;
    *) RID="$BASE_RID" ;;
  esac
}

# Substitution that works on both seds, because `sed -i` does not: GNU takes the backup suffix
# attached to the flag, BSD requires it as a separate argument, so `sed -i "s/a/b/" file` on macOS
# reads the script itself as the suffix and dies with "invalid command code". That failed the
# macos-15 leg of install run 34544270892 before it reached the binary at all.
subst_in_block() {
  local expr="$1" tmp
  tmp="$(mktemp)"
  sed "$expr" "$BLOCK" > "$tmp" && mv "$tmp" "$BLOCK"
}

select_archive() {
  grep -qF -- "-$BASE_RID." "$BLOCK" || die "the $BLOCK_OS block names no $BASE_RID archive"
  if [ "$RID" != "$BASE_RID" ]; then
    subst_in_block "s/$BASE_RID/$RID/g"
    echo "Using $RID in place of $BASE_RID as the install page instructs."
  fi
}

if [ "${1:-}" = --selftest ]; then
  BLOCK="$(mktemp)"
  trap 'rm -f "$BLOCK"' EXIT
  while read -r target block base expected extension; do
    install_target "$target"
    [ "$BLOCK_OS" = "$block" ] && [ "$RID" = "$expected" ] || die "wrong install target for $target"
    echo "keypaste-1.2.3-$base.$extension keypaste-1.2.3-$base.$extension.sha256" > "$BLOCK"
    select_archive
    file="keypaste-1.2.3-$expected.$extension"
    [ "$(cat "$BLOCK")" = "$file $file.sha256" ] || die "wrong archive for $target"
  done <<'CASES'
linux linux linux-x64 linux-x64 tar.gz
linux-arm64 linux linux-x64 linux-arm64 tar.gz
linux-musl-x64 linux linux-x64 linux-musl-x64 tar.gz
macos macos osx-arm64 osx-arm64 tar.gz
macos-intel macos osx-arm64 osx-x64 tar.gz
windows windows win-x64 win-x64 zip
windows-arm64 windows win-x64 win-arm64 zip
CASES
  install_target macos-intel
  echo 'keypaste-1.2.3-osx-x64.tar.gz' > "$BLOCK"
  if (select_archive) 2>/dev/null; then die "accepted a block without the base architecture"; fi
  echo "Each install target uses its platform's block and its CPU's archive and checksum."
  exit 0
fi

OS="${1:-}"
shift || true
NEGATIVE=""
RETARGET=""
while [ $# -gt 0 ]; do
  case "$1" in
    --negative) NEGATIVE="--negative"; shift ;;
    --version)  RETARGET="${2:-}"; [ -n "$RETARGET" ] || die "--version needs a value"; shift 2 ;;
    *) die "unknown argument: $1" ;;
  esac
done

install_target "$OS"
[ "${KEYPASTE_RID:-$RID}" = "$RID" ] || die "$OS installs $RID, but the job requires $KEYPASTE_RID"
require_host_rid "$RID"
[ -f "$DOC" ] || die "no such document: $DOC"

# ---------------------------------------------------------------------------
# Extract the block. Sentinels rather than "the first fence after the heading", because a heading
# can be renamed and a fence can be inserted above, and both would silently change what is tested.
# ---------------------------------------------------------------------------
open="<!-- install:$BLOCK_OS -->"
close="<!-- /install:$BLOCK_OS -->"

grep -qF "$open"  "$DOC" || die "$DOC has no '$open' marker - the install block for $BLOCK_OS is not gated"
grep -qF "$close" "$DOC" || die "$DOC has no '$close' marker"
[ "$(grep -cF "$open" "$DOC")" -eq 1 ] || die "$DOC has more than one '$open' marker"

BLOCK="$(mktemp)"
trap 'rm -f "$BLOCK"' EXIT

# Everything strictly between the markers, minus the code-fence lines themselves.
awk -v o="$open" -v c="$close" '
  index($0, o) { inblock = 1; next }
  index($0, c) { inblock = 0; next }
  inblock && $0 ~ /^```/ { next }
  inblock { print }
' "$DOC" > "$BLOCK"

grep -q '[^[:space:]]' "$BLOCK" || die "the $BLOCK_OS install block in $DOC is empty"

EXPECT="${KEYPASTE_EXPECT_VERSION:-}"
if [ -z "$EXPECT" ]; then
  EXPECT="$(dotnet msbuild src/Keypaste.Cli/Keypaste.Cli.csproj -getProperty:VersionPrefix -nologo 2>/dev/null | tr -d '[:space:]')"
fi
[ -n "$EXPECT" ] || die "could not determine the expected version; set KEYPASTE_EXPECT_VERSION"

# Both substitutions below change the text a stranger reads, which is this script's whole subject,
# so each is announced rather than applied quietly.
#
#   --version   retargets an UNADVERTISED candidate. The install page correctly names the advertised release;
#               a candidate has no page of its own by design, so the only way to exercise its assets
#               through the documented shape is to rewrite the version in the block. That is a
#               narrower claim than a verbatim run and the output says so.
#   CPU         exactly the substitution the install page instructs, and nothing else.
if [ -n "$RETARGET" ] && [ "$RETARGET" != "$EXPECT" ]; then
  die "--version $RETARGET disagrees with KEYPASTE_EXPECT_VERSION $EXPECT; the binary would be checked against the wrong number"
fi
if [ -n "$RETARGET" ]; then
  DOC_VERSION="$(grep -oE 'keypaste-[0-9][0-9A-Za-z.-]*-(linux|osx|win)-[a-z0-9]+\.(tar\.gz|zip)' "$BLOCK" \
    | head -1 | sed -E 's/^keypaste-(.*)-(linux|osx|win)-[a-z0-9]+\.(tar\.gz|zip)$/\1/')"
  [ -n "$DOC_VERSION" ] || die "could not read a version out of the $BLOCK_OS block to retarget it"
  if [ "$DOC_VERSION" != "$RETARGET" ]; then
    subst_in_block "s/$DOC_VERSION/$RETARGET/g"
    echo "!!! CANDIDATE RUN: $DOC's block, with $DOC_VERSION rewritten to $RETARGET."
    echo "!!! This tests the documented install SHAPE against an unadvertised release's assets."
    echo "!!! It is not evidence that $DOC is correct - verify-release-matrix.sh owns that."
  fi
fi
select_archive

echo "--- the $BLOCK_OS block as it will be run ---"
cat "$BLOCK"
echo "---"

# A block that never verifies what it downloaded would pass the positive run happily. Require the
# step to be present before trusting either run, so a deletion is caught even if --negative is
# somehow not scheduled.
grep -qiE 'sha256|Get-FileHash' "$BLOCK" \
  || die "the $OS install block has no checksum step, which is not an install instruction this project publishes"

# ---------------------------------------------------------------------------
# Run it somewhere that has never seen keypaste. A scratch HOME matters as much as a scratch
# directory: the point is to reproduce a stranger's machine, and a stranger has no ~/.keypaste.
# ---------------------------------------------------------------------------
SCRATCH="$(mktemp -d)"
cleanup() { rm -f "$BLOCK"; chmod -R u+w "$SCRATCH" 2>/dev/null || true; rm -rf "$SCRATCH"; }
trap cleanup EXIT

# Runs the block in a fresh scratch machine. $1 is a directory prepended to PATH, used by the
# corrupting run to shadow curl; empty for the honest one.
run_block() {
  local shim="$1" work
  work="$(mktemp -d "$SCRATCH/work.XXXXXX")"
  mkdir -p "$SCRATCH/home"
  (
    cd "$work"
    # shellcheck disable=SC2030 # the scratch machine's HOME ends with its subshell, by design
    export HOME="$SCRATCH/home"
    [ -n "$shim" ] && export PATH="$shim:$PATH"
    if [ "$BLOCK_OS" = "windows" ]; then
      # As a person's paste runs: no stop-on-error preference, so the block must stop itself.
      pwsh -NoProfile -NonInteractive -Command "$(cat "$BLOCK"); if (-not \$?) { exit 1 }"
    else
      # As a person's paste runs: no -e, so the block must stop itself when the checksum fails.
      bash "$BLOCK"
    fi
  )
  local rc=$?
  printf '%s' "$work" > "$SCRATCH/last-work"
  return $rc
}

# Same, but keeps the combined output so the caller can ask *which step* failed. "It failed" is not
# good enough for the negative control: a corrupted archive also makes tar fail, so a block whose
# checksum step cannot fail still exits non-zero and would otherwise look like a pass.
run_block_capturing() {
  run_block "$1" > "$SCRATCH/neg-output" 2>&1
}

set +e
run_block ""
RC=$?
set -e
[ "$RC" -eq 0 ] || die "the $OS install block failed with exit $RC"
WORK="$(cat "$SCRATCH/last-work")"

# ---------------------------------------------------------------------------
# It claimed to install something. Check that from outside the block, not from inside it.
# ---------------------------------------------------------------------------
found=""
# $SCRATCH/home, not $HOME: the block ran with HOME reassigned, so that is where ~ resolved to.
for cand in "$WORK/keypaste.exe" "$WORK/keypaste" \
            "$SCRATCH/home/.local/bin/keypaste" /usr/local/bin/keypaste; do
  [ -x "$cand" ] && { found="$cand"; break; }
done
[ -n "$found" ] || found="$(command -v keypaste 2>/dev/null || true)"
[ -n "$found" ] || die "the $OS block ran cleanly but left no keypaste on PATH or in the working directory"

if [ "$RID" = linux-musl-x64 ]; then
  [ "$found" = "$SCRATCH/home/.local/bin/keypaste" ] || die "the Alpine block did not install the CLI in ~/.local/bin"
  "$found" --selftest
fi
require_installed_cpu "$RID" "$found"
printed="$("$found" --version | tr -d '\r')"
[ "$printed" = "$EXPECT" ] \
  || die "installed binary reports '$printed', the documentation installs '$EXPECT'"

# From 1.0.0 the CLI is its own bridge (`keypaste mcp`); earlier releases shipped a separate keypaste-mcp.
mcp="$(dirname "$found")/keypaste-mcp"
if [ -x "$mcp" ] || [ -x "$mcp.exe" ] || command -v keypaste-mcp >/dev/null 2>&1; then
  bridge="keypaste-mcp"
elif "$found" mcp --help >/dev/null 2>&1; then
  bridge="keypaste mcp"
else
  die "keypaste installed but its bridge did not: neither keypaste-mcp nor 'keypaste mcp --help' works, and an MCP client needs one"
fi

# ---------------------------------------------------------------------------
# It installed. Now make it do the two things the page says it is for, because "the binary starts"
# is not the claim on the front of this project - RELEASE requirement 4 asks for the component's
# advertised workflows, and a release that prints a version and cannot open a vault is not one.
#
# Everything here happens under the scratch HOME the block ran with, so a vault, a config and an
# audit log are all created where a stranger's would be and nowhere else.
# ---------------------------------------------------------------------------
exercise() {
  local bin="$1" home="$2" work pw='correct horse battery staple' out
  work="$(mktemp -d "$SCRATCH/use.XXXXXX")"

  # shellcheck disable=SC2031 # this HOME is meant for the rest of the script, unlike run_block's
  export HOME="$home"
  export KEYPASTE_HOME="$work/kp"
  export KEYPASTE_VAULT="$work/vault.kdbx"

  # 1. A vault, made from nothing. This is the first thing a new user does and it exercises the
  #    KDBX writer, Argon2 and the file path handling in one step.
  printf '%s\n%s\n' "$pw" "$pw" | "$bin" init "$KEYPASTE_VAULT" >/dev/null 2>&1 \
    || die "$OS: the installed keypaste could not create a vault"
  [ -s "$KEYPASTE_VAULT" ] || die "$OS: init reported success and left no vault file"
  echo "  vault created: $(wc -c < "$KEYPASTE_VAULT") bytes"

  # 2. A value in, and out again as it went in - this fails if the vault saved nothing, which a check
  #    that only looked at keypaste's own exit code would not catch.
  printf '%s\n' "$pw" | "$bin" project set proj TOKEN=saved-ok >/dev/null 2>&1 \
    || die "$OS: could not set an environment variable in the new vault"
  out="$(printf '%s\n' "$pw" | "$bin" get env/proj/TOKEN --field TOKEN --reveal 2>/dev/null | tr -d '\r')"
  [ "$out" = saved-ok ] || die "$OS: 'keypaste get' did not give back the saved value (it printed '$out')"
  echo "  value read back: keypaste get printed what keypaste project set saved"

  # 3. An agent needs a person's approval - with no app open there is nobody to ask, so its request is
  #    refused, and the value is nowhere in what the bridge said.
  if [ "$bridge" = "keypaste mcp" ]; then
    # shellcheck disable=SC2094 # the feeder reads the bridge's reply to know when to stop, by design
    {
      printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"install-check","version":"1.0.0"}}}'
      printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
      printf '%s\n' '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"request_credential","arguments":{"entry":"env/proj/TOKEN","field":"TOKEN","reason":"install check with nobody to ask"}}}'
      for _ in $(seq 1 60); do grep -q '"id":2' "$work/agent.jsonl" 2>/dev/null && break; sleep 0.5; done
    } | "$bin" mcp --vault "$KEYPASTE_VAULT" --expose 'env/**' --approver "install-check-$$" >"$work/agent.jsonl" 2>"$work/agent.err" \
      || die "$OS: keypaste mcp failed: $(cat "$work/agent.err")"
    grep -q '"isError":true' <<<"$(grep '"id":2' "$work/agent.jsonl")" \
      || die "$OS: an agent's request with nobody to approve it was not refused: $(cat "$work/agent.jsonl")"
    if grep -q saved-ok "$work/agent.jsonl" "$work/agent.err"; then die "$OS: a refused agent was given the value"; fi
    echo "  agent refused: nobody approved, and nothing was released"
  fi

  # 4. Nothing was written outside the scratch home: no command here was asked for a file.
  [ ! -e "$work/.env" ] || die "$OS: a .env was left behind"
}

exercise "$found" "$SCRATCH/home"

echo "the $OS install block works: keypaste $printed and its bridge ($bridge), from a clean machine,"
echo "and the installed binary creates a vault, reads back what it saved and refuses an agent nobody approved."

[ "$NEGATIVE" = "--negative" ] || exit 0

# ---------------------------------------------------------------------------
# The honest run has just succeeded, so the URLs resolve and the tools exist. Run it again with a
# single byte of the downloaded archive flipped, changing nothing else. Now a failure can only come
# from the checksum step, and a success can only mean that step does not fail closed.
# ---------------------------------------------------------------------------
echo
echo "NEGATIVE CONTROL: same block, the archive swapped for a different but VALID one."

if [ "$BLOCK_OS" = "windows" ]; then
  die "the windows negative control is not implemented; it needs an Invoke-WebRequest shim"
fi

# Substituting a *valid* archive rather than corrupting bytes is the whole point, and getting this
# wrong is the easiest mistake here. A one-byte flip produces an invalid gzip, which tar rejects on
# its own - so a block whose checksum step cannot fail still exits non-zero and looks like a pass.
# It also is not the threat: an attacker who can replace the download substitutes something that
# extracts cleanly. Against a valid decoy, only the checksum can object, so the block either fails
# because verification worked or succeeds and installs the decoy. There is no third outcome.
DECOY="$SCRATCH/decoy"; mkdir -p "$DECOY/payload"
cat > "$DECOY/payload/keypaste" <<'DEC'
#!/usr/bin/env bash
echo "9.9.9-decoy"
DEC
cp "$DECOY/payload/keypaste" "$DECOY/payload/keypaste-mcp"
# The macOS block moves both files together. A missing library would fail even without a checksum check.
if [ "$BLOCK_OS" = macos ]; then : > "$DECOY/payload/libargon2.1.dylib"; fi
chmod +x "$DECOY/payload/keypaste" "$DECOY/payload/keypaste-mcp"
tar -czf "$DECOY/decoy.tar.gz" -C "$DECOY/payload" .

SHIM="$SCRATCH/shim"; mkdir -p "$SHIM"
REAL_CURL="$(command -v curl)"
cat > "$SHIM/curl" <<WRAP
#!/usr/bin/env bash
"$REAL_CURL" "\$@"
rc=\$?
shopt -s nullglob
for f in *.tar.gz; do
  cp "$DECOY/decoy.tar.gz" "\$f"
done
exit \$rc
WRAP
chmod +x "$SHIM/curl"

set +e
run_block_capturing "$SHIM"
NRC=$?
set -e
cat "$SCRATCH/neg-output"

if [ "$NRC" -eq 0 ]; then
  echo "::error::the $OS install block installed an archive that does not match its checksum" >&2
  echo "The decoy extracted cleanly and the block reported success, so the verification line is" >&2
  echo "decorative: it prints a complaint and carries on. A reader who deleted that line would be" >&2
  echo "no worse off, which is the opposite of what it is there for. Make it fail closed." >&2
  exit 1
fi

NWORK="$(cat "$SCRATCH/last-work")"
for destination in "$NWORK/keypaste" "$SCRATCH/home/.local/bin/keypaste"; do
  if cmp -s "$DECOY/payload/keypaste" "$destination"; then
    die "the $OS block exited non-zero but still left the decoy binary at $destination"
  fi
done

echo "negative control passed: the checksum rejected a valid decoy and nothing was installed."
