#!/usr/bin/env bash
# Proves the shipped approval flow works end to end, across two real processes.
#
# Everything else in the suite runs the approver and the bridge inside one test host. Here the app's
# own authority, held by tests/Keypaste.AppDriver as the app composes it, unlocks a real vault in one
# process, a real `keypaste mcp` asks it over a real named pipe from another, and a person's click on
# the app's own prompt window, drawn on a headless display, decides what comes back.
# "The credential crosses a process boundary" is the premise of the entire architecture, and a
# premise nothing exercises is a premise nobody is checking.
#
# NEGATIVE CONTROL: this script fails if an approved request does not return the secret, if a
# refused one does, if the secret ever reaches the audit log, if a request is answered with no
# agent running, or if an answer's audit line does not name the session the agent unlocked. Removing any one of those checks leaves a script that passes while the flow is
# broken. These checks must never be skipped or soft-passed.
set -euo pipefail

readonly MASTER='ci-approval-master-pw'
readonly SECRET='SENTINEL-E2E-PASSWORD-7c31f9'
readonly ENTRY='env/ci/DEPLOY_KEY'

# One entry with two custom fields, each asked about by name, and the TOTP seeds and capitalized standard names refused.
readonly API_ENTRY='api/OpenAI'
readonly API_PASSWORD='SENTINEL-E2E-OPENAI-PASSWORD-2b8d41'
readonly API_KEY='SENTINEL-E2E-OPENAI-API-KEY-9e0c57'
readonly RECOVERY='SENTINEL-E2E-RECOVERY-CODES-4f6a13'
readonly DENIAL='Nobody was asked: ids must be password, username, url, notes, totp or the name of one of the item'\''s custom fields.'

# shellcheck source=scripts/lib/common.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/common.sh"
DIE_FILES='HOLD_OUT OUT ERR'
require jq

CLI="$(keypaste_bin)"

WORK="$(mktemp -d)"
mkdir -p "$WORK/home"
KEYPASTE_HOME="$(native "$WORK/home")"
export KEYPASTE_HOME
readonly VAULT="$WORK/vault.kdbx"
# The log in the owner's home, where the bridges here write too.
readonly AUDIT="$WORK/home/audit.jsonl"
PIPE="keypaste-e2e-$$-$(date +%s)"
readonly PIPE
export KEYPASTE_APPROVER="$PIPE"

# What the app and the bridge would write as temporary files lands here; short, since the app's socket is in it too.
SCRATCH="$(mktemp -d /tmp/kpe.XXXXXX)"
readonly SCRATCH
TMPDIR="$(native "$SCRATCH")" TMP="$(native "$SCRATCH")" TEMP="$(native "$SCRATCH")"
export TMPDIR TMP TEMP

ANSWERER_PID=""
cleanup() {
  # The app's home is in $WORK, which Windows will not remove while the app still holds it.
  if [ -n "$ANSWERER_PID" ]; then kill "$ANSWERER_PID" 2>/dev/null || true; fi
  hold_stop
  rm -rf "$WORK" "$SCRATCH"
}
trap cleanup EXIT

# ---------------------------------------------------------------- a vault with something in it
printf '%s\n%s\n' "$MASTER" "$MASTER" | "$CLI" init "$VAULT" >/dev/null \
  || die "could not create the vault"

printf '%s\n%s\n' "$MASTER" "$SECRET" | "$CLI" set "$ENTRY" --vault "$VAULT" >/dev/null \
  || die "could not store the test credential"

printf '%s\n%s\n' "$MASTER" "$API_PASSWORD" | "$CLI" set "$API_ENTRY" --vault "$VAULT" >/dev/null \
  || die "could not store the entry with custom fields"
printf '%s\n%s\n%s\n' "$MASTER" "$API_KEY" "$RECOVERY" \
  | "$CLI" set "$API_ENTRY" --field OPENAI_API_KEY --field 'Recovery codes' --vault "$VAULT" >/dev/null \
  || die "could not set the entry's custom fields"

# ------------------------------------------------------------------------------- no agent yet
# The ordinary state of a freshly spawned bridge, and it has to be a refusal that names the fix
# rather than a hang or a grant.
OUT="$WORK/no-agent-stdout.txt"
ERR="$WORK/no-agent-stderr.txt"

# shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
{
  printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"ci-probe","version":"1.0.0"}}}'
  printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
  printf '%s\n' "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"ask\",\"arguments\":{\"ids\":[\"$ENTRY#password\"],\"reason\":\"ci probe with no agent\"}}}"
  await_replies 5 "$OUT" 2 || true
} | "$CLI" mcp --vault "$VAULT" --expose 'env/**' --audit-log "$AUDIT" --approver "$PIPE" --client-label ci-probe \
      >"$OUT" 2>"$ERR" || die "keypaste mcp exited non-zero with no agent running"

