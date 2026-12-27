# Demo: Claude asks for a key, you approve, the deploy runs

In about sixty seconds, a deploy fails for want of a key, Claude asks keypaste for it, you allow it once, the deploy runs, and the log shows what happened. The terminal output is captured from real keypaste processes; Claude's actions and wording vary between runs.

## Before you start

- `keypaste` [built from source](install.md#building-from-source), with `artifacts/bin/Keypaste.Cli/release/` first on `PATH`, so an older installed `keypaste` does not run.
- Claude Code.
- The keypaste app, [installed](install.md) or built from the same source.
- A terminal and the app where you can see both.
- A scratch project holding a copy of this repository's `scripts/demo/deploy.sh`.

The keypaste app has the vault open and asks you. Claude Code starts `keypaste mcp`, the bridge, which holds no vault and forwards requests to the app ([Approvals](approvals.md)).

## 1. Make a demo vault

Use a disposable vault and a fake value: Claude can keep a released credential in its transcripts.

```sh
keypaste init ~/keypaste-demo.kdbx
export KEYPASTE_VAULT=~/keypaste-demo.kdbx
keypaste project set demo STRIPE_KEY
```

```
New master password:
Confirm master password:
Created /home/you/keypaste-demo.kdbx
› Master password:
Value for STRIPE_KEY:
Set STRIPE_KEY on env/demo/STRIPE_KEY, created and tagged env:demo
```

At the value prompt, paste this fake key:

```
sk_test_EXAMPLE_ONLY_not_a_real_key_0000
```

The key is now a variable of the project `demo`, whose names a connected agent can see.

## 2. Connect Claude Code

```sh
claude mcp add --transport stdio --scope local keypaste \
  -- /absolute/path/to/keypaste mcp \
     --vault /absolute/path/to/keypaste-demo.kdbx \
     --client-label claude-code
```

- `--client-label claude-code` is the name the log records and the agent's [settings](policy.md) follow.
- The agent is shown the items in your projects, where `project set` put the key, once it is connected in the vault (step 3).
- The master password goes into the app, never into client configuration ([Connect an AI tool](mcp-setup.md)).

<a id="000--start-the-approver"></a>

## 3. Open the vault in the app

Open the keypaste app, choose `~/keypaste-demo.kdbx` and unlock it with its master password. In Agents, choose Claude Code, which is set up but not connected in this vault, and press **Connect**. While the vault is unlocked, the app answers Claude's requests; a request to a locked vault waits up to 45 seconds for you to unlock it, and is then refused.

<a id="008--ask-for-the-deploy"></a>

## 4. Ask Claude to deploy

In the terminal, in your scratch project, run `claude` and type:

```
Deploy the billing service to staging with ./deploy.sh. It needs a Stripe key — get it from
my keypaste vault rather than asking me to paste one.
```

<a id="015--the-deploy-refuses"></a>

## 5. The deploy fails

```
deploy: STRIPE_KEY is not set.
deploy: the billing service will not deploy without it.
deploy: nothing was deployed.
```

The script never names keypaste. Claude has to decide how to get the key.

<a id="022--the-question"></a>
<a id="review-the-request"></a>

## 6. Review the request

Claude calls `ask`, and the app puts a prompt in front of you. It asks "Show Claude Code this value?", names it as `STRIPE_KEY` from `demo` dev, says that it goes into the conversation, and quotes the reason Claude gave, such as "deploy the billing service to staging".

- The agent's name is the one its connection was set up under, `--client-label`, shown as the tool's own name where keypaste knows the tool. Nothing checks that the program is that tool.
- The key and its place are what the request resolved to.
- The reason is Claude's, and its wording varies. The prompt says so: treat it as a claim.

<a id="030--say-yes"></a>

## 7. Approve

Click **Allow once** to allow this request only. Deny, closing the prompt, or letting it time out is a no.

Claude runs the deploy again with the key:

```
deploy: building billing-service
deploy: STRIPE_KEY is set: sk_test_...0000 (40 characters)
deploy: deployed billing-service to staging
deploy: this is a demo. Nothing was built and nothing left this machine.
```

The script masks the key. keypaste cannot make the agent mask its own output.

## 8. Read the log

```sh
keypaste log --since 5m
```

```
2 records of 2 in /home/you/.keypaste/audit.jsonl, since 2026-07-27 09:53:07Z

  time (UTC)           who                  item                 decision  method
  2026-07-27 09:57:42  claude-code (agent)  -                    granted   exposure
  2026-07-27 09:57:42  claude-code (agent)  env/demo/STRIPE_KEY  granted   prompt
```

`exposure` is a listing, and `prompt` the request you approved. The value is never logged; item names and the agent's reason are. `keypaste log verify` checks the hash chain ([Approvals](audit-log.md#knowing-it-has-not-been-edited)).

Ask again and it asks again: Allow once keeps nothing.

## If you say no

Click **Deny**. Claude reads:

```
The person denied this request by clicking Deny in keypaste. Nothing was given, and this isn't an error. Don't ask again or look for another way unless they tell you to. Go on without it, or ask them here.
```

For a minute, the same request is refused without asking you.

## When it goes differently

| What you see | What to do |
|---|---|
| `keypaste isn't open with this vault` | Open keypaste and unlock the same vault, then ask again. |
| Claude asks you to paste the key | Say `use the keypaste MCP server to read STRIPE_KEY from env/demo/STRIPE_KEY`. |
| `No visible match, so nobody was asked` | The request named another item, or the key was not stored with `project set`. |
| `This agent isn't connected in this vault` | In Agents, choose Claude Code and press **Connect**, then ask again. |
| No prompt appears | Check the app has this vault unlocked, not another one. |
| The server fails to start | Check the absolute path to `keypaste` and that `~/.keypaste` is writable. |

<a id="the-honest-limits"></a>

## Limits

- Claude can keep a released credential in its context and session files, or put it on a command line. keypaste cannot erase those copies or revoke the key.
- keypaste cannot tell whether the agent's reason is true.
- Claude's behavior varies, so one recording says nothing about future runs.
- The app keeps the vault unlocked until you lock it, quit, or it locks itself after the idle time Settings sets.
- What you set to Without asking isn't asked about ([agents' settings](policy.md)).

`scripts/verify-demo.sh` checks this page's terminal output against the real CLI and bridge on Linux, macOS and Windows. The app's prompt is checked by `scripts/verify-approval-e2e.sh`, and Claude's half only by running the demo.
