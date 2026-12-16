#!/usr/bin/env bash
# Proves docs/demo.md and docs/keepass-and-agents.md still describe the binaries as they actually are.
#
# Everything else in the suite checks behaviour. This checks a document against that behaviour, and
# nothing in-process can: what goes stale is a Markdown transcript, which no unit test reads.
# docs/demo.md is the marketing, and the first thing a
# stranger does with a demo page is type it in - so a page that has quietly drifted costs more than
# no page at all.
#
# It stands in for Claude with the same scripted JSON-RPC client verify-approval-e2e.sh uses. That
# is a transport, not an agent: it decides nothing and chooses no wording, it sends exactly the
# calls the page says Claude sends, so that everything keypaste renders is fully determined. What
# is proved here is the terminal's half: the app's prompt is a window, not a transcript, and
# verify-approval-e2e.sh answers it. Claude's half is proved by a person running the demo,
# deliberately not automated.
#
# NEGATIVE CONTROL: this script fails if scripts/demo/deploy.sh exits zero with no STRIPE_KEY set,
# if it exits non-zero with one, if any of the key beyond its masked prefix and suffix reaches its
# output, if a request with the vault open in no app returns the credential or does not say to open
# keypaste, if the credential reaches the audit log, if the rendered `keypaste log` table header differs from
# either page's, if either committed fixture is missing or not executable, if an option the page
# tells you to type is absent from the shipped usage text, or if `keypaste generate` stops saying
# that what it prints is not stored. Removing any one of those leaves a script that passes while the page it defends has
# gone wrong. These checks must never be skipped or soft-passed.
set -euo pipefail

readonly MASTER='ci-demo-master-pw'
readonly SECRET='sk_test_EXAMPLE_ONLY_not_a_real_key_0000'
readonly MASKED='sk_test_...0000'
readonly PROJECT='demo'
readonly KEY='STRIPE_KEY'
readonly ENTRY='env/demo/STRIPE_KEY'
readonly REASON='deploy the billing service to staging'
readonly LABEL='claude-code'

readonly DOC='docs/demo.md'
readonly FIXTURE='scripts/demo/deploy.sh'

# Every page that reproduces the log table, and is therefore held to what the binaries print.
# Adding a page here costs nothing; leaving one out is how a transcript rots.
# docs/keepass-and-agents.md is here because a public page is exactly where a stale transcript
# survives longest.
readonly TRANSCRIPT_PAGES='docs/demo.md docs/keepass-and-agents.md'

# shellcheck source=scripts/lib/common.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/common.sh"
DIE_FILES='OUT ERR'
require jq

CLI="$(keypaste_bin)"

WORK="$(mktemp -d)"
mkdir -p "$WORK/home"
KEYPASTE_HOME="$(native "$WORK/home")"
export KEYPASTE_HOME
readonly VAULT="$WORK/vault.kdbx"
# The log in the owner's home, where the bridges here write too.
readonly AUDIT="$WORK/home/audit.jsonl"
PIPE="keypaste-demo-$$-$(date +%s)"
readonly PIPE

cleanup() { rm -rf "$WORK"; }
trap cleanup EXIT

# Asserts a line appears in the page exactly as the binaries produced it. `grep -F -x` on a
# stripped line: the page indents nothing inside its output blocks, so an exact match is the
# right test, and a substring match would let a truncated transcript pass.
in_doc() {
  local line="$1" what="$2" file="${3:-$DOC}"
  grep -qFx -- "$line" "$file" || die "$what is not in $file as the binaries print it: |$line|"
}

# ------------------------------------------------------------ 0. the committed files are usable
# The -x check is not decoration: scripts/verify-log-chain.sh shipped without its mode bit and was
# skipped on two operating systems before anybody noticed.
for page in $TRANSCRIPT_PAGES; do
  [ -f "$page" ] || die "$page is missing"
done
[ -x "$FIXTURE" ] || die "$FIXTURE is missing or not executable (git update-index --chmod=+x)"