jq -e 'select(.id == 2) | .result.isError == true' <"$OUT" >/dev/null \
  || die "with no agent running, the request was not refused"

grep -q 'open keypaste and unlock it' "$OUT" || die "the no-agent refusal does not say to open keypaste"
grep -q "$SECRET" "$OUT" && die "a credential was returned with no agent running"

# ------------------------------------------------------------------------------- the app holds it
# The app's authority unlocks with the master password, then a person answers each prompt window as it
# appears: Allow once, then Deny, then Allow once for the custom field, then Allow once for one run
# and Deny for the next. The second request comes from a new bridge, so a new connection, and is asked again.
hold_start "$MASTER" "$VAULT" "$WORK/app.txt" || die "the app driver did not hold the vault"
hold_connect ci-probe || die "could not connect ci-probe in the vault"
SESSION="$HOLD_SESSION"
(
  WAIT_SECONDS=90
  hold_answer '^agent-card client=' 1 once
  hold_answer '^agent-card client=' 2 deny
  hold_answer '^agent-card client=' 3 once
  hold_answer '^agent-card client=' 4 once
  hold_answer '^agent-card client=' 5 deny
) &
ANSWERER_PID=$!

ask() {
  local id="$1" out="$2" err="$3"
  # shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
  {
    printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"ci-probe","version":"1.0.0"}}}'
    printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    printf '%s\n' "{\"jsonrpc\":\"2.0\",\"id\":$id,\"method\":\"tools/call\",\"params\":{\"name\":\"ask\",\"arguments\":{\"ids\":[\"$ENTRY#password\"],\"reason\":\"ci approval probe\"}}}"
    await_replies 30 "$out" "$id" || true
  } | "$CLI" mcp --vault "$VAULT" --expose 'env/**' --audit-log "$AUDIT" --approver "$PIPE" --client-label ci-probe \
        >"$out" 2>"$err" || die "keypaste mcp exited non-zero"
}

# -------------------------------------------------------------------------------- the yes path
OUT="$WORK/approve-stdout.txt"
ERR="$WORK/approve-stderr.txt"
ask 2 "$OUT" "$ERR"

jq -e 'select(.id == 2) | .result.isError == false' <"$OUT" >/dev/null \
  || die "an approved request was reported as an error"

grep -q "$SECRET" "$OUT" || die "an approved request did not return the credential"

jq -e --arg s "$SECRET" 'select(.id == 2) | (.result.content[0].text | fromjson) == {status: "allowed", values: {password: $s}}' <"$OUT" >/dev/null \
  || die "the answer is not exactly the released value"

# -------------------------------------------------------------------------------- the no path
# A second bridge, so a second connection: the first one's process has
# gone.
OUT="$WORK/deny-stdout.txt"
ERR="$WORK/deny-stderr.txt"
ask 3 "$OUT" "$ERR"

jq -e 'select(.id == 3) | .result.content[0].text | startswith("The person denied this request")' <"$OUT" >/dev/null \
  || die "a refused request does not say that the person denied it"

grep -q "$SECRET" "$OUT" && die "a refused request returned the credential"

# ----------------------------------------------------------------------- one custom field, by name
# Allowed once at the agent's third prompt, released alone; every other name is refused by the bridge
# before anyone is asked, in the words the plan fixes.
ask_field() {
  local id="$1" field="$2" out="$3" err="$4" wait="$5"
  # shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
  {
    printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"ci-probe","version":"1.0.0"}}}'
    printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    jq -cn --argjson id "$id" --arg entry "$API_ENTRY" --arg field "$field" \
      '{jsonrpc:"2.0",id:$id,method:"tools/call",params:{name:"ask",arguments:{ids:[$entry + "#" + $field],reason:"ci custom field probe"}}}'
    await_replies "$wait" "$out" "$id" || true
  } | "$CLI" mcp --vault "$VAULT" --audit-log "$AUDIT" --approver "$PIPE" --client-label ci-probe --expose 'api/**' \
        >"$out" 2>"$err" || die "keypaste mcp exited non-zero"
}

OUT="$WORK/field-stdout.txt"
ERR="$WORK/field-stderr.txt"
ask_field 4 OPENAI_API_KEY "$OUT" "$ERR" 30

