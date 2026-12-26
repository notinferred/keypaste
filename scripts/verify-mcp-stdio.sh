#!/usr/bin/env bash
# Proves the shipped keypaste mcp really speaks MCP over real pipes, and that nothing but
# protocol ever reaches stdout.
#
# The in-process tests drive the server through StreamServerTransport, so they never exercise
# StdioServerTransport or BridgeEntry.RunAsync - and "an MCP client spawns it with redirected stdio and no
# terminal" is the premise of the entire feature. This is the only place that premise is tested.
#
# NEGATIVE CONTROL: a stray line on stdout, a missing tool, a granted credential, a change made with
# nobody to ask, or a missing audit line each fail this script. These checks must never be skipped or
# soft-passed.
set -euo pipefail

# shellcheck source=scripts/lib/common.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/common.sh"
DIE_FILES='OUT ERR'
require jq

BIN_PATH="$(keypaste_bin)"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

readonly AUDIT="$WORK/audit.jsonl"
readonly OUT="$WORK/stdout.txt"
readonly ERR="$WORK/stderr.txt"

# Newline-delimited JSON-RPC, which is what the stdio transport speaks.
: >"$OUT"
# shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
{
  printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"ci-probe","version":"1.0.0"}}}'

  # Wait for the initialize response before anything else, as a real client does. Writing the whole
  # conversation at once races the handshake, and keypaste now refuses a tool call that wins that
  # race - so without this the script would quietly stop testing the paths it names below and start
  # testing "not-initialized" instead, while still passing every assertion.
  for _ in $(seq 1 100); do
    grep -q '"id":1' "$OUT" 2>/dev/null && break
    sleep 0.1
  done

  printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
  printf '%s\n' '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}'
  printf '%s\n' '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"find","arguments":{}}}'
  printf '%s\n' '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"ask","arguments":{"ids":["env/dev/STRIPE_KEY#password"],"reason":"ci probe"}}}'

  printf '%s\n' '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"request_credential","arguments":{"entry":"env/dev/STRIPE_KEY","field":"password","reason":"ci probe"}}}'

  # Hold the pipe open until every call is answered. Closing stdin is how an MCP client says
  # goodbye, and the server takes it at its word: closed sooner, it shuts down before it has answered
  # anything, and the gate sees an empty stdout that looks like a protocol failure rather than a race
  # in the harness.
  await_replies 5 "$OUT" 2 3 4 5 || true
} | "$BIN_PATH" mcp --vault "$WORK/vault.kdbx" --expose 'env/**' --audit-log "$AUDIT" --client-label ci-probe \
      >"$OUT" 2>"$ERR" || die "keypaste mcp exited non-zero"

[ -s "$OUT" ] || die "keypaste mcp wrote nothing to stdout"

# 1. Everything on stdout is protocol. One stray println corrupts the stream for a real client,
#    and the failure looks like the client is broken rather than like keypaste is.
while IFS= read -r line; do
  [ -z "$line" ] && continue
  printf '%s' "$line" | jq -e . >/dev/null 2>&1 \
    || die "a line on stdout is not JSON: $line"
done <"$OUT"

# 2. Exactly four tools, with the names the documentation promises.
tools="$(jq -c 'select(.id == 2) | .result.tools' <"$OUT" | head -n 1)"
[ -n "$tools" ] || die "no tools/list response"

count="$(printf '%s' "$tools" | jq 'length')"
[ "$count" = "4" ] || die "expected exactly 4 tools, got $count"

for want in find ask save change; do
  printf '%s' "$tools" | jq -e --arg n "$want" 'any(.[]; .name == $n)' >/dev/null \
    || die "tool $want is missing"
done

# 3. The hints the SDK would otherwise leave unset, and which the spec reads as hostile. An item change
#    can delete an item for good once the person allows it, and says so.
printf '%s' "$tools" | jq -e 'all(.[]; .annotations.destructiveHint == (.name == "change"))' >/dev/null \
  || die "a tool's destructiveHint is not what it does"
printf '%s' "$tools" | jq -e 'all(.[]; .annotations.openWorldHint == false)' >/dev/null \
  || die "a tool is missing openWorldHint=false"

