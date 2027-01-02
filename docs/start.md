# Give an AI agent its first key

You'll have an AI tool connected to a vault, and one request for a value answered by you and recorded in the log.

## Prerequisites

- The keypaste app to answer agents and the [`keypaste` command on your `PATH`](desktop.md#use-keypaste-in-a-terminal). The [CLI alone](install.md) does everything here but answer the agent.
- An AI tool such as Claude Code, Codex or Cursor.

## 1. Make a vault

```sh
keypaste init ~/vault.kdbx
keypaste use ~/vault.kdbx
```

```
New master password:
Confirm master password:
Created /home/you/vault.kdbx
keypaste: agents and the CLI now use /home/you/vault.kdbx when no --vault is given.
keypaste: an AI tool's running bridge keeps the vault it started with until the tool restarts it.
```

Nothing can recover a forgotten master password. In the desktop app, Create a vault… does the same.

## 2. Add a test value

```sh
keypaste project set demo STRIPE_KEY
```

```
› Master password:
Value for STRIPE_KEY:
Set STRIPE_KEY on env/demo/STRIPE_KEY, created and tagged env:demo
```

Paste a fake value, such as `sk_test_EXAMPLE_ONLY_not_a_real_key_0000`: an AI tool can keep what it receives.

## 3. Connect your AI tool

```sh
keypaste setup
```

```
  claude-code      claude mcp add --scope user --transport stdio keypaste -- …
  cursor           edit /home/you/.cursor/mcp.json: set mcpServers.keypaste …
Connect keypaste to these 2 tools? [y/N] y
  claude-code      configured; start a new Claude Code session to load it
  cursor           configured; the original is kept as /home/you/.cursor/mcp.json.keypaste-backup; restart Cursor to load it
```

No master password goes into a tool's configuration. In the desktop app, Agents › + does the same ([Connect an AI tool](mcp-setup.md)).

## 4. Open the vault in the app

Open the keypaste app and unlock the vault. In Agents, choose your AI tool and press Connect, since a vault shows a tool nothing until then. On its **Scope**, turn on **Read values**, which starts off, so it can ask for the value itself. The app answers agents; with it closed, a request opens it, if the command came with it, and waits up to 45 seconds for you to unlock the vault.

## 5. Ask, and answer

Start a new session in your AI tool and ask: "use keypaste to get STRIPE_KEY from the demo project". The app asks you whether to show your AI tool this value, naming it as `STRIPE_KEY` from `demo` dev.

Press Allow. It is for this time only.

## 6. Read the log

```sh
keypaste log --since 5m
```

```
2 records of 2 in /home/you/.keypaste/audit.jsonl, since 2026-07-27 09:53:07Z

  time (UTC)           who                  item                 decision  method
  2026-07-27 09:57:42  claude-code (agent)  -                    granted   exposure
  2026-07-27 09:57:42  claude-code (agent)  env/demo/STRIPE_KEY  granted   prompt
```

`exposure` is the agent listing names, and `prompt` the request you answered. The [log](audit-log.md#limits-of-the-log) shows decisions and refusals without the released values.

## Next steps

- [How approvals work](developers/how-approvals-work.md)
- [Use your vault's env in a project](replace-dotenv.md)
- [Sandbox your AI tool](developers/sandbox-your-ai-tool.md)
