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
| `app.toml` | App settings, your answer on crash reports, the suggestions you hid, and the date of the terms of use you agreed to, shared by the app and the CLI. If you edit `offline_mode` by hand while the app runs, the `keypaste` command follows it at once and the app from its next start. |
| `recent.toml` | Recent vaults, their key file paths and YubiKey slots. |
| `browser-hosts.toml` | The browsers keypaste set up for its extension and those you turned off, which it never sets up on its own. Deleting it lets keypaste set up every browser its extension is in. |
| `browser-hosts.toml.lock` | Empty. Held while the app, Settings or `keypaste browser` changes the browsers, so none writes over another's change. |
| `folders/` | Each vault's folders this computer allowed to use a project, the automatic loading setting for each link, and the copy of each folder's `.env.keypaste` last verified here, sealed with a key the vault holds. |
| `env-files/` | For each vault, what you chose on this computer for each `.env` it keeps up to date, and what keypaste needs to see that one was changed by hand: the folder and when it was made, the variables' names, which are private keys or left out, and a mark of each value made with a key only the vault holds. It holds no value, and a file's part goes when the file does. |
| `projects.json`, `projects.json.1.0.0` | Left by an earlier version: 1.0.0's list of project folders, with each one's vault, project, stage and command, under its second name once 1.0.1 or 1.0.2 moved it. keypaste no longer reads either file, and only an uninstall takes them. Delete them unless you mean to go back to 1.0.0, which reads `projects.json` and can't read a sealed `.env.keypaste`: 1.0.1 and 1.0.2 kept each folder's original beside it as `.env.keypaste.1.0.0`. If they were stopped partway, a folder can hold your original as `.env.keypaste.<random>.migrating` and an unused sealed copy as `.env.keypaste.<random>.sealing`: rename the first to `.env.keypaste`, replacing a sealed one the move had already put there, and delete the second. |
| `recommendations.json` | Security findings you dismissed on this computer. A weak password you dismiss is kept in the vault instead, as the item left out of Security's checks. |
| `save-counts/` | Each vault's last seen save count, so an older copy is noticed. |
| `browsers.json` | [Browser pairings](browser-fill.md#2-pair-the-browser), as a hash of each extension's key, and the sign-in frames you trusted, each sealed by the vaults open when it was made. |
| `crash-reports/` | Reports waiting to be sent, only while Send crash reports is on, as it is until you turn it off. |
| `uninstalled` | The time an uninstall finished, there until you next open keypaste or the uninstall takes the folder, so an AI tool, a terminal or a browser doesn't start keypaste meanwhile. |

Each vault's file in `folders/` uses version 1 while every link allows automatic loading. Turning it off for any folder writes version 2, which records the choice for every link. Both versions are sealed. An older app or command ignores a version 2 file for the whole vault. Granting folder permission again with that older version replaces the list and allows the hook for the newly authorized folder. Use the same current version for the app and commands to keep your choices.

If keypaste can't prepare a change to the list, the previous settings still apply. Once the vault records a change, it refuses the older list. If keypaste can't finish writing the new list, it tells you to allow each folder again.

If keypaste loses the list or cannot verify it, previous folder permissions no longer count. Use `keypaste run` to approve a folder again. When keypaste detects a missing or invalid list, the first approval starts a new list with automatic loading off. Further approvals can turn it on for those folders. After each approval, check **Folders allowed on this computer** in the project and switch off **Load automatically in the terminal** for each folder you want to use only with explicit commands.

Uninstalling keypaste moves these files to the Trash, but for the parts you keep: the activity log is `audit.jsonl`, and your settings and agent rules are every other file here that keypaste keeps between runs. It deletes the sign-in, crash reports, locks and downloads whatever you keep, then the folder itself when it is `.keypaste` and nothing is left in it. A file keypaste doesn't know stays, and so does everything where keypaste can't remove itself ([Removing keypaste](desktop.md#removing-keypaste)).

Item names and agents' reasons are in the audit log, so treat the folder as sensitive. On Windows it takes its parent folder's permissions, so keep it in a folder only you can read. [Run agents safely](safe-agents.md#what-to-protect) lists which of these an agent's commands must not write.

## In a project

| File | Holds |
|---|---|
| `.env.keypaste` | [`kp://` references](references.md), safe to commit. |
| `.env`, or a name you chose such as `.env.local` | Your project's values, unencrypted, only where you turned that on for the folder ([a normal .env](env-file.md)). Never commit it. |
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
