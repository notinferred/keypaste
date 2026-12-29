# Connect an AI tool

Your AI tools will start keypaste's bridge, `keypaste mcp`, and ask your vault for values, which you, or a setting you chose, answer.

## Prerequisites

- The `keypaste` command, from the desktop app or the [CLI install](install.md).
- A vault chosen with `keypaste use`, or named with `--vault` below.
- One of the tools `setup` knows: Claude Code, Codex, Gemini CLI, Devin, VS Code, Cursor or Claude Desktop. For any other tool, see [keypaste setup](cli/setup.md#by-hand).

## 1. Preview the changes

```sh
keypaste setup --dry-run
```

```
keypaste mcp   /home/you/.local/bin/keypaste
vault          /home/you/vault.kdbx
can see        what you allow it to, in the keypaste app, under Agents
run            offered; each command is asked about unless you allow it, under Agents

  claude-code      claude mcp add --scope user --transport stdio keypaste -- /home/you/.local/bin/keypaste mcp …
  codex            not installed on this machine
  cursor           edit /home/you/.cursor/mcp.json: set mcpServers.keypaste {…}; keeps the original as /home/you/.cursor/mcp.json.keypaste-backup
```

Nothing changes. No master password or key file goes into a tool's configuration. Setup links can reveal local paths, including your vault's location, so keep them private.

## 2. Connect

```sh
keypaste setup
```

```
Connect keypaste to these 2 tools? [y/N] y
  claude-code      configured; start a new Claude Code session to load it
  cursor           configured; the original is kept as /home/you/.cursor/mcp.json.keypaste-backup; restart Cursor to load it
```

A tool that was already open loads keypaste after the step its line names, such as a new session. Finish editing the tool's configuration before running `setup` because simultaneous changes can overwrite each other.

## 3. Open the vault in the app

Open the keypaste app and unlock the vault. In Agents, choose the tool you set up and press Connect: this vault shows it nothing until then, and so does each other vault you want it to use. The app is what answers agents: a request to a locked vault waits up to 45 seconds for you to unlock it, and one made with keypaste closed first opens the app, if the command came with it.

## 4. Check it

```sh
keypaste doctor
```

```
  ✓ vault            the chosen vault is a KeePass database
  ✓ claude-code      starts keypaste 1.0.0 from a place upgrades keep
  ✓ owner            the keypaste app has the vault unlocked and answers
```

Each line that needs you ends with the command or step that fixes it.

## From the desktop app

In Agents, + (Connect an AI tool…) lists the tools found on this computer. Pick one and choose Continue to see the command or lines that set it up; copy them, or let keypaste run it. That also connects the tool in the open vault. A connected tool has Repair… and Disconnect….

## Claude Desktop's extension

Each release from 1.1.0 also has `keypaste-<version>.mcpb`, keypaste's extension for Claude Desktop on macOS and Windows. Open the file and Claude Desktop installs it; it starts the keypaste already on this computer, with the vault you chose. Use it or `keypaste setup`, not both, or Claude gets every tool twice: `setup` says so when it finds the extension.

## To disconnect

```sh
keypaste setup --remove
```

Or Disconnect… in Agents, which first shows the command or lines that take keypaste out of the tool. What the tool could use without asking ends in every vault, and what you set to Never stays; `setup --remove` leaves both as they are. Neither erases what an agent already received; rotate a credential at its provider when that matters.

## Next steps

- [Give an AI agent its first key](start.md)
- [Set what each agent gets](developers/set-what-each-agent-gets.md)
- [keypaste setup](cli/setup.md): every option, each tool, configuration by hand and troubleshooting