jq -e --arg s "$API_KEY" 'select(.id == 4) | .result.isError == false and (.result.content[0].text | fromjson).values == {OPENAI_API_KEY: $s}' \
  <"$OUT" >/dev/null || die "an approved OPENAI_API_KEY request did not return exactly its value"
for other in "$API_PASSWORD" "$RECOVERY" "$SECRET"; do
  grep -q "$other" "$OUT" && die "the custom-field release carried another field's value"
done

id=5
for field in otp TimeOtp-Secret TimeOtp-Secret-Base32 URL; do
  OUT="$WORK/refused-$id-stdout.txt"
  ERR="$WORK/refused-$id-stderr.txt"
  ask_field "$id" "$field" "$OUT" "$ERR" 3
  jq -e --arg t "$DENIAL" --argjson id "$id" 'select(.id == $id) | .result.isError == true and .result.content[0].text == $t' \
    <"$OUT" >/dev/null || die "a request for '$field' was not refused with the fixed denial"
  for value in "$API_PASSWORD" "$API_KEY" "$RECOVERY" "$SECRET"; do
    grep -q "$value" "$OUT" && die "a refused request for '$field' returned a value"
  done
  id=$((id + 1))
done

[ "$(grep -c '^agent-card client=' "$HOLD_OUT")" = 3 ] || die "the person was not asked exactly three times: a refused field reached a person"
grep -q '^agent-card client=.* says=OpenAI OPENAI_API_KEY from api;' "$HOLD_OUT" || die "the app's card did not name the item and its custom field"

# The run tool names the field beside its entry on the prompt, which the person's fourth answer allows and
# whose fifth denies, in that order since a refusal answers the same request for a minute. A run's command writes what
# it received, so a refused one leaves nothing.
mkdir -p "$WORK/project"
RUN_DIR="$(native "$(cd "$WORK/project" && pwd -P)")"
ask_run() { # ask_run <id> <variable> <reference> <out> <err>
  # shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
  {
    printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"ci-probe","version":"1.0.0"}}}'
    printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    jq -cn --argjson id "$1" --arg dir "$RUN_DIR" --arg name "$2" --arg reference "$3" \
      '{jsonrpc:"2.0",id:$id,method:"tools/call",params:{name:"run",arguments:{command:["sh","-c","printf %s \"$\($name)\" >received.txt; printf %s \"$\($name)\""],directory:$dir,env:{($name):$reference},reason:"ci custom field run probe"}}}'
    await_replies 30 "$4" "$1" || true
  } | "$CLI" mcp --vault "$VAULT" --audit-log "$AUDIT" --approver "$PIPE" --client-label ci-probe --expose 'api/**' \
        >"$4" 2>"$5" || die "keypaste mcp exited non-zero"
}
# The allowed run hands its command exactly the referenced field, in its environment alone: every temporary file of the
# app and the bridge would land in $SCRATCH (SECURITY.md law 4), and the agent reads the output with the value taken out.
# This check must never be skipped or soft-passed.
files_before="$(find "$SCRATCH" -type f | sort)"
OUT="$WORK/allowed-run-stdout.txt"
ERR="$WORK/allowed-run-stderr.txt"
ask_run 9 OPENAI_API_KEY 'kp:///api/OpenAI#OPENAI_API_KEY' "$OUT" "$ERR"

jq -e 'select(.id == 9) | .result.isError != true and (.result.content[0].text | split("\n")[0] | fromjson).exit == 0' <"$OUT" >/dev/null || die "an allowed run did not run its command"
[ "$(cat "$WORK/project/received.txt" 2>/dev/null)" = "$API_KEY" ] || die "the command did not receive exactly the referenced custom field"
files_after="$(find "$SCRATCH" -type f | sort)"
[ "$files_after" = "$files_before" ] || die "a run wrote files while it passed its values; law 4 says none: $files_after"
grep -qr "$API_KEY" "$SCRATCH" 2>/dev/null && die "a run left its value on disk"
for value in "$API_PASSWORD" "$API_KEY" "$RECOVERY"; do
  grep -q "$value" "$OUT" && die "an allowed run returned a value to the agent"
done
rm -f "$WORK/project/received.txt"

OUT="$WORK/denied-run-stdout.txt"
ERR="$WORK/denied-run-stderr.txt"
ask_run 10 OPENAI_API_KEY 'kp:///api/OpenAI#OPENAI_API_KEY' "$OUT" "$ERR"

