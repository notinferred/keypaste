#!/usr/bin/env bash
# Proves this computer's agent rules hold across processes only as the vault's owner sealed them.
#
# The vault's agent rules say what each agent gets without asking, and any program the person runs can write them, so the
# owner follows them only while the seal it wrote with the vault's key for this home holds. This gate drives the
# processes: the app's own authority holding the vault, as tests/Keypaste.AppDriver composes it with its prompt windows
# drawn on a headless display, a bridge asking for a value, and an agent connected in the vault as the person does on
# Agents. Every absence of a prompt is paired with a presence: the person answers exactly two prompts, both Deny, and
# nothing else, so a prompt that did appear unanswered withholds its value and a release nobody should have made fails
# the "nothing came back" checks too.
#
# NEGATIVE CONTROL: this script fails if an agent is asked about or released anything before it is connected in the vault,
# if one with no rules is released anything unasked, if connecting it is left unsealed or unrecorded, if a hand-edited
# Allow in the vault's rules releases anything unasked or the edit is written over, if the old policy.toml still grants, or
# if the secret reaches the audit log. These checks must never be skipped or soft-passed.
set -euo pipefail

readonly MASTER='ci-policy-master-pw'
readonly SECRET='SENTINEL-POLICY-DEPLOY-KEY-a91d3e'
readonly OTHER='SENTINEL-POLICY-OTHER-KEY-b02e4f'
readonly LABEL='ci-probe'
# Each project variable is an item of its own, env/<project>/<KEY>.
readonly PROJECT_ITEMS='env/ci'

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
# The vault's rules, agents/<vault>.toml in the home.
vault_rules() { local found=("$WORK/home/agents/"*.toml); [ -f "${found[0]}" ] && printf '%s' "${found[0]}"; }
readonly RETIRED="$WORK/home/policy.toml"
PIPE="keypaste-policy-$$-$(date +%s)"
readonly PIPE
export KEYPASTE_APPROVER="$PIPE"
cleanup() {
  # An app that outlives the script keeps the CI step's handles open until the job times out; Windows also keeps
  # $WORK while it runs.
  hold_stop
  rm -rf "$WORK" 2>/dev/null || true
}
trap cleanup EXIT

# ---------------------------------------------------------------- a vault with something in it
printf '%s\n%s\n' "$MASTER" "$MASTER" | "$CLI" init "$VAULT" >/dev/null || die "could not create the vault"

project_var "$CLI" "$VAULT" "$MASTER" ci DEPLOY_KEY "$SECRET" || die "could not store ci's DEPLOY_KEY"
project_var "$CLI" "$VAULT" "$MASTER" ci OTHER_KEY "$OTHER" || die "could not store ci's OTHER_KEY"

# The file keypaste read before agents' rules moved to agents.toml and then to each vault's own file, as wide as a rule could be.
cat >"$RETIRED" <<EOF
[[allow]]
client          = "$LABEL"
entries         = ["**"]
fields          = ["OTHER_KEY", "DEPLOY_KEY"]
max_ttl_seconds = 3600
EOF

# ------------------------------------------------------------------------------- the app holds it
hold_start "$MASTER" "$VAULT" "$WORK/app.txt" || die "the app driver did not hold the vault"

# keypaste names the old policy.toml as no longer read where a person looks at the home's files.
"$CLI" doctor --json >"$WORK/doctor.json" 2>/dev/null || true
jq -e 'any(.[]; (.says // "") | contains("no longer reads it"))' <"$WORK/doctor.json" >/dev/null \
  || die "keypaste doctor did not say the old policy.toml is no longer read"

# A request a person refuses cools its field down for every bridge for a minute (T-11), so phase C asks for a
# field phase A does not. The driver prints each prompt window as the app puts it up, so a prompt that was drawn
# is on disk whatever happened next; `|| true` because grep -c exits 1 on zero matches.
prompts_drawn() { grep -c '^agent-card client=' "$HOLD_OUT" 2>/dev/null || true; }

