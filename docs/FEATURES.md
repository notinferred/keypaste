# Features

What keypaste can do and how ready each part is. [CHANGELOG](../CHANGELOG.md) lists what changed in each version, [SECURITY](../SECURITY.md#guarantees-and-limits) and [THREATS](../THREATS.md) hold the guarantees and limits, and [the desktop guide](desktop.md) and [CLI commands](cli/README.md) describe how to use each part.

Each point is marked by how ready it is:

- **No mark:** in the published release, keypaste 1.0.1 ([RELEASE](RELEASE.md#published-releases)).
- **`Extension update`:** keypaste's side is released; the browser extension's part is tested but waits for its next store version.
- **Not yet:** said in the point itself.

Tests cover each point. Installed packages are checked by automated runs, not by a person, and the app's screens are checked without a display ([RELEASE](RELEASE.md#installation-verification)). Where something has never run for real, its point says so.

## Downloads

- **Platforms:** The CLI and the bridge for AI tools install on four targets. The desktop app ships as a signed MSI for Windows, a signed and notarized DMG for macOS, and an unsigned AppImage for Linux with its build attestation ([RELEASE](RELEASE.md#published-releases)).
- **Updates:** The app checks at launch and daily, and offers Check now. It installs only when you click, after the checksum and, on macOS and Windows, the signer match. The first update from a real release has not happened yet.

## Vaults

- **Open and create:** A vault is a KeePass file, opened with a password, a key file in any of KeePass's four forms, both, or a YubiKey. The CLI can't open a YubiKey vault and `keypaste init` takes no key file; the app does both. No physical YubiKey has been tested.
- **Quick unlock:** After a lock, Windows Hello or Touch ID unlocks again. When Touch ID can't read a finger, the Mac's password works instead; not yet tried on a real Mac.
- **Default vault:** Chosen in the app or with `keypaste use`, or named with `--vault` or `KEYPASTE_VAULT`.
- **Change access:** Change the password, key file or YubiKey in the app's Settings, or the password and key file with `keypaste access`. A replaced key file is kept as a backup, and the password is never removed.
- **Lock:** By hand, after 30 idle minutes by default, or on minimize if chosen. Closing the window keeps vaults unlocked. A value already handed out stays handed out.
- **Safe saves:** Each save keeps a backup in `<vault>.backups`, merges another program's save, and refuses a save that is stale or would lose data. Data keypaste's KeePass library doesn't know, such as a newer file version's, is kept only in the backup.
- **Saving in the background:** Saves no longer freeze the window, run in the order made, and quitting or locking waits up to 10 seconds for one under way.
- **Backups:** Restore a backup from the unlock screen, or export an encrypted copy. Nothing recovers a forgotten password or a lost key file.
- **One app per vault:** A second copy of the app can't open a vault that is already open. A KeePassXC save behind the app pauses agents until the app merges it.
- **Import:** From KeePass and other password managers, in the app with a plan you can edit, or with `keypaste import`. Only the app imports into a YubiKey vault. Import has not been watched in an installed app ([Import](import.md)).
- **Open With and drag and drop:** `.kdbx` files open from the system or by dropping them on the app. Never run for real.

## Items

- **Items:** Templates, custom fields, tags, web addresses, one-time codes, attachments (up to 5 MiB from the CLI), duplicate and undo. Edit saves the whole item as one revision. There is no auto-type editor.
- **Item kinds:** Each item has one kind; its fields and Edit follow the kind, and New item offers the kinds used last.
- **Database items:** A database item builds its `DATABASE_URL` from its own fields, and users on the same server are grouped together.
- **Fields:** Every field is drawn the same way, so a value doesn't move when you reveal, copy or edit it. Hidden values show 12 dots, and a revealed one stays until you hide it, leave the item or window, or the idle lock.
- **Field types and order:** Text, hidden, web address, email, date, multi-line, one-time code and checkbox, in an order you choose. They are stored in the item, KeePassXC keeps them, and only keypaste reads them. A new field named like a secret starts hidden.
- **Copy and reveal:** A copy is cleared after a time (15 seconds from the CLI), a reveal hides when you leave, and both clear on lock and quit. The app's copies carry clipboard markers; the CLI's copies on macOS and Linux carry none.
- **Use counts:** Copying in the app counts as a use in KeePass's own last-used fields, and search ranks by it. `keypaste get`, agents and browser fill don't count.
- **History:** List, reveal and restore earlier versions of an item. History lives in the same file; it is not a backup.
- **Trash:** Delete, restore, erase and empty. `keypaste rm` moves to Trash too.
- **Tour:** Four short cards the first time a vault is created or opened on a computer, and again from Help › Take the tour.

## Organize and search

- **Folders:** A vault's folders show in the sidebar one level deep, nested ones by their path. Create, rename, delete, and move items by menu or dragging, with Undo. A move warns when it changes which agents see an item, since agents' access matches folder paths.
- **Smart groups:** Saved conditions on tag, kind, folder, title, username, website, field, one-time code, attachment, changes and expiry, stored in the vault. A tag becomes one in one click. Each belongs to one vault.
- **Window layout:** A toolbar over the list, sections by date, grouping by folder, kind or website, accounts on one site folded into one row, and a dot on items needing review.
- **Search:** One search in the title bar for this folder, vault or every unlocked vault. Each word matches on its own, and terms such as `tag:`, `folder:`, `site:` and `changed:7d` narrow it. It shows recent searches and top items, and a search can be saved as a smart group. Search reads names only, never a password, note or hidden field. `keypaste ls` and agents use the same search.
- **Search from any app:** ⌃⌘K or Alt+Shift+K, or Search… in the menu bar, tray and Dock, brings keypaste forward to copy a password, username or code. Not available under Wayland, and not yet pressed by a person.

## Passwords

- **Generator:** `keypaste set <item> --generate` makes a new password, and `set --help` points to `keypaste generate --help` for the options. `keypaste generate` prints one; what it prints is not stored. Options: `--length`, `--no-symbols`, `--no-lookalikes`, and passphrases from the EFF word list with `--words` and `--separator`.
- **More generator options:** `--no-upper`, `--no-lower`, `--no-digits`, `--symbols`, `--exclude`, `--min-digits`, `--min-symbols`, and a passphrase's `--capitalize` and `--number`. A recipe that would rarely be met is refused with what to change.
- **Site rules:** `generate --rules` follows a site's password rules, and `--site <domain>` uses Apple's open list of site rules, bundled and never fetched. A site that allows fewer than 8 characters is refused.
- **Generator in the app:** Opens beside the field it fills, with a preview, length, character choices, passphrase options and a strength meter. A site's rules don't preset it yet.
- **Generator history:** The last 100 generated values are kept in the vault, out of lists, search, agents and browsers, and each item remembers its settings. Other KeePass apps show the history as items under `.keypaste/generated`.
- **Rotate:** Replaces a password in the vault only. Change it at the site too.
- **Security checks:** Secrets in notes, dropped project tags, weak, reused or expiring passwords, weak key protection and sync conflicts ([Security features](security-features.md)). Notes in YAML style or across several lines are not checked. An item can be left out of the checks or hidden from browser fill, stored in the vault so every computer and KeePassXC agree; other dismissals stay on one computer.

## Projects

- **Projects:** A project's variables are fields of items tagged `env:<project>` or `env:<project>:<stage>`. Manage them with `keypaste project` or the app's Projects ([keypaste project](cli/project.md)). `keypaste env` and Environments were renamed `keypaste project` and Projects in 1.0.1.
- **Stages:** Choose one with `--stage` or `keypaste stage`. `prod` and `production` are protected. A folder loads `dev` unless a stage is chosen, and a script or CI job without a terminal must pass `--stage`.
- **Run:** `keypaste run <project> -- <command>` starts a program with a stage's variables. While the app has the vault open it asks there, with no password typed; each run is asked.
- **Export:** `keypaste project export --reveal` writes plaintext ([plaintext limits](../SECURITY.md#plaintext-and-file-limits)).
- **References:** `kp://` references in exports, `run --env-file` and `.env.keypaste` files ([kp:// references](references.md)). A reference can leave out the stage, and IDs keep it working after a rename; a rename made in another app is matched back when only one match fits.
- **Sealed project files:** A folder's `.env.keypaste` is sealed to its project, and each folder must be allowed once on each computer, so a changed or copied file is never used unseen. Seal again, `keypaste project use` and Rotate seal key manage it. Another user's file is skipped on macOS and Linux; on Windows the search stops at home or the repository's root.
- **Moving folder links:** The app moves linked folders from 1.0.0 to sealed files at the first unlock and lists what it moved and what it left. The CLI never moves them; run `keypaste project use` in each folder.
- **Two values for one variable:** When two items in a stage hold different values, keypaste asks which to use and remembers it for the stage. Equal values resolve silently.
- **Shell hook:** zsh, bash, fish and PowerShell load a project's stage when you enter its folder and Allow it, and unload it on leaving or lock. Protected stages never load, and AI tools start without the loaded variables ([keypaste hook](cli/hook.md)).
- **Projects in the app:** Stages, variables, paste a `.env`, import one and convert it to references, export, and copy as `.env`, references or the run command ([Use your vault's env in a project](replace-dotenv.md)). Copy as .env puts the whole stage on the clipboard. Deleting a `.env` leaves it in git history and backups.
- **Undo import:** Converting a `.env` to references can be undone for 7 days. Until then the original is kept, protected, in the vault.
- **Run in CI:** Pipe the master password of a vault holding only what the pipeline needs to `keypaste run --no-session` ([Run in CI](run-in-ci.md)). Scoped tokens and bundles were removed in 1.0.1, with no replacement yet.

## AI agents

- **Bridge:** `keypaste mcp` lets AI tools ask for secrets. It holds no vault and never asks for the master password; the app answers ([The bridge and its tools](mcp.md)).
- **Connect an AI tool:** `keypaste setup` or the app connects Claude Code, Codex, Gemini CLI, Devin, VS Code, Cursor and Claude Desktop ([Connect an AI tool](mcp-setup.md)). On Windows, tools installed with pnpm or yarn are refused; the macOS app opened from Finder misses tools installed through a Node version manager.
- **Tools:** Agents can list item names, ask for one field (`request_credential`) or an attachment, and run a command with injected values when allowed. `request_save` asks you to save a value.
- **Approvals:** The app asks: Deny, Allow once, or Always allow for that agent and field. Up to three requests wait per agent, 45 seconds each. With the app closed, the agent is told to ask you to open it ([How approvals work](approvals.md)). The terminal approver, `keypaste approve`, was removed in 1.0.1.
- **Always allow:** Lasts until the vault locks, by default, and ends at quit or any change to that agent's rules. Agents › Every agent can make it permanent.
- **Runs and edits:** Every run and every edit from a terminal is asked each time.
- **Agents' rules:** Each kind of value is Ask, Allow or Block, for all agents or one. Allow hands values out with nobody asked. Passkeys are always blocked ([Agents' rules](policy.md)). Every agent holds rules all agents follow unless an agent's own page adds an exception, and May run commands is off until you turn it on.
- **Agent names:** The prompt names the agent as it names itself. keypaste can't check that name.
- **Missing values:** With `request_value`, you type a value into keypaste's prompt, never the conversation, to use once or save. keypaste can suggest one it holds under another name. The agent never receives what you type, and a protected stage's value is never offered.
- **Values an agent holds:** `request_save` can hand over a value the agent already has. It always asks, and the item says the value came from that agent until it changes. The agent gets a reference back, never the value.
- **Vault reach:** Agents reach every vault on the computer by default, including ones added later, or only the vaults you pick.
- **Exposure:** Which item paths an agent may see. `setup --expose` was removed in 1.0.1; a narrower setting keeps working until `setup` runs again.
- **Audit log:** Every request, in `~/.keypaste/audit.jsonl`, hash-chained, without values. `keypaste log` reads it and `log verify` checks it; lookups older than 30 days are summarized ([The audit log](audit-log.md)). Each line is signed and anchored in the vault.
- **Activity:** The app's Agents shows each agent's settings, kept answers, waiting request and activity.

## Browser fill

- **Fill:** Pair keypaste's extension once per browser, then fill logins from every open vault ([Browser fill](browser-fill.md)). Tested in Chrome, Edge, Brave, Firefox and LibreWolf. The extension is not in any store yet.
- **Automatic setup:** The app sets up browser fill wherever it finds the extension, and a browser you turn off stays off. It replaces another program's setup only when you confirm. An extension loaded unpacked, or in an unusual profile folder, is not found.
- **Sites that share a sign-in:** From Apple's open list, bundled. An item's switch to fill any page of its domain has no screen yet.
- **Codes, new passwords and saving:** `Extension update` Fills one-time codes, suggests passwords that meet the site's rules, offers to save or update logins with Undo, and drafts logins from sign-up pages.
- **Unlock and pairing:** `Extension update` A click in a login field opens the list, the popup says whether keypaste is locked, closed or unpaired, and a request waiting on an unlock finishes after it.
- **Sign-ins across pages:** `Extension update` A pick fills only the fields shown, and a sign-in split across pages continues within two minutes on the same site.
- **Sign-in frames:** `Extension update` A secure sign-in frame from the page's own site fills as the page. One from another site gets only its own logins, once you trust it.

## Sharing

- **Share links:** `keypaste share` or Share… sends one field or a whole item. Only ciphertext reaches keypaste.com. Links expire, count opens and can be revoked ([Share links](share-links.md)). New links need a six-word passphrase by default.
- **Opening a link:** In the app or with `keypaste share open`, which says how many opens are left before spending one. An added item is tagged `shared` and listed under Shared with me. share.keypaste.com never shows a value, and opening needs no account.
- **Who sent and opened:** As keypaste.com records it; the apps don't sign it.
- **keypaste account:** Needed to make links on keypaste.com; `--endpoint` uses another host with none. Sign in, out, out everywhere, or delete with `keypaste account` or Settings › Account. Not yet: the service's account routes are not deployed.

## CLI

- **Status:** `keypaste` alone shows status; `lock` locks; `doctor` says what to fix, including a tool still using the old bridge.
- **Working beside the app:** While the app has the vault open, edits go to it and it asks you. Attachments, removing attachments and sharing go to it too; `access`, `import` and `project use` are refused then.
- **Script output:** `--json` on every command. A value is printed only with `--reveal`.
- **Exit codes:** 8 means you or your rules refused ([exit codes](cli/README.md#exit-codes)).
- **Renamed commands:** 1.0.1 gave each job one command, such as `set` for `add` and `ls` for `search`. A removed name runs nothing and names its replacement ([Removed commands](cli/README.md#removed-commands)).

## App

- **Notices:** All notices appear at the bottom of the window without covering content.
- **System notifications:** Shown while the app is in the background. No person has seen one yet.
- **Crash reports:** Off unless you turn them on. Not yet: the service that receives them is not switched on.

## KeePassXC compatibility

keypaste supports a tested set of KeePassXC workflows, not everything KeePassXC does. The test class `Keypaste.Core.Tests.KeePassXC.WorkflowsTests` runs them on vaults KeePassXC made with a password, a password and key file, and a key file alone, and KeePassXC reads the whole vault back after every write.

| Run | KeePassXC |
|---|---|
| Every CI run | 2.7.6, Ubuntu 24.04's package |
| A push to `main` | Also the pinned Windows version |
| Dispatch and release runs | The pinned Windows and macOS 2.8.0 |

| Workflow | CLI | Desktop |
|---|---|---|
| Open | `ls` | Unlock with a password, a key file or both |
| Edit and fields | `project set`, `set --field`, `rm --field` | Change the password, notes and web address; add, replace, type, reorder, protect and remove fields |
| Tags | `project tag`, `project untag` | Add and remove a tag |
| Notes review and dropped tags | | Security |
| History, organize, delete and recover | `rm` | Restore a version; rename; Trash |
| Backup, restore, change access, create | `init`, `access` | Restore, export, Settings, Create |

- **Kept after each write:** Custom data, custom fields, tags, auto-type, attachments byte for byte, cipher and key settings, and KeePassXC-Browser's data. A vault older than KDBX 4 is saved as KDBX 4, its original kept as the backup ([What keypaste keeps in a KeePass file](kdbx.md)).
- **Refused, with the vault left unchanged:** A wrong password or key file, a key file keyed by its hash, a `Password` or `otp` field written from the CLI, a malformed project tag, removing a key-file-only vault's only key, `set` on a path two items share, a move or restore onto a name in use, restoring a backup with a wrong password, and creating over an existing vault.
- **Not tested:** A real YubiKey, ChaCha20, an Argon2 vault made by KeePassXC, and custom icons.
