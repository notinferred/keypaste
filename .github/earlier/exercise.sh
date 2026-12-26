#!/usr/bin/env bash
# exercise.sh <rid> <published app dmg> <branch app dmg> <output-dir>: rules a person sets in the published 1.0.2 app, then this
# branch's app in its place, and what each AI tool's own connection is answered before and after. A made-up vault, on a hosted runner.
set -euo pipefail
RID="$1" EARLIER="$2" LATER="$3" OUT="$4"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
HERE="$ROOT/.github/earlier"
[ "${CI:-}" = true ] || { echo 'only on a hosted runner'; exit 1; }
mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"; : > "$OUT/facts.jsonl"; : > "$OUT/driver.jsonl"
. "$ROOT/scripts/lib/desktop-drive.sh"
. "$ROOT/scripts/lib/desktop-checks.sh"
. "$ROOT/scripts/lib/macos-install.sh"
MASTER='EarlierRulesMaster47d'
VAULT="$HOME/made-up/earlier.kdbx"
HOME_DIR="$HOME/.keypaste"
APP=/Applications/keypaste.app
KP="$APP/Contents/MacOS/keypaste"
CURSOR="$HOME/.cursor/mcp.json"
CODE="$HOME/Library/Application Support/Code/User/mcp.json"
OLD_PROMPT='keypaste: an agent is asking for a credential, in earlier'

say() { printf '\n== %s\n' "$*"; }
must() { say "$1"; act "$@" && { step "$OUT" "$1"; return 0; }; step "$OUT" "$1"; look "$1-refused"; echo "::error::$1 could not be done"; app_stop; exit 1; }
look() { drive screenshot "$OUT/$1.png" 2>&1 | tail -1 || true; drive tree "$1" 2>&1 | tail -1 || true; }
kp() { printf '%s\n' "$MASTER" | "$KP" "$@" --vault "$VAULT"; }
ask() { python3 "$HERE/mcp-ask.py" "$1" "$2" "$HERE/$3.json" "$4" "$OUT/$5.jsonl" 2>> "$OUT/$5.err" | tee -a "$OUT/$5.txt"; }
rules() { find "$HOME_DIR/agents" -type f -name '*.toml' -print -exec cat {} \; 2>/dev/null || true; }
unlock() {
  drive focus id:Password && drive type "$MASTER" && drive key Return || return 1
  if drive wait id:UpgradeNow 5 > /dev/null 2>&1; then drive invoke id:UpgradeNow || return 1; echo 'the vault was upgraded'; fi
  # The signed app offers to unlock with this Mac's password from then on, in the system's own window; a person who doesn't want that cancels it.
  for _ in 1 2 3 4 5 6; do
    if drive wait id:LockButton 8 > /dev/null 2>&1; then break; fi
    screencapture -x "$OUT/system-window.png" || true
    osascript -e 'tell application "System Events" to get name of every process whose visible is true' || true
    osascript -e 'tell application "System Events" to key code 53' || true
  done
  drive wait id:LockButton 30 || return 1
  if drive wait id:SkipTour 3 > /dev/null 2>&1; then drive invoke id:SkipTour; fi
}
lock() { drive invoke id:LockButton && drive wait id:Password 30; }
start() { app_start "$APP" "$OUT/app-$1" && drive window 120; }
segment() { drive click "id:RuleChoice[$1]"; }
# An Allow asks in the page before it holds. A page drawn again after the last change drops the question, so it is pressed again as a person would.
allow_segment() {
  for try in 1 2 3; do
    segment "$1" || return 1
    if drive wait id:ConfirmGrant 6; then return 0; fi
    look "allow-try-$try"
  done
  drive invoke "id:RuleChoice[$1]" && drive wait id:ConfirmGrant 6
}

