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
- **Your settings.** Each field type is Ask, Allow or Block for every agent, and an agent's page can set it differently ([agents' rules](../policy.md)). Ask, the default for a secret, puts the request to you.

## The prompt

The prompt names the agent by its name, the item and field, the vault, and the reason the agent gave. The reason is the agent's own words, shown as a claim.

| Answer | What it does |
|---|---|
| Deny | Sends nothing. The same field is then refused for a minute without asking. |
| Allow once | Sends this one value and keeps nothing. |
| Always allow | Keeps sending that field to that agent without asking. A line under the answers says how long. By default it lasts until the vault locks, keypaste quits or a rule for that agent changes, and you can remove it sooner on the agent's page in Agents. Where Agents › Every agent makes it last until removed, remove it on that page or with `keypaste agents forget`. |

No answer within 45 seconds is a Deny, but the agent may ask again.

Some requests are asked every time, with no Always allow, even when a setting would allow them:

- an agent running a command with a project's variables, and the first load of a stage into each terminal. Your own `keypaste run` offers Always allow for that stage, folder and terminal app
- a value from a protected stage such as `prod`
- a linked set of fields from several items
- moving, expiring or deleting an item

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
