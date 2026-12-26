#!/usr/bin/env bash
# Proves this computer's agent rules hold across processes only as the vault's owner sealed them.
#
# The vault's agent rules say what every agent gets without asking, and any program the person runs can write it, so the
# owner follows it only while the seal it wrote with the vault's key for this home holds. This gate drives the
# processes: the app's own authority holding the vault, as tests/Keypaste.AppDriver composes it with its prompt windows
# drawn on a headless display, a bridge asking for a value, and `keypaste agents set` turning an agent's run on, which
# only the app can seal and only once the person allows it. Every absence of a prompt is paired with a presence: the
# person answers exactly three prompts, Deny, Allow for phase B's change, and Deny, and nothing else, so a prompt that
# did appear unanswered withholds its value and a release nobody should have made fails the "nothing came back" checks too.
#
# NEGATIVE CONTROL: this script fails if an agent with no rules is released anything unasked, if a hand-edited
# Allow in the vault's rules, sealed before the edit or not, releases anything unasked, if `keypaste agents set` cannot
# turn run on through the app, unasked or not, or its change is left unsealed or unrecorded, if `keypaste agents set` with the
# vault open in no app turns run on or changes the sealed rules, if the old policy.toml still grants, or if
# the secret reaches the audit log. These checks must never be skipped or soft-passed.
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
# The vault's rules, agents/<vault>.toml in the home, which the owner writes first in B.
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
prompts_drawn() { grep -c '^prompt client' "$HOLD_OUT" 2>/dev/null || true; }
changes_drawn() { grep -c '^edit-prompt command=' "$HOLD_OUT" 2>/dev/null || true; }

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

# Whether a call's result says something, and whether it was an error. Slurped, as verify-mcp-stdio.sh
# explains, so the status means the same thing on every jq.
says() { jq -se --argjson id "$1" --arg text "$3" 'any(.[]; .id == $id and (.result.content[0].text | contains($text)))' <"$2" >/dev/null; }
# A person's own no is an answer rather than an error, so a refusal is read by what it says of itself.
refused() { jq -se --argjson id "$1" 'any(.[]; .id == $id and (.result.isError == true or .result._meta["keypaste/status"] == "denied"))' <"$2" >/dev/null; }

agents_set() { "$CLI" agents set "$@" --vault "$VAULT" --approver "$PIPE"; }

# ================================================ A: an agent with no rules is asked about a value
before="$(prompts_drawn)"
OUT="$WORK/defaults.json"
(WAIT_SECONDS=20 hold_answer '^prompt client' $((before + 1)) deny) &
ask 2 DEPLOY_KEY "$OUT"
wait $! || die "an agent with no rules was not asked about a request"

[ "$(prompts_drawn)" -eq $((before + 1)) ] || die "an agent with no rules was not asked about a request"
grep -q "$SECRET" "$OUT" && die "the answer d still released the credential, or the old policy.toml granted it"

# ================ B: `keypaste agents set` turns run on through the owner, once the person allows it, and it seals it
ERR="$WORK/run-on.txt"
before="$(changes_drawn)"
(WAIT_SECONDS=20 hold_answer '^edit-prompt command=' $((before + 1)) allow) &
agents_set "$LABEL" --run on 2>"$ERR" || die "keypaste agents set could not turn run on through the owner: $(cat "$ERR")"
[ "$(changes_drawn)" -eq $((before + 1)) ] || die "turning an agent's run on from a terminal was not put to the person"
wait $! || die "turning an agent's run on from a terminal was not put to the person"
grep -q 'sealed by the keypaste app' "$ERR" || die "turning run on did not say the app sealed it"
RULES="$(vault_rules)" || die "the owner wrote no rules for the vault"
grep -q '^\[\[seal\]\]' "$RULES" || die "the owner wrote the vault's rules without their seal"
jq -se --arg name "$LABEL" 'any(.[]; .tool == "access_change" and .method == "prompt" and .actor == "terminal" and .args.agent == $name)' <"$AUDIT" >/dev/null \
  || die "the owner did not record the rules change as the person's answer"

# ===================================== C: a hand-edited Allow is ignored, though the old seal stays
# A rule naming no type and no agent allows every type for every agent, written before the seal as the app writes rules.
awk '/^\[\[seal\]\]$/ && !done { print "[[rule]]"; print "rule = \"allow\""; print ""; done = 1 } { print }' "$RULES" >"$RULES.edited" && mv "$RULES.edited" "$RULES"
grep -q '^rule = "allow"$' "$RULES" || die "the gate could not edit the vault's rules"
grep -q '^\[\[seal\]\]' "$RULES" || die "the edit dropped the seal, so this phase would prove less"

before="$(prompts_drawn)"
OUT="$WORK/edited.json"
(WAIT_SECONDS=20 hold_answer '^prompt client' $((before + 1)) deny) &
ask 3 OTHER_KEY "$OUT"
wait $! || die "a hand-edited Allow was followed: the request did not reach a person"

[ "$(prompts_drawn)" -eq $((before + 1)) ] || die "a hand-edited Allow was followed: the request did not reach a person"
grep -q "$OTHER" "$OUT" && die "a hand-edited Allow released a value unasked"
grep -q '^rule = "allow"$' "$RULES" || die "the owner rewrote the edited file instead of leaving it"

# ========================== D: with the vault open in no app, run stays off and sealed rules are left as they are
hold_stop

ERR="$WORK/no-owner-on.txt"
if agents_set "$LABEL" --run on 2>"$ERR"; then die "keypaste agents set turned run on with the vault open in no app"; fi
grep -q 'only the app can seal' "$ERR" || die "turning run on with the vault open in no app did not say why it was refused"

cp "$RULES" "$WORK/sealed.toml"
ERR="$WORK/no-owner-off.txt"
if agents_set "$LABEL" --run off 2>"$ERR"; then die "keypaste agents set changed sealed rules with the vault open in no app"; fi
grep -q 'these rules are sealed' "$ERR" || die "the change refused with the vault open in no app did not say the rules are sealed"
cmp -s "$RULES" "$WORK/sealed.toml" || die "a change refused with the vault open in no app altered the sealed rules"

# ============================================================== E: no value reached the audit log
for sentinel in "$SECRET" "$OTHER"; do
  grep -q "$sentinel" "$AUDIT" && die "a secret reached the audit log"
done

echo "verify-policy-e2e: agent rules hold only as the vault's owner sealed them"
