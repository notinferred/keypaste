# How approvals work

An AI agent never holds your vault. It asks for one value at a time, and you, or a setting you confirmed, answer.

```
  AI tool                  bridge                      approver
  (Claude Code, …) ─────►  keypaste mcp  ── pipe ──►   the keypaste app
                           • holds no vault            • holds the vault unlocked
                           • sees names, not values    • asks you or applies your settings
                                                       • logs the answer, then replies
```

## The three parts

- **The bridge.** Your AI tool starts `keypaste mcp`. It lists the item names it may see and passes each request on. It never opens the vault and never asks for the master password.
- **The approver.** The keypaste app, while the vault is unlocked; a vault is open in one app at a time. With the vault open in no app, an agent's request starts keypaste and waits on its unlock screen, where only you can unlock it, and no request can make a password prompt appear. It is refused, and the agent told to ask you to open keypaste, when only the command is installed or keypaste can't start.
- **Your settings.** Each place answers Asks, Without asking or Never, for all agents or for one ([agents' settings](../policy.md)). Asks, which holds until you set something else, puts the request to you.

## The prompt

The card names the agent, says what it asks for as a question, and shows the reason the agent gave, in the agent's own words.

| Answer | What it does |
|---|---|
| Deny | Sends nothing. The same field is then refused for a minute without asking. |
| Allow once | Sends this one value and keeps nothing. |
| Always allow | Opens a second step that shows what the yes covers and until when: until keypaste locks, unless you choose another end. You can remove it on the agent's page in Agents. |

With no answer within 45 seconds the agent gets nothing, and the request waits for an hour in Agents, under Waiting for you.

Some requests are asked every time, with no Always allow:

- the first load of an environment into each terminal
- replacing a value, and making, renaming, moving, expiring or deleting an item
- two to four values at once

## The record

The app writes a line to the audit log for every request it answers, before it replies, and refuses a request whose line can't be written. A line never holds the value. `keypaste log` and the app's Activity read it ([the audit log](../audit-log.md)).

## What it can't do

- Take back a value it released. The AI tool can keep it, and send it to its model provider.
- Stop an agent's shell commands from reaching around keypaste. Sandbox them ([Sandbox your AI tool](sandbox-your-ai-tool.md)).
- Check the agent's reason. Read it as a claim, and allow only what you expected.

## Next steps

- [Set what each agent gets](set-what-each-agent-gets.md)
- [Security features](../security-features.md)
- [Full details](../approvals.md): the terminal prompt, waiting requests, runs and every limit. The guarantees are in [SECURITY](../../SECURITY.md#what-agents-may-do) and [THREATS](../../THREATS.md).