# --------------------------------------------------------------- A. the fixture, and its masking
OUT="$WORK/deploy-refuse.txt"
set +e
( unset STRIPE_KEY; "$FIXTURE" ) >"$OUT" 2>&1
refused=$?
set -e

[ "$refused" -eq 1 ] || die "the deploy fixture exited $refused with no STRIPE_KEY set; it must refuse"

while IFS= read -r line; do
  [ -n "$line" ] || continue
  in_doc "$line" "the fixture's refusal"
done <"$OUT"

OUT="$WORK/deploy-ok.txt"
set +e
STRIPE_KEY="$SECRET" "$FIXTURE" >"$OUT" 2>&1
deployed=$?
set -e

[ "$deployed" -eq 0 ] || die "the deploy fixture exited $deployed with STRIPE_KEY set; it must succeed"
grep -qF "$SECRET" "$OUT" && die "the deploy fixture printed the whole credential"
grep -qF "$MASKED" "$OUT" || die "the deploy fixture did not print the masked form the page shows"

while IFS= read -r line; do
  [ -n "$line" ] || continue
  in_doc "$line" "the fixture's output"
done <"$OUT"

# A short key is one where a prefix and a suffix would be most of it, so none of it may be shown.
OUT="$WORK/deploy-short.txt"
STRIPE_KEY='abc123' "$FIXTURE" >"$OUT" 2>&1
grep -q 'abc123' "$OUT" && die "the deploy fixture showed part of a key too short to mask"

# ------------------------------------------------------------------- a vault with the sentinel in
printf '%s\n%s\n' "$MASTER" "$MASTER" | "$CLI" init "$VAULT" >/dev/null \
  || die "could not create the demo vault"

# A project variable, as the page makes it, which an agent with no settings of its own can see.
project_var "$CLI" "$VAULT" "$MASTER" "$PROJECT" "$KEY" "$SECRET" || die "could not store the demo credential"

ask() {
  local id="$1" out="$2" err="$3"
  : >"$out"
  # shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
  {
    printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"claude-code","version":"2.0.0"}}}'

    # Wait for the initialize *response* before saying anything else, which is what a real client
    # does and what the protocol requires. Writing all three messages at once races: the client's
    # name arrives with initialize and the server reads it off the handshake, so a tools/call that
    # overtakes it is answered for "an unnamed agent" and the dialog no longer matches the page.
    # That is not hypothetical - it was observed failing on macOS in release run 30319209914 while
    # the same commit passed on the other three platforms.
    for _ in $(seq 1 100); do
      grep -q '"id":1' "$out" 2>/dev/null && break
      sleep 0.1
    done

    printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    printf '%s\n' "{\"jsonrpc\":\"2.0\",\"id\":$id,\"method\":\"tools/call\",\"params\":{\"name\":\"request_credential\",\"arguments\":{\"entry\":\"$ENTRY\",\"field\":\"$KEY\",\"reason\":\"$REASON\"}}}"
    await_replies 8 "$out" "$id" || true
  } | "$CLI" mcp --vault "$VAULT" --audit-log "$AUDIT" --approver "$PIPE" --client-label "$LABEL" \
        >"$out" 2>"$err" || die "keypaste mcp exited non-zero"

  grep -q '"id":1' "$out" || die "keypaste mcp never answered initialize"
}

# ------------------------------------------------- B. with the vault open in no app, nothing comes back
# The page's "When it goes differently" row: the bridge refuses, says to open keypaste, and logs the denial.
OUT="$WORK/no-app-stdout.txt"
ERR="$WORK/no-app-stderr.txt"
ask 2 "$OUT" "$ERR"

jq -e 'select(.id == 2) | .result.isError == true' <"$OUT" >/dev/null \
  || die "a request with the vault open in no app was not refused"
grep -q "$SECRET" "$OUT" && die "a request with the vault open in no app returned the credential"
jq -e 'select(.id == 2) | .result.content[0].text | startswith("keypaste: DENIED. Nobody can approve this right now")' <"$OUT" >/dev/null \
  || die "the refusal no longer starts as $DOC quotes it"
