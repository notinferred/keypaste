# Set what each agent gets

You'll have an agent that never gets your notes, may ask to run commands, and gets your secrets without asking.

## Prerequisites

- An AI tool [connected](../mcp-setup.md), such as Claude Code, whose agent is named `claude-code`.
- The vault unlocked in the keypaste app. With the vault open in no app, turning run on is refused, and a change that gives less makes keypaste ask about every value until you [start the rules over](../cli/agents.md) in the app.

## 1. See the current rules

```sh
keypaste agents
```

```
  TYPE                  EVERY AGENT  GIVES
  text                  allow        the value
  …
  secret                ask          the value
  note                  ask          the value
  …
  otp                   ask          current code only
  setup-key             block        the value
  private-key           block        the value
  passkey               block        the value
  hosts and references  hidden
  run commands          off

  AGENT        RUN
  claude-code  off, as every agent
```

Every agent's rules come first, and an agent follows them until it has its own. Until you change them, text, URLs, emails, dates and checkboxes are given and logged; secrets, notes, files, certificates and a one-time code's current code are asked; a setup key, a private key and a passkey are blocked.

## 2. Block a type for one agent

```sh
keypaste agents set claude-code note=block
```

```
  ✓ claude-code · note=block set; sealed by the keypaste app
```

The types are `text`, `url`, `email`, `date`, `checkbox`, `secret`, `note`, `file`, `certificate`, `otp`, `setup-key`, `private-key` and `passkey`, each `ask`, `block` or `every` to remove the agent's own rule.

## 3. Let it ask to run commands

```sh
keypaste agents set claude-code --run on
```

The app asks you to confirm it, since it gives the agent more.

```
  ✓ claude-code · run on; each run is still asked; sealed by the keypaste app
```

To let every agent ask to run commands, turn on May run commands in Agents › Every agent, or run `keypaste agents set --every --run on`, which the app asks you to confirm.

## 4. Allow a type without asking

A terminal can't prove a person agreed, so an Allow is made in the app:

1. In Agents, choose Claude Code.
2. Under When Claude Code asks, choose Per type….
3. Set Secrets to Allow without asking, and confirm.

A protected stage such as `prod` is still asked every time.

## 5. Undo an Always allow

`keypaste agents` lists each Always allow an agent has kept, with a key:

```sh
keypaste agents forget claude-code 54380d03ad11
```

## Next steps

- [Agents' rules](../policy.md): protected stages and where settings are kept
- [How approvals work](how-approvals-work.md)
- [Sandbox your AI tool](sandbox-your-ai-tool.md)