# A bridge here is labelled ci-probe and exposed to env/**, unless the call says otherwise.
ask() {
  local id="$1" field="$2" out="$3" entry="$PROJECT_ITEMS/$2" label=(--client-label "$LABEL") expose=(--expose 'env/**')
  shift 3
  case " $* " in *" --entry "*) entry="$2"; shift 2 ;; esac
  case " $* " in *" --unlabelled "*) label=(); shift ;; esac
  case " $* " in *" --expose "*) expose=() ;; esac

  # shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
  {
    printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"ci-probe","version":"1.0.0"}}}'
    printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    jq -cn --argjson id "$id" --arg entry "$entry" --arg field "$field" \
      '{jsonrpc:"2.0",id:$id,method:"tools/call",params:{name:"ask",arguments:{ids:[$entry + "#" + $field],reason:"ci mode probe"}}}'
    await_replies 20 "$out" "$id" || true
  } | "$CLI" mcp --vault "$VAULT" --audit-log "$AUDIT" --approver "$PIPE" ${label[@]+"${label[@]}"} ${expose[@]+"${expose[@]}"} "$@" \
        >"$out" 2>"$WORK/mcp-stderr.txt" || die "keypaste mcp exited non-zero"
}

released() { jq -e --argjson id "$1" --arg v "$2" 'select(.id == $id) | .result.isError == false and (.result.content[0].text | fromjson | .values | to_entries[0].value) == $v' <"$3" >/dev/null; }

# A person's own no is an answer rather than an error, so a refusal is read by what it says of itself.
refused() { jq -se --argjson id "$1" 'any(.[]; .id == $id and (.result.isError == true or .result._meta["keypaste/status"] == "denied"))' <"$2" >/dev/null; }

# ============================================= A: an agent not connected in the vault gets nothing, and nobody is asked
OUT="$WORK/unconnected.json"
ask 2 DEPLOY_KEY "$OUT"
refused 2 "$OUT" || die "an agent not connected in the vault was not refused"
[ "$(prompts_drawn)" -eq 0 ] || die "an agent not connected in the vault reached a person"

# ============================================================== B: connecting it is sealed and recorded, and it then asks
hold_connect "$LABEL" || die "the agent could not be connected in the vault"
RULES="$(vault_rules)" || die "the owner wrote no rules for the vault"
grep -q '^\[\[seal\]\]' "$RULES" || die "the owner wrote the vault's rules without their seal"
jq -se --arg name "$LABEL" 'any(.[]; .tool == "access_change" and .actor == "person" and .args.agent == $name)' <"$AUDIT" >/dev/null \
  || die "the owner did not record the connection as the person's change"

before="$(prompts_drawn)"
OUT="$WORK/defaults.json"
(WAIT_SECONDS=20 hold_answer '^agent-card client=' $((before + 1)) deny) &
ask 3 DEPLOY_KEY "$OUT"
wait $! || die "an agent with no rules was not asked about a request"

[ "$(prompts_drawn)" -eq $((before + 1)) ] || die "an agent with no rules was not asked about a request"
grep -q "$SECRET" "$OUT" && die "the answer d still released the credential, or the old policy.toml granted it"

# ===================================== C: a hand-edited Allow is ignored, though the old seal stays
# It allows every agent to read and use everything, written before the seal as the app writes rules.
awk '/^\[\[seal\]\]$/ && !done { print "[[access]]"; print "id = \"edited\""; print "who = \"all\""; print "may = [\"read\", \"commands\", \"web-requests\"]"; print "answer = \"allow\""; print ""; done = 1 } { print }' "$RULES" >"$RULES.edited" && mv "$RULES.edited" "$RULES"
grep -q '^answer = "allow"$' "$RULES" || die "the gate could not edit the vault's rules"
grep -q '^\[\[seal\]\]' "$RULES" || die "the edit dropped the seal, so this phase would prove less"

before="$(prompts_drawn)"
OUT="$WORK/edited.json"
(WAIT_SECONDS=20 hold_answer '^agent-card client=' $((before + 1)) deny) &
ask 4 OTHER_KEY "$OUT"
wait $! || die "a hand-edited Allow was followed: the request did not reach a person"

[ "$(prompts_drawn)" -eq $((before + 1)) ] || die "a hand-edited Allow was followed: the request did not reach a person"
grep -q "$OTHER" "$OUT" && die "a hand-edited Allow released a value unasked"
grep -q '^answer = "allow"$' "$RULES" || die "the owner rewrote the edited file instead of leaving it"

hold_stop

# ============================================================== D: no value reached the audit log
for sentinel in "$SECRET" "$OTHER"; do
  grep -q "$sentinel" "$AUDIT" && die "a secret reached the audit log"
done

echo "verify-policy-e2e: agent rules hold only as the vault's owner sealed them"
