# How approvals work

An AI agent never holds your vault. It asks for values by name, and you, or a setting you chose, answer.

```
  AI tool                  bridge                      approver
  (Claude Code, …) ─────►  keypaste mcp  ── pipe ──►   the keypaste app
                           • holds no vault            • holds the vault unlocked
                           • passes on replies         • asks you or applies your settings
                                                       • logs the answer, then replies
```

## The three parts

- **The bridge.** Your AI tool starts `keypaste mcp`. It lists the item names it may see and passes each request on. It never opens the vault and never asks for the master password.
- **The approver.** Within one keypaste home, only one app can open a given vault at a time. A request can start the app and bring up the unlock screen. The password field accepts typing only after you press Unlock. It is refused, and the agent told to ask you to open keypaste, when only the command is installed or keypaste can't start.
- **Your settings.** Each place answers Asks, Without asking or Never, for all agents or for one ([agents' settings](../policy.md)). Asks, which holds until you set something else, puts the request to you.

## The prompt

The card names the agent, says what it asks for as a question, and shows the reason the agent gave, in the agent's own words.

| Answer | What it does |
|---|---|
| Deny | Sends nothing. The same field is then refused for a minute without asking. |
| Allow once | Sends this one value and keeps nothing. |
| Always allow | Opens a second step that shows what the yes covers and until when: until keypaste locks, unless you choose another end. You can remove it on the agent's page in Agents. |

After 45 seconds the call gets nothing. Some requests stay in **Waiting for you** for up to an hour from the first request. A late approval can answer the next identical request or complete a save.

Some cards offer no Always allow:

- replacing a value, and expiring, trashing or deleting an item
- a value you type for a key keypaste doesn't hold
- several values at once

## The record

The app records its decision before release and refuses a release it can't record. Check `keypaste log` or Activity for decisions and [the limits of the log](../audit-log.md#limits-of-the-log) for exceptions.

## What it can't do

- Take back a value it released. The AI tool can keep it, and send it to its model provider.
- Stop an agent's shell commands from reaching around keypaste. Sandbox them ([Sandbox your AI tool](sandbox-your-ai-tool.md)).
- Check the agent's reason. Read it as a claim, and allow only what you expected.

## Next steps

- [Set what each agent gets](set-what-each-agent-gets.md)
- [Security features](../security-features.md)
- See [how to answer a request](../approvals.md), [what agents may do](../security-model.md#what-agents-may-do) and [what to check before approving](../../THREATS.md#a-request-looks-familiar).