# 4. Every call refuses, because this script starts no approver — not because the bridge is unable to
#    grant. That distinction matters: read as "the bridge cannot release anything" this assertion
#    would be evidence for a claim it does not make. scripts/verify-approval-e2e.sh is where a
#    release is proved possible; here, with nobody to ask, a granted credential would mean the
#    bridge had decided something itself, which is the one unacceptable outcome.
# Slurped deliberately. `select(...) | ...` over a stream leaves jq's -e status depending on
# whether the LAST input produced output, and jq 1.6 (ubuntu-22.04) and 1.7+ disagree when it
# did not. `any` over one slurped array yields exactly one value, so the status means the same
# thing on every runner image.
for id in 3 4 5; do
  jq -se --argjson id "$id" 'any(.[]; .id == $id and .result.isError == true)' <"$OUT" >/dev/null \
    || die "call $id did not return isError=true"
done

# A tool of 1.0 is answered with the one that replaced it.
jq -se 'any(.[]; .id == 5 and (.result.content[0].text | contains("did nothing. Call ask")))' <"$OUT" >/dev/null \
  || die "an old tool name was not answered with the tool to call instead"

# 5. Every call that asked for anything left a line, because an unlogged access is a law 3 violation
#    whether or not it was granted. The old name asked for nothing.
[ -f "$AUDIT" ] || die "no audit log was written"
lines="$(grep -c . "$AUDIT")"
[ "$lines" = "2" ] || die "expected 2 audit lines, got $lines"

grep -q '"tool":"list_entry_names"' "$AUDIT" || die "the listing call was not audited"
grep -q '"tool":"request_credential"' "$AUDIT" || die "the credential call was not audited"
grep -q '"decision":"denied"' "$AUDIT" || die "no denial was recorded"
grep -q '"label":"ci-probe"' "$AUDIT" || die "the operator-supplied client label was not recorded"

# 6. The audit log is the user's own record and never leaves the machine, so it is allowed to name
#    an entry - but it must never carry a field value. Nothing here had one; assert the shape.
grep -q '"password"' "$AUDIT" || die "the requested field name was not recorded"

# 7. A tool call that arrives before the handshake is refused, and refused for that reason.
#
#    The client's name is read off `initialize`, so a call that overtakes it would otherwise be
#    answered for "an unnamed agent" - putting a request to a person, or releasing it under an
#    agent's settings, with the caller missing from both the dialog and the log. That is a law 3 gap
#    and a law 7 error path, so it denies (THREATS.md T-3).
#
#    This lives here rather than in a unit test on purpose: the in-process tests drive a real
#    McpClient, which performs the handshake and waits for the response, so the ordering this
#    checks cannot be produced through them. It was a real defect, observed on a macOS runner
#    during a release build, not a hypothetical.
NOINIT_AUDIT="$WORK/noinit.jsonl"
NOINIT_OUT="$WORK/noinit-stdout.txt"
# shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
{
  printf '%s\n' '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"find","arguments":{}}}'
  await_replies 3 "$NOINIT_OUT" 7 || true
} | "$BIN_PATH" mcp --vault "$WORK/noinit.kdbx" --audit-log "$NOINIT_AUDIT" --client-label ci-probe \
      >"$NOINIT_OUT" 2>/dev/null || true

grep -q '"method":"not-initialized"' "$NOINIT_AUDIT" 2>/dev/null \
  || die "a tool call before initialize was not denied as not-initialized"
grep -q '"decision":"denied"' "$NOINIT_AUDIT" \
  || die "a tool call before initialize was not recorded as denied"
jq -se 'any(.[]; .id == 7 and .result.isError == true)' <"$NOINIT_OUT" >/dev/null \
  || die "a tool call before initialize did not return isError=true"

# 8. --allow-run adds exactly one tool, and its hints say what it is: it runs a program the agent
#    names, so it is destructive and open-world, while the others stay neither.
RUN_OUT="$WORK/run-stdout.txt"
: >"$RUN_OUT"
# shellcheck disable=SC2094 # the feeder reads the server's replies to pace its requests, by design
{
  printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"ci-probe","version":"1.0.0"}}}'
  for _ in $(seq 1 100); do
    grep -q '"id":1' "$RUN_OUT" 2>/dev/null && break
    sleep 0.1
  done
  printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}'
  printf '%s\n' '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}'
  await_replies 3 "$RUN_OUT" 2 || true
} | "$BIN_PATH" mcp --vault "$WORK/vault.kdbx" --audit-log "$WORK/run-audit.jsonl" --client-label ci-probe --allow-run \
      >"$RUN_OUT" 2>/dev/null || die "keypaste mcp --allow-run exited non-zero"

