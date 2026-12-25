# Connect an AI tool

Your AI tools will start keypaste's bridge, `keypaste mcp`, and ask your vault for one value at a time, which you approve.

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
can see        what Every agent's rules and its own page allow, in the keypaste app's Agents or `keypaste agents`
run            offered; no agent runs anything until you turn run on for every agent or on its page

  claude-code      claude mcp add --scope user --transport stdio keypaste -- /home/you/.local/bin/keypaste mcp …
  codex            not installed on this machine
  cursor           edit /home/you/.cursor/mcp.json: set mcpServers.keypaste {…}; keeps the original as /home/you/.cursor/mcp.json.keypaste-backup
```

Nothing changes. No master password or key file goes into a tool's configuration.

## 2. Connect

```sh
keypaste setup
```

```
Connect keypaste to these 2 tools? [y/N] y
  claude-code      configured; start a new Claude Code session to load it
  cursor           configured; the original is kept as /home/you/.cursor/mcp.json.keypaste-backup; restart Cursor to load it
```

A tool that was already open loads keypaste after the step its line names, such as a new session. Running `setup` again is safe.

## 3. Open the vault in the app

Open the keypaste app and unlock the vault. The app is what answers agents: with the vault open in no app, every request is refused, and the agent is told to ask you to open keypaste to answer.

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

In Agents, + (Connect an AI tool…) lists the tools found on this computer, starting none until you pick it. Connect… beside one shows what it changes and, with more than one vault, asks which it can reach: All vaults, including vaults you add later, or Only these. Connect writes it. A connected tool has Repair… and Disconnect….

## Claude Desktop's extension

Each release from 1.1.0 also has `keypaste-<version>.mcpb`, keypaste's extension for Claude Desktop on macOS and Windows. Open the file and Claude Desktop installs it; it starts the keypaste already on this computer, with the vault you chose. Use it or `keypaste setup`, not both, or Claude gets every tool twice: `setup` says so when it finds the extension.

## To disconnect

```sh
keypaste setup --remove
```

Or Disconnect… in Agents, which asks first, showing exactly the lines it removes from the tool's settings file, or the tool's own command it runs, with Cancel as the default. Its rules in keypaste stay. Neither erases what an agent already received; rotate a credential at its provider when that matters.

## Next steps

- [Give an AI agent its first key](start.md)
- [Set what each agent gets](developers/set-what-each-agent-gets.md)
- [keypaste setup](cli/setup.md): every option, each tool, configuration by hand and troubleshooting
