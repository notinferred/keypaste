# Set what each agent gets

You'll have an agent that never gets your notes, may ask to run commands, and gets your projects' variables without asking.

## Prerequisites

- An AI tool [connected](../mcp-setup.md), such as Claude Code, whose agent is named `claude-code`.
- The vault unlocked in the desktop app or `keypaste approve`. With nothing holding the vault, turning run on is refused, and a change that gives less leaves every agent at the defaults until you set the rules again where the vault is unlocked.

## 1. See the current rules

```sh
keypaste agents
```

```
  VALUE                  EVERY AGENT
  passwords              ask
  custom fields          ask
  environment variables  ask
  …
  notes                  ask
  attachments            ask
  passkeys               block
  run commands           off

  AGENT        RUN
  claude-code  off, as every agent
```

Every agent's rules come first, and an agent follows them until it has its own. Every kind is Ask until you change it.

## 2. Block a kind for one agent

```sh
keypaste agents set claude-code notes=block
```

```
  ✓ claude-code · notes=block set; sealed by the process holding the vault
```

The kinds are `password`, `custom`, `variable`, `totp`, `notes` and `attachment`, each `ask`, `block` or `every` to follow Every agent.

## 3. Let it ask to run commands

```sh
keypaste agents set claude-code --run on
```

The app asks you to confirm it, since it gives the agent more.

```
  ✓ claude-code · run on; each run is still asked; sealed by the process holding the vault
```

To let every agent ask to run commands, turn on May run commands in Agents › Every agent, or run `keypaste agents set --every --run on`, which the app asks you to confirm.

## 4. Allow a kind without asking

A terminal can't prove a person agreed, so an Allow is made in the app:

1. In Agents, choose Claude Code.
2. Under When Claude Code asks, choose Per kind….
3. Set Environment variables to Allow without asking, and confirm.

A protected stage such as `prod` is still asked every time.

## 5. Undo an Always allow

`keypaste agents` lists each Always allow an agent has kept, with a key:

```sh
keypaste agents forget claude-code 54380d03ad11
```

## Next steps

- [Agent settings](../policy.md): every kind, protected stages and where settings are kept
- [How approvals work](how-approvals-work.md)
- [Sandbox your AI tool](sandbox-your-ai-tool.md)