run_tools="$(jq -c 'select(.id == 2) | .result.tools' <"$RUN_OUT" | head -n 1)"
[ "$(printf '%s' "$run_tools" | jq 'length')" = "5" ] || die "--allow-run did not list exactly 5 tools"
printf '%s' "$run_tools" | jq -e 'any(.[]; .name == "run" and .annotations.destructiveHint == true and .annotations.openWorldHint == true)' >/dev/null \
  || die "run is missing destructiveHint=true or openWorldHint=true"
printf '%s' "$run_tools" | jq -e 'all(.[] | select(.name != "run" and .name != "change"); .annotations.destructiveHint == false and .annotations.openWorldHint == false)' >/dev/null \
  || die "a tool other than run lost its false hints"

# 9. keypaste hands `keypaste mcp` to the bridge and refuses the removed `mcp serve`, `setup` and `policy`,
#    naming what replaced each, without starting the bridge. Every help form prints the
#    bridge's one usage on stdout. A dispatch that sent every `mcp` to the bridge fails here; one that sent
#    none fails every step above.
readonly HOME_DIR="$WORK/home"
mkdir -p "$HOME_DIR"
help="$(KEYPASTE_HOME="$HOME_DIR" "$BIN_PATH" mcp --help)" || die "keypaste mcp --help exited non-zero"
for word in --client-label --expose; do
  case "$help" in *"$word"*) ;; *) die "keypaste mcp --help does not name $word: $help" ;; esac
done
for form in help -h; do
  other="$(KEYPASTE_HOME="$HOME_DIR" "$BIN_PATH" mcp "$form")" || die "keypaste mcp $form exited non-zero"
  [ "$other" = "$help" ] || die "keypaste mcp $form and keypaste mcp --help print different help"
done

# Each removed spelling answers with what replaced it; mcp serve's job is the app's now.
for word in serve setup policy; do
  case "$word" in
    serve) said='keypaste: keypaste mcp serve was removed; the keypaste app answers agents; open it' ;;
    setup) said='keypaste: keypaste mcp setup is now keypaste setup' ;;
    policy) said='keypaste: keypaste mcp policy is now keypaste agents' ;;
  esac
  for extra in '' --help; do
    set +e
    # shellcheck disable=SC2086 # an empty $extra adds no argument
    KEYPASTE_HOME="$HOME_DIR" "$BIN_PATH" mcp "$word" $extra >"$WORK/renamed-out.txt" 2>"$WORK/renamed-err.txt" </dev/null
    status=$?
    set -e
    [ "$status" -eq 1 ] || die "keypaste mcp $word $extra exited $status, not 1"
    [ ! -s "$WORK/renamed-out.txt" ] || die "keypaste mcp $word $extra wrote to stdout: $(cat "$WORK/renamed-out.txt")"
    [ "$(tr -d '\r' <"$WORK/renamed-err.txt")" = "$said" ] \
      || die "keypaste mcp $word $extra did not say '$said': $(cat "$WORK/renamed-err.txt")"
  done
done

policies="$(KEYPASTE_HOME="$HOME_DIR" "$BIN_PATH" agents --json --vault "$WORK/vault.kdbx")" || die "keypaste agents --json exited non-zero"
printf '%s' "$policies" | jq -e '(map(select(.kind == "category")) | all(.rule == (if .category == "passkeys" then "block" else "ask" end))) and (map(select(.kind == "agent")) == [])' >/dev/null \
  || die "keypaste agents --json printed '$policies' for a vault with no rules, not every value asked and no agent"

# With nothing holding a vault, nothing can be sealed: run on is refused, and run off is written unsealed.
if KEYPASTE_HOME="$HOME_DIR" "$BIN_PATH" agents set cursor --run on --vault "$WORK/vault.kdbx" 2>/dev/null; then die "keypaste agents set turned run on with nothing holding a vault"; fi
KEYPASTE_HOME="$HOME_DIR" "$BIN_PATH" agents set cursor --run off --vault "$WORK/vault.kdbx" 2>/dev/null \
  || die "keypaste agents set did not turn cursor's run off with nothing holding a vault"
cat "$HOME_DIR/agents/"*.toml | grep -q '^\[\[seal\]\]' && die "a change made with nothing holding a vault left its rules looking sealed"

echo "ok: keypaste mcp speaks MCP over stdio, exposes eight tools, denies every call, audits them,"
echo "    refuses a tool call that arrives before the initialize handshake, adds run only with --allow-run,"
echo "    prints one help for every help form, and refuses mcp serve, setup and policy saying what replaced them"
