# Files and environment variables

Where keypaste keeps things on your computer, and the environment variables that change what it reads. None of the files below travels with the vault.

## Beside the vault

| Path | Holds |
|---|---|
| `<vault>.kdbx` | Your vault: a KDBX 4 file KeePassXC and other KeePass apps open. [What keypaste keeps in it](kdbx.md). |
| `<vault>.backups/` | Recent, daily and weekly [backups](desktop.md#backups) beside the vault. They cover a bad save, not a lost disk. |

## keypaste's home

`~/.keypaste` on Linux and macOS, `%USERPROFILE%\.keypaste` on Windows, or the folder `KEYPASTE_HOME` names.

| Path | Holds |
|---|---|
| `audit.jsonl` | The [audit log](audit-log.md): one line per call, never a value. |
| `agents/` | The [agents' settings](policy.md#where-they-are-kept) for each vault, sealed with a key the vault holds. Beside them, a `.lock` file keeps two changes to one vault's rules apart, and a `.next` file holds a change waiting to take its place. `old/` keeps up to three copies each of a vault's replaced settings and waiting changes, and up to three damaged `agents.id` files. For each earlier format it keeps the first original (`<vault>.before-1.1.0.toml` or `<vault>.before-1.2.0.toml`) and up to three more distinct originals. None of these copies decides a request. |
| `app.toml` | App settings, your answer on crash reports, the suggestions you hid, and the date of the terms of use you agreed to, shared by the app and the CLI. If you edit `offline_mode` by hand while the app runs, the `keypaste` command follows it at once and the app from its next start. |
| `recent.toml` | Recent vaults, their key file paths and YubiKey slots. |
| `browser-hosts.toml` | The browsers keypaste set up for its extension and those you turned off, which it never sets up on its own. Deleting it lets keypaste set up every browser its extension is in. |
| `browser-hosts.toml.lock` | Empty. Held while the app, Settings or `keypaste browser` changes the browsers, so none writes over another's change. |
| `folders/` | Left by an earlier version: the folders this computer allowed to use a project. keypaste no longer reads or changes it, and only an uninstall takes it. |
| `env-files/` | For each vault, what you chose on this computer for each `.env` it keeps up to date, and what keypaste needs to see that one was changed by hand: the folder and when it was made, the variables' names, which are private keys or left out, and a mark of each value made with a key only the vault holds. It holds no value, and a file's part goes when the file does. |
| `projects.json`, `projects.json.1.0.0` | Left by an earlier version: 1.0.0's list of project folders, with each one's vault, project, stage and command, under its second name once 1.0.1 or 1.0.2 moved it. keypaste no longer reads either file, and only an uninstall takes them. Delete them unless you mean to go back to 1.0.0, which reads `projects.json`: 1.0.1 and 1.0.2 kept each folder's original beside it as `.env.keypaste.1.0.0`. If they were stopped partway, a folder can hold your original as `.env.keypaste.<random>.migrating` and an unused sealed copy as `.env.keypaste.<random>.sealing`: keep the first, and delete the second. |
| `dismissed-env-changes.txt` | Which notices about a key another copy of a vault changed you dismissed on this computer, as random IDs: no name and no value. |
| `projects-in-view.txt` | Which environment of each project was last in view in the app on this computer, as random IDs: no name and no value. |
| `recommendations.json` | Security findings you dismissed on this computer. A weak password you dismiss is kept in the vault instead, as the item left out of Security's checks. |
| `site-icons/` | Each vault's website icons, so an unlock doesn't ask for them again, encrypted with a key the vault holds. Deleting one makes keypaste ask again. |
| `save-counts/` | Each vault's last seen save count, so an older copy is noticed. |
| `browsers.json` | [Browser pairings](browser-fill.md#2-pair-the-browser), as a hash of each extension's key, and the sign-in frames you trusted, each sealed by the vaults open when it was made. |
| `agent-connections.json` | A random ID for each agent you connected or disconnected on this computer, which a vault's rules hold too. An agent whose IDs differ isn't connected, and while the file is gone none is. |
| `agent-connections.json.lock` | Empty. Held while those IDs change. |
| `never-save.json` | The sites where keypaste [never offers to save](browser-fill.md#4-codes-new-passwords-and-saving) and the day you chose each, in the clear, one list for every browser paired on this computer. No vault holds it. |
| `never-save.json.lock` | Empty. Held while that list changes. |
| `crash-reports/` | Reports waiting to be sent, only while Send crash reports is on, as it is until you turn it off. |
| `open-at-login` | An empty file that keeps the app from adding itself to your login items again. All copies for your user account share this file in `~/.keypaste`, even with `KEYPASTE_HOME` set. The system keeps the switch itself. |
| `uninstalled` | The time an uninstall finished, there until you next open keypaste or the uninstall takes the folder, so an AI tool, a terminal or a browser doesn't start keypaste meanwhile. |

Uninstalling keypaste moves these files to the Trash, but for the parts you keep: the activity log is `audit.jsonl`, and your settings and agent rules are every other file here that keypaste keeps between runs. It deletes the sign-in, website icons, crash reports, locks and downloads whatever you keep, then the folder itself when it is `.keypaste` and nothing is left in it. A file keypaste doesn't know stays, and so does everything where keypaste can't remove itself ([Removing keypaste](desktop.md#removing-keypaste)).

Item names and agents' reasons are in the audit log, so treat the folder as sensitive. On Windows it takes its parent folder's permissions, so keep it in a folder only you can read. [Run agents safely](safe-agents.md#what-to-protect) lists which of these an agent's commands must not write.

## In a project

| File | Holds |
|---|---|
| `.env.keypaste` | Written by an earlier version to link the folder to a project. It holds no value. keypaste no longer reads, changes or deletes it, so delete it yourself when you no longer need it. |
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