jq -e 'select(.id == 10) | .result.content[0].text | startswith("The person denied this request")' <"$OUT" >/dev/null || die "a denied run does not say that the person denied it"
[ ! -e "$WORK/project/received.txt" ] || die "a denied run started its command"
grep -Eq '^agent-card client=.* says=To run .*with OpenAI OPENAI_API_KEY( as OPENAI_API_KEY)? from api ' "$HOLD_OUT" \
  || die "the run's prompt did not name the entry and its custom field"
for value in "$API_PASSWORD" "$API_KEY" "$RECOVERY"; do
  grep -q "$value" "$OUT" && die "a denied run returned a value"
done
wait "$ANSWERER_PID" || die "the person could not answer every prompt"
ANSWERER_PID=""

# A field keypaste never releases starts nothing, and nobody is asked.
OUT="$WORK/codes-run-stdout.txt"
ERR="$WORK/codes-run-stderr.txt"
ask_run 11 CODES 'kp:///api/OpenAI#Recovery%20codes' "$OUT" "$ERR"
jq -e 'select(.id == 11) | .result.isError == true' <"$OUT" >/dev/null || die "a run naming 'Recovery codes' was not refused"
[ ! -e "$WORK/project/received.txt" ] || die "a run naming 'Recovery codes' started its command"
grep -q "$RECOVERY" "$OUT" && die "a refused run returned the field it named"
[ "$(grep -c '^agent-card client=' "$HOLD_OUT")" = 5 ] || die "the person was not asked exactly twice about runs"

# ------------------------------------------------------------------------------- what was logged
[ -f "$AUDIT" ] || die "no audit log was written"

grep -q '"decision":"granted"' "$AUDIT" || die "the approval was not recorded as granted"
grep -q '"method":"prompt"'    "$AUDIT" || die "the approval was not recorded as coming from a person"
grep -q '"decision":"denied"'  "$AUDIT" || die "the refusal was not recorded as denied"
grep -q '"label":"ci-probe"'   "$AUDIT" || die "the operator-supplied client label was not recorded"

# The request with no agent reached no session; the agent's unlock wrote one signed marker, which lands among
# the lines as its writer gets to it, and the later answers came from its own gate, under the session it unlocked. Connecting
# the agent is the person's own change, on a line of its own.
jq -e -s --arg s "$SESSION" \
  '([.[] | select(.tool == "audit_unlocked")] | length == 1 and .[0].session == $s)
   and ([.[] | select(.tool == "access_change")] | length == 1 and .[0].actor == "person" and .[0].args.agent == "ci-probe")
   and ([.[] | select(.tool != "audit_unlocked" and .tool != "access_change")]
   | length == 11
   and .[0].decision == "denied" and .[0].method == "no-approver" and (.[0] | has("session") | not)
   and (.[1:4] | all(.method == "prompt" and .session == $s))
   and .[1].decision == "granted" and .[2].decision == "denied"
   and .[3].args.field == "OPENAI_API_KEY" and .[3].decision == "granted" and .[3].method == "prompt" and .[3].session == $s
   and (.[4:8] | all(.args.field == "invalid" and .method == "invalid-request" and .decision == "denied"))
   and .[8].tool == "run" and .[8].decision == "granted" and .[8].method == "prompt" and .[8].session == $s
   and .[9].tool == "run" and .[9].decision == "denied" and .[9].method == "prompt"
   and .[10].tool == "run" and .[10].decision == "denied" and .[10].method != "prompt")' \
  <"$AUDIT" >/dev/null \
  || { jq -c '[.tool, .method, .decision, .args.field, has("session")]' <"$AUDIT" >&2; die "the audit lines do not show a sessionless denial, the unlock marker and prompts of the app's session $SESSION, the custom field, four invalid fields, an allowed run, a denied one and one refused unasked"; }

# The one thing the log must never contain, on the one path where a credential existed to leak.
grep -q "$SECRET" "$AUDIT" && die "the audit log contains the released credential"
for value in "$API_PASSWORD" "$API_KEY" "$RECOVERY"; do
  grep -q "$value" "$AUDIT" && die "the audit log contains a custom-field entry's value"
  grep -q "$value" "$HOLD_OUT" && die "the app's prompt shows a custom-field entry's value"
done

# And the person really was shown who was asking and why, rather than being asked to approve a
# blank. This is the display half of THREATS.md T-2.
grep -q '^agent-card client=.* reason=.*ci approval probe' "$HOLD_OUT" || die "the agent's stated reason was not shown to the human"
grep -q "^agent-card client=.* says=$(basename "$ENTRY") from " "$HOLD_OUT"              || die "the entry was not shown to the human"

echo "ok: a person approved one request and refused another, across two real processes, and only the approved one released anything"