say 'the published app'
mac_install "$EARLIER" "$APP"
"$APP/Contents/MacOS/keypaste-app" --version | tee "$OUT/version-before.txt"
"$KP" --version
mkdir -p "$(dirname "$VAULT")" "$HOME_DIR" "$(dirname "$CURSOR")" "$(dirname "$CODE")"
printf '{}\n' > "$CURSOR"; printf '{}\n' > "$CODE"
printf '%s\n%s\n' "$MASTER" "$MASTER" | "$KP" init "$VAULT"
printf '%s\n%s\n' "$MASTER" login-password-1 | "$KP" set web/Login --username u --url https://example.test --notes memo-line-1 --vault "$VAULT"
printf '%s\n%s\n' "$MASTER" eu-west-9 | "$KP" set web/Login --field Region --plain --vault "$VAULT"
printf '%s\n%s\n' "$MASTER" second-password-1 | "$KP" set web/Other --notes other-memo-1 --vault "$VAULT"
printf '%s\n' "$MASTER" | "$KP" project set shop API_KEY=dev-value-1 --vault "$VAULT"
printf '%s\n' "$MASTER" | "$KP" project set shop API_KEY=prod-value-1 --stage prod --vault "$VAULT"
"$KP" use "$VAULT" || true
printf '[[vault]]\npath = "%s"\nopened_at = "%s"\n' "$VAULT" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$HOME_DIR/recent.toml"
"$KP" setup --tool cursor,vscode --yes --vault "$VAULT"
cat "$CURSOR" "$CODE"

must start-before start before
agree_if_asked || true
must unlock-before unlock
must agents-before go RailAgentActivity
must every-agent drive invoke id:OpenEveryAgent
look every-agent-before
# Three segments a kind, in the page's order: passwords, custom fields, environment variables.
must passwords-block segment 3
must variables-block segment 9
must custom-allow allow_segment 5
must custom-confirm drive invoke id:ConfirmGrant
must keeps-always drive click 'Until I remove it'
look every-agent-set
must cursor-page drive select Cursor
drive check id:PerKind on > "$OUT/per-kind.txt" 2>&1 || drive invoke id:PerKind >> "$OUT/per-kind.txt" 2>&1 || drive click 'Per category…' >> "$OUT/per-kind.txt" 2>&1 || drive click id:PerKind >> "$OUT/per-kind.txt" 2>&1 || true
cat "$OUT/per-kind.txt"; look cursor-page-open
must notes-menu drive click 'id:KindAsks[7]'
must notes-block drive click Block
look cursor-page-set
rules | tee "$OUT/rules-before.toml"

say 'what 1.0.2 answers'
echo 'Cursor:'; ask "$CURSOR" mcpServers before-cursor 15 before-cursor
echo 'VS Code, whose notes a person always allows:'
ask "$CODE" servers before-code 60 before-code &
asking=$!
must prompt drive --window "$OLD_PROMPT" window 60
drive --window "$OLD_PROMPT" screenshot "$OUT/prompt-before.png" || true
sleep 3
must always drive --window "$OLD_PROMPT" invoke id:AlwaysAllow
wait "$asking"
rules | tee "$OUT/rules-before.toml"
must lock-1 lock; must unlock-2 unlock; must lock-2 lock
rules > "$OUT/rules-locked.toml"
app_stop

say "this branch's app in its place"
mac_quit
mac_trash "$APP"
mac_install "$LATER" "$APP"
"$APP/Contents/MacOS/keypaste-app" --version | tee "$OUT/version-after.txt"
must start-after start after
say 'while the vault is still locked'
ask "$CURSOR" mcpServers after-locked 12 after-locked
sleep 3
rules > "$OUT/rules-after-start.toml"
if cmp -s "$OUT/rules-locked.toml" "$OUT/rules-after-start.toml"; then echo 'the rules file is as 1.0.2 left it'; else echo 'the rules file changed while locked'; fi
must unlock-after unlock
rules | tee "$OUT/rules-after.toml"
must agents-after go RailAgentActivity
look agents-after
must all-agents drive invoke id:OpenAllAgents; sleep 1; look all-agents-after
must cursor-after drive select Cursor; sleep 1; look cursor-after
must code-after drive select 'VS Code'; sleep 1; look code-after
say 'what this branch answers'
echo 'Cursor:'; ask "$CURSOR" mcpServers after-cursor 60 after-cursor
echo 'VS Code:'; ask "$CODE" servers after-code 60 after-code
say 'locked and unlocked again'
must lock-3 lock; must unlock-3 unlock
echo 'Cursor:'; ask "$CURSOR" mcpServers after-cursor 60 again-cursor
say 'a tool connected only now'
mkdir -p "$HOME/Library/Application Support/Claude"
printf '{}\n' > "$HOME/Library/Application Support/Claude/claude_desktop_config.json"
"$KP" setup --tool claude-desktop --yes --vault "$VAULT" || true
ask "$HOME/Library/Application Support/Claude/claude_desktop_config.json" mcpServers after-new 60 after-new || true
go RailAgentActivity || true; look agents-new
app_stop

say 'verdict'
python3 "$HERE/verdict.py" "$OUT"