grep -q 'open keypaste to answer' "$OUT" || die "the refusal does not say to open keypaste"

[ -f "$AUDIT" ] || die "no audit log was written"
grep -q '"decision":"denied"' "$AUDIT" || die "the refusal was not recorded as denied"
grep -q "$SECRET" "$AUDIT" && die "the audit log contains the credential"

grep -qF 'keypaste: DENIED. A person read this request and said no.' "$DOC" \
  || die "$DOC does not show what the agent is told when a person says no"

# ------------------------------------------------------------------------------ E. the payoff table
OUT="$WORK/log.txt"
"$CLI" log --audit-log "$AUDIT" >"$OUT" 2>&1 || die "keypaste log exited non-zero over its own log"

header="$(grep -m1 'time (UTC)' "$OUT" | tr -d '\r')"
[ -n "$header" ] || die "keypaste log printed no table header"
for page in $TRANSCRIPT_PAGES; do
  in_doc "$header" "the log table's header row" "$page"
done

# The gutter is what makes this worth asserting: AuditText pads a one-character column onto every
# row, so a transcript pasted without it is wrong in a way that is invisible to the eye.
row="$(grep -m1 "$ENTRY" "$OUT" | tr -d '\r')"
[ -n "$row" ] || die "keypaste log did not show the released entry"
case "$row" in
  '  '*) : ;;
  *) die "keypaste log's rows no longer start with the two-space gutter the page shows" ;;
esac

grep -q "$SECRET" "$OUT" && die "keypaste log printed the credential"

"$CLI" log verify --audit-log "$AUDIT" >"$WORK/verify.txt" 2>&1 \
  || die "keypaste log verify did not find its own log intact"

# ------------------------------------------------------- F. the options the page tells you to type
"$CLI" log --help     >"$WORK/log-help.txt"     2>&1 || true
"$CLI" mcp --help     >"$WORK/mcp-help.txt"     2>&1 || true

for opt in --since --denied --agent; do
  grep -q -- "$opt" "$WORK/log-help.txt" || die "keypaste log no longer offers $opt, which $DOC mentions"
done
for opt in --vault --client-label --expose; do
  grep -q -- "$opt" "$WORK/mcp-help.txt" || die "keypaste mcp no longer offers $opt, which $DOC tells you to configure"
done

# The generator options docs/FEATURES.md names, and the verb FEATURES says stores nothing: the same
# principle as TRANSCRIPT_PAGES, applied to the options the pages spell out. set --help lists only
# --generate and points to generate --help, which lists the flags that shape it.
"$CLI" set --help      >"$WORK/set-help.txt"      2>&1 || true
"$CLI" generate --help >"$WORK/generate-help.txt" 2>&1 || true

grep -q -- --generate "$WORK/set-help.txt" || die "keypaste set no longer offers --generate, which docs/FEATURES.md names"
grep -q -- 'keypaste generate --help' "$WORK/set-help.txt" || die "keypaste set --help no longer points to keypaste generate --help, which docs/FEATURES.md says it does"
for opt in --length --no-upper --no-lower --no-digits --no-symbols --symbols --exclude --no-lookalikes --min-digits --min-symbols --rules --site --words --separator --capitalize --number; do
  grep -q -- "$opt" "$WORK/generate-help.txt" || die "keypaste generate no longer offers $opt, which docs/FEATURES.md names"
done
grep -q 'not stored' "$WORK/generate-help.txt"   || die "keypaste generate no longer says what it prints is not stored, which docs/FEATURES.md promises"

echo "ok: the demo's fixture behaves as docs/demo.md prints it, a request with the vault open in no"
echo "ok: app released nothing and said to open keypaste, and the log table matches the pages. Claude's"
echo "ok: half of the demo is not checked here and cannot be: what a model chooses to do is not a thing"
echo "ok: a gate can hold."
