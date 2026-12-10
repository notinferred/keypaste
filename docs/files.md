# Files and environment variables

Where keypaste keeps things on your computer, and the environment variables that change what it reads. None of the files below travels with the vault.

## Beside the vault

| Path | Holds |
|---|---|
| `<vault>.kdbx` | Your vault: a KDBX 4 file KeePassXC and other KeePass apps open. [What keypaste keeps in it](kdbx.md). |
| `<vault>.backups/` | Copies made by the first save after each unlock: recent, daily and weekly ([Backups](desktop.md#backups)). They cover a bad save, not a lost disk. |

## keypaste's home

`~/.keypaste` on Linux and macOS, `%USERPROFILE%\.keypaste` on Windows, or the folder `KEYPASTE_HOME` names.

| Path | Holds |
|---|---|
| `audit.jsonl` | The [audit log](audit-log.md): one line per call, never a value. |
| `agents/` | The [agents' rules](policy.md#where-they-are-kept) for each vault, sealed with a key the vault holds. |
| `app.toml` | App settings, your answer on crash reports, the date of the terms of use you agreed to and whether the app's tour was seen, shared by the app and the CLI. |
| `recent.toml` | Recent vaults, their key file paths and YubiKey slots. |
| `browser-hosts.toml` | The browsers keypaste set up for its extension and those you turned off, which it never sets up on its own. Deleting it lets keypaste set up every browser its extension is in. |
| `browser-hosts.toml.lock` | Empty. Held while the app, Settings or `keypaste browser` changes the browsers, so none writes over another's change. |
| `folders/` | Each vault's folders this computer allowed to use a project, with the copy of each folder's `.env.keypaste` last verified here, sealed with a key the vault holds. |
| `projects.json.1.0.0` | 1.0.0's list of project folders, kept unused for one release after the app moved each into its folder's sealed `.env.keypaste`. Until every vault it names has been unlocked once in the app, it stays `projects.json`. 1.0.0 can't read the sealed files, so to go back to 1.0.0, rename it to `projects.json`, rename each folder's `.env.keypaste.1.0.0`, the original the move kept, back to `.env.keypaste`, and remove the `.env.keypaste` files that hold only a project line and seal. |
| `recommendations.json` | Security findings you dismissed on this computer. A weak password you dismiss is kept in the vault instead, as the item left out of Security's checks. |
| `save-counts/` | Each vault's last seen save count, so an older copy is noticed. |
| `browsers.json` | [Browser pairings](browser-fill.md#2-pair-the-browser), as a hash of each extension's key, and the sign-in frames you trusted, each sealed by the vaults open when it was made. |
| `crash-reports/` | Reports waiting to be sent, only while Send crash reports is on. |
| `uninstalled` | The time an uninstall finished, there until you next open keypaste, so an AI tool, a terminal or a browser doesn't start keypaste meanwhile. |

Item names and agents' reasons are in the audit log, so treat the folder as sensitive. On Windows it takes its parent folder's permissions, so keep it in a folder only you can read. [Run agents safely](safe-agents.md#what-to-protect) lists which of these an agent's commands must not write.

## In a project

| File | Holds |
|---|---|
| `.env.keypaste` | [`kp://` references](references.md), safe to commit. |
| `.mcp.json`, `.codex/config.toml`, `.cursor/mcp.json` | An AI tool's project configuration, which can start the bridge ([keypaste setup](cli/setup.md#each-tool)). |

`keypaste setup` and the app's Connect keep the first original of a file they edit as `<file>.keypaste-backup`.

## Environment variables

| Variable | Sets |
|---|---|
| `KEYPASTE_VAULT` | The vault, when a command gets no `--vault`. Otherwise the vault chosen with `keypaste use` or in the app. |
| `KEYPASTE_KEYFILE` | The vault's key file, in place of `--keyfile`. |
| `KEYPASTE_HOME` | keypaste's home folder, in place of `~/.keypaste`. The approver writes the audit log in its own home. |
| `KEYPASTE_APPROVER` | Which approver's pipe to use, in place of `--approver`; needed only when you run more than one. |
| `KEYPASTE_SHARE_URL` | The share service, in place of `--endpoint` ([Share links](share-links.md)). |

An AI tool started from your desktop, such as Claude Desktop, does not see your shell's variables, so set the vault in its configuration or with `keypaste setup`.
