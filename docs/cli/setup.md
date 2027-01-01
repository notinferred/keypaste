# keypaste setup

Connects this computer's AI tools to your vault, or takes keypaste out of them.

## Synopsis

```sh
keypaste setup [--vault <path>] [--tool <a,b>] [--dry-run] [--remove] [--ask-once] [--yes] [--link]
```

## Options

| Option | Effect |
|---|---|
| `--vault <path>` | The vault the tools' bridge asks. Or `KEYPASTE_VAULT`; with neither, the vault chosen with `keypaste use` or in the app. |
| `--tool <a,b>` | Only these tools: `claude-code`, `codex`, `gemini-cli`, `devin`, `vscode`, `cursor`, `claude-desktop`. `--client`, its name before 1.0.1, keeps working until keypaste 2.0. |
| `--dry-run` | Prints every step and changes nothing. |
| `--remove` | Takes keypaste out of each tool, leaving its other servers alone. |
| `--ask-once` | Also stops the AI tool's own question before it finds or asks through keypaste ([below](#ask-once)). |
| `--yes` | Answers the question; needed without a terminal. |
| `--link` | Prints Cursor and VS Code setup links that can reveal local paths. |

Each tool's bridge gets `--client-label` with the tool's id, the agent's name its settings and the audit log follow ([the bridge's flags](../mcp.md#flags)). It finds nothing until it is connected in a vault, which one press in the app's Agents does, and what it gets is then [set there](../policy.md). `--label` and `--expose` were removed in 1.0.1: each exits 1 saying so; choose what it can see in Agents instead. No master password or key file goes into a tool's configuration. Running it again updates a moved vault path. Avoid simultaneous edits to the same file because one can overwrite the other. Where a tool's registration still holds an `--expose` of an earlier `setup` that names less than every item, the plan says before the question that it goes.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | A tool was connected, removed, or found not connected |
| 1 | Usage error |
| 3 | No tool found |
| 6 | Every tool refused |
| 8 | You answered no, and nothing was changed |

<a id="each-tool"></a>

## Each tool

`setup` keeps the first original of a file it edits as `<file>.keypaste-backup`.

| Tool | `setup` writes |
|---|---|
| Claude Code | `claude mcp add --scope user` |
| Codex | `codex mcp add`, into `~/.codex/config.toml` |
| Gemini CLI | `gemini mcp add --scope user`; it starts keypaste only in trusted folders |
| Devin | `devin mcp add -s user` |
| VS Code | your user `mcp.json`, under `servers` with `"type": "stdio"` |
| Cursor | `~/.cursor/mcp.json`; restart Cursor |
| Claude Desktop | its config file, on macOS and Windows |

On Windows, a tool installed with pnpm or yarn is refused.

<a id="ask-once"></a>

## One question instead of two

Many AI tools ask you before they use keypaste, and then keypaste asks you too. After connecting, `setup` offers to stop the AI tool's own question for `find` and `ask`, and shows what it would write; `--ask-once` chooses it without the question. `run`, `save` and `change` keep the AI tool's own question. `setup --remove` takes out what was written and nothing else.

The app offers the same on the tool's page in Agents: its last row, such as Claude Code’s own question, says whether the tool's file holds these lines, and opens a sheet that adds them or takes them out. It looks only for the lines below: a tool you allowed to use keypaste in another way, such as by one rule for all of its tools, still shows as asking.

keypaste still asks you. If you set an agent's reading in Agents to Without asking, though, no question is left: that agent then gets values without you being asked at all.

| Tool | What is written |
|---|---|
| Claude Code | `mcp__keypaste__find` and `mcp__keypaste__ask` in `permissions.allow` of `~/.claude/settings.json` |
| Codex | `[mcp_servers.keypaste.tools.find]` and `[mcp_servers.keypaste.tools.ask]` with `approval_mode = "approve"` in `~/.codex/config.toml` |
| Gemini CLI | a policy file of its own, `~/.gemini/policies/keypaste.toml` |
| Devin | the same two rules as Claude Code, in `~/.config/devin/config.json`, or `%APPDATA%\devin\config.json` on Windows |

Cursor, VS Code and Claude Desktop aren't offered it: keypaste found no documented setting there that stops the question for these two tools alone.

<a id="by-hand"></a>

## By hand

`setup --dry-run` prints the exact entry for each tool. Paths must be absolute; on Windows, escape backslashes in JSON (`"C:\\Users\\you\\keypaste.exe"`). Give each tool its own `--client-label`.

<a id="claude-code"></a>

Claude Code, for one repository:

```sh
claude mcp add --transport stdio --scope project keypaste \
  -- /absolute/path/to/keypaste mcp \
     --vault /absolute/path/to/vault.kdbx \
     --client-label claude-code
```

`--scope project` writes `.mcp.json` in the repository root, which teammates get if you commit it. Its absolute paths can reveal usernames; `--scope local` keeps it to your machine.

<a id="claude-desktop"></a>

Claude Desktop, and any tool that reads `mcpServers` JSON:

```json
{
  "mcpServers": {
    "keypaste": {
      "command": "/absolute/path/to/keypaste",
      "args": [
        "mcp",
        "--vault", "/absolute/path/to/vault.kdbx",
        "--client-label", "claude-desktop"
      ]
    }
  }
}
```

| System | Claude Desktop's file |
| --- | --- |
| macOS | `~/Library/Application Support/Claude/claude_desktop_config.json` |
| Windows | `%APPDATA%\Claude\claude_desktop_config.json` |
| Linux | `~/.config/Claude/claude_desktop_config.json` |
| Windows, Store or MSIX | `%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude\claude_desktop_config.json`, once it has one |

Claude Desktop doesn't see your shell's variables, so with `KEYPASTE_HOME` set, use `setup` or the app's Connect instead.

## Troubleshooting

Start with `keypaste doctor`, which reports the vault, the app that has it open and each tool's registration.

| What you see | What to do |
|---|---|
| The server fails to start | Check the path is absolute and executable, and `~/.keypaste` is writable. |
| The agent is told to ask you to open keypaste | Open the keypaste app and unlock the vault; a bridge given `--approver` reaches only an app on that pipe. |
| Nothing in the audit log | Check `KEYPASTE_HOME`: the app writes in its own home. |
| Protocol errors | Remove wrappers or shell profiles that print to stdout. |
| An old command is refused | It names its replacement. |

## Examples

```sh
keypaste setup --dry-run
keypaste setup --tool claude-code,cursor --vault ~/vaults/work.kdbx
keypaste setup --remove --yes
```

The bridge does not protect against a tool that keeps released values or sends them to a remote model, another local program using an agent's name, or an agent that edits its own tool's configuration ([THREATS](../../THREATS.md) T-3, T-14).
