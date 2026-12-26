# Features

What keypaste can do, on which surface, and in which version, reviewed against source and tests on 2026-11-12, with each version checked against the `v1.0.0` tag on 2026-12-04. Versions use [RELEASE's states](RELEASE.md#states), and each published version's record is in [Published releases](RELEASE.md#published-releases). **Unreleased** marks what is implemented in the source on `main` after the latest published version.

[SECURITY](../SECURITY.md#guarantees-and-limits) and [THREATS](../THREATS.md) own the guarantees and limits. [CHANGELOG](../CHANGELOG.md) lists each change.

## Older command names in v0.3.0

The guides use 1.0.1's names. This table maps `v0.3.0`'s to 1.0.0's, and the [next](#command-names-changed-in-101) maps 1.0.0's to 1.0.1's.

| `v0.3.0` | 1.0.0 |
|---|---|
| `keypaste agent` | `keypaste approve` (removed in 1.0.1) |
| `keypaste-mcp`, a second binary | `keypaste mcp` |
| `keypaste get <entry> --show` | `keypaste get <entry> --reveal` |
| `~/.keypaste/policy.toml` and `keypaste policy ls` | Agents' settings for each vault in `~/.keypaste/agents/` and the desktop's Agents |
| A variable is an item `env/<project>/<NAME>` | A variable is a field of an item tagged `env:<project>`, by default `env/<project>/.env` |
| `rm` deletes for good | `rm` moves to Trash |

## Command names changed in 1.0.1

A removed name runs nothing: it exits 1 and names its replacement, or says it was removed.

| 1.0.0 | 1.0.1 |
|---|---|
| `keypaste add <item>` | `keypaste set <item>` |
| `keypaste search <text>` | `keypaste ls <text>` |
| `keypaste rotate <item>` | `keypaste set <item> --generate` |
| `keypaste field ls` and `attachment ls` | `keypaste show <item>` |
| `keypaste field mv <item> <name> <new-name>` | Rename the field in the keypaste app |
| `keypaste field rm` | `keypaste rm <item> --field <name>` |
| `keypaste attachment add` and `attachment replace` | `keypaste set <item> --attach <file>` |
| `keypaste attachment rm` | `keypaste rm <item> --attachment <name>` |
| `keypaste attachment save` | `keypaste get <item> --attachment <name> -o <file>` |
| `keypaste env ls`, `env ls <project>` and `env pull` | `keypaste project ls`, `project show <project>` and `project import` |
| `keypaste env set`, `rm`, `export`, `diff`, `tag` and `untag` | The same verb under `keypaste project` |
| `-p`, `--profile` and `--profiles` on `run` and the project commands | `-s`, `--stage` and `--stages`; the old flags still work through 1.x and print a one-line notice |
| The app's Environments and its Environment template | Projects and the Project template |
| The item kind `environment`, stored in the vault and returned to agents | `project`. The vault upgrade at first unlock renames the kind in items and their history and saves the change. |
| `keypaste clients [<agent>] [--set …] [--run …] [--forget …] [--remove]` | The desktop's Agents, `keypaste agents rm <agent>` and `keypaste agents start-over` ([keypaste agents](cli/agents.md)) |
| `keypaste setup --client <a,b>` and `keypaste log --client <text>` | `setup --tool` and `log --agent`; the old flag keeps working with a notice until 2.0 |
| `keypaste share --print`, `project export --dotenv` and `project export --force` | `--reveal`, `--reveal` and `--yes`, which also answers `export`'s new question before replacing a file; the old flags still work through 1.x and print a one-line notice |
| `keypaste setup --label` and `--expose` | Removed: `setup` names each agent after its tool, and a kind of value is blocked in the app's Agents |
| `keypaste approve` | Removed: the keypaste app answers agents, so open it; `approve`, `agent` and `mcp serve` say so and run nothing |
| `keypaste` alone's "held by" row | "open in", naming the app that has the vault open |
| `keypaste token`, `run --token` and `run --bundle` | Removed, with no replacement yet: in CI, use a vault that holds only what the pipeline needs ([Run in CI](run-in-ci.md)) |

## CLI

| Capability | Version | Note |
|---|---|---|
| Vaults: `init`, `--vault` or `KEYPASTE_VAULT` | `v0.3.0` | 1.0.0 adds a default vault, chosen in the app or with `keypaste use` |
| Key files: `--keyfile` or `KEYPASTE_KEYFILE`, all four KeePass forms | 1.0.0 | `init` takes none; a YubiKey vault is refused, pointing to the desktop |
| `keypaste unlock-methods` (`access` before 1.1.0): change the master password, add, replace or remove a key file | 1.0.0 | Keeps the replaced file as a backup; never removes the password ([T-28]) |
| Items: `add`, `ls`, `get` to a clipboard cleared after 15 seconds, `rm` | `v0.3.0` | 1.0.1 folds `add` into `set` |
| Items: `set`, `show`, finding items, a generated replacement password, custom fields, attachments up to 5 MiB, `get <item> totp` | 1.0.0 | Trash and backups are the desktop's; 1.0.1 renames the commands ([1.0.1 names](#command-names-changed-in-101)) |
| Items: `set --username`, `--url` and `--notes`, asking a new item's password as `add` did, `get --field` for any field, `show` listing attachments | 1.0.1 | A 1.0.0 app refuses `set --username`, `--url` and `--notes` sent to it, asking to be updated |
| Field types: `set --field --type <type>` in place of `--plain`, or a type guessed from the field's name and value; `show` naming each field's type, and `show --json` and `get --json` each field as `{name, type, release}`; `get` and `show --reveal` giving a one-time code's current code and a Private key or Passkey nothing unless a rule confirmed in the app allows it; `set --attach` creating the item it names | Unreleased | An app from 1.0.2 or earlier refuses this version's command, and the other way round ([T-8]) |
| Passwords: `--generate`, `--length`, `--no-symbols`, `--no-lookalikes` | `v0.3.0` | 1.0.1: `keypaste generate` prints one and lists these flags in its help, where `set --help` points |
| Passphrases: `--words`, `--separator`, and `keypaste generate`, which stores nothing | 1.0.0 | EFF word list |
| Generator flags: `--no-upper`, `--no-lower`, `--no-digits`, `--symbols`, `--exclude`, `--min-digits`, `--min-symbols`, and a passphrase's `--capitalize` and `--number` | 1.0.1 | A recipe a fair draw would rarely meet is refused with what to change; a 1.0.0 app holding the vault doesn't make a change using these flags |
| A site's rules: `generate --rules '<passwordrules>'`, and `--site <domain>` from Apple's password-manager-resources rules, bundled and never fetched | 1.0.1 | A site allowing fewer than 8 characters is refused, since keypaste generates no shorter password |
| Core: an item's remembered generator settings and a generator history of 100 values in the vault, out of lists, search, agents and browsers; a strength estimate of a value from KeePass's estimator | 1.0.1 | `set --generate` keeps each value there and remembers its recipe on the item; another KeePass app shows the history as entries under `.keypaste/generated` ([T-71]) |
| App: the generator popover at any password or hidden field and Generate ▾, with a password ready to Apply, its length and characters one step away, and strength, passphrases and look-alikes under More; Apply keeps the value in the generator history and Save remembers the settings on the item; an item's own Generated passwords table above Details, each value masked with Reveal and Copy, and the generator history's sheet, each value masked with its item and when it was kept, `Opt+Cmd+G` on a Mac | 1.0.1 | A site's rules don't preset the popover yet; a value used in New item is kept for no item until Save moves it to the new item ([T-71]) |
| Projects: `project import`, `set`, `ls`, `rm`, `export --reveal`, and `run <project> -- <command>` | `v0.3.0` | `--reveal`, `--dotenv` before 1.0.1, writes plaintext ([plaintext limits](../SECURITY.md#plaintext-and-file-limits)) |
| Projects by tag: `env:<project>` or `env:<project>:<stage>`, `project tag`, `project untag`, `--stage`, `project diff`, protected `prod`, `production`, `prod-…` and `production-…` | 1.0.0 | A `v0.3.0`-layout item is no longer a variable |
| References: `kp://` in an agent's `run` and in `share` | 1.0.0 | |
| Variables as items: each variable with its own value an item `env/<project>/<KEY>`, titled with its name, typed and tagged into its stage; `project set --type`; every value hidden until a person marks its key "not secret" in the app; `project import`, `--link` storing a reference to a field that already holds the value, and `--from-item` reading a `.env` from an item's notes or attachment; a run receiving a Checkbox as `true` or `false`, a Date as `yyyy-MM-dd` and a one-time code as its current code | Unreleased | A lower-case variable counts only on the item titled with its name; the upgrade moves a `.env` item's variables to items of their own |
| File variables: a project item's attachment named like a variable reaches an agent's `run` as a path keypaste serves from memory while the command runs, an in-memory file on Linux and a pipe on macOS and Windows | Unreleased | On macOS and Windows a tool can't seek in it, learn its size or map it, and needs `get --attachment -o` instead; macOS run on a developer's Mac only ([T-87]) |
| Field references: a field whose whole value is `{REF:<T\|U\|P\|A\|N>@I:<UUID>}` or `kp:///<group>/<title>?id=<UUID>#<field>` gives its source's value under the source's type and rule, on every path, up to 10 steps | Unreleased | A missing source, a loop or a reference by title, text or path is refused; a value reaching another item only through a placeholder is refused to agents, runs and share links ([T-88]) |
| Vault upgrade: a vault an earlier keypaste used is upgraded once at its first unlock, asked first in the app or a terminal, after a copy kept four weeks in its backups folder: field types renamed and guessed, variables moved to items of their own, agents' rules reset to each type's default with Always block answers kept; each later unlock converts again what an older keypaste or a merge brings back; a newer format refused | Unreleased | A command that can't write the vault refuses; a device on 1.0.2 or earlier releases setup keys, private keys and passkeys under its old rules until updated ([T-86]) |
| Every project command takes the project as its first operand; `project show` replaces `env ls <project>` | 1.0.1 | |
| Variable IDs: one record per project in `.keypaste/projects` with the project's, its stages' and its variables' IDs, made the first time a reference is copied; `?id=` on references, resolved by ID first; renames in keypaste keep the IDs, and a field or project tag renamed in another app is matched back at unlock when only one match fits | 1.0.1 | Anything less clear is left, and the app does not list it yet |
| Your own commands with a project's values: `keypaste run`, the shell hook `keypaste hook` with `keypaste stage`, a folder's sealed `.env.keypaste` with Allow this folder and `keypaste project use`, and Import and convert to references | `v0.3.0` to 1.0.2 | Removed, unreleased: each command is unknown, and files already on disk are left alone. An agent's `run` stays ([T-31], [T-65], [T-75], [T-76]) |
| A project folder's normal `.env`, kept up to date from the open vault for each folder where the person turned it on; its stage switched in one step; a change by hand shown and never written over; Git looked at first ([A normal .env](env-file.md)) | Unreleased, with no screen yet | Core and the app's keeper only; the `keypaste` command has nothing for it |
| Scoped tokens: `token create` for CI, and bundles | 1.0.0; removed in 1.0.1 | `token` says it was removed and runs nothing; a vault's tokens are left as they are ([T-32]) |
| A value from a file: `--value-file <file>` on `set`, for the password or one `--field`, and on `project set`, saves a UTF-8 file of up to 32 KiB whole; more lines piped or pasted than `set`, `project set`, `share`, `init` or `unlock-methods` reads, and piped text that isn't UTF-8, save nothing | Unreleased | A pipe left silent for two seconds counts as finished, so lines that come later are not seen ([T-43]) |
| Edits while the app has the vault open go to the app, which asks you | 1.0.0 | At most 64 KiB per request; 1.0.1 sends `set --attach`'s file of up to 5 MiB ahead in parts, one file at a time, and `rm --attachment`, `share`, `share revoke` and `share open --add`, all refused before; `access` and `import` stay refused ([T-43]) |
| `--json` on every command a script reads, writes included, each write printing one object of what it did and no value; a value only with `--reveal` | 1.0.1 | `import --json --dry-run` is refused |
| Exit codes 0–8 and 130, listed in help and [CLI commands](cli/README.md#exit-codes); 8 when you or a rule you set refused. Unreleased: 9 when `uninstall` leaves only AI tools it names | 1.0.1 | An app older than 1.0.1 sends no reason with a refused run or `agents` change, so its Deny exits 2 |
| `keypaste import` of a KDBX file or another manager's export | 1.0.0 | Not a YubiKey vault; the desktop's import can |
| Share links: `keypaste share` uploads only ciphertext, of one field or the whole item (`--field item`), always under the item's title; links expire, count opens and can be revoked, and Security › Shared links says who opened each, as keypaste.com recorded it | 1.0.0 | Links on keypaste.com need a keypaste account; `--endpoint` needs none ([T-33]) |
| A share link's passphrase in the app: None until you choose Generate one or Type your own…, at least 20 characters, shown hidden before and after the link is made; `keypaste share` still makes one by default | Unreleased | Without one, whoever gets the link opens it until its views or time run out ([T-33]) |
| Opening a share link in keypaste: the app's sheet, which says how often the link opens and what opening tells the sender before a view is spent, then asks for a passphrase and names the sender once it opened, and asks before closing one that won't open again, or `keypaste share open <link> --reveal` / `--add`, which from 1.0.1 opens as your keypaste account when signed in, saying so before a view is spent; an item added from a link is tagged `shared`, says who shared it in its notes and is listed under Shared with me; share.keypaste.com never shows a value | 1.0.0 | Needs the service's hand-off page; a host other than keypaste.com is fetched from only once agreed to; who sent and who opened a link is keypaste.com's word, not signed by the apps ([T-33]) |
| keypaste account: `account login`, `status`, `logout [--everywhere]`; a sign-in link confirms only a sign-in this computer asked for, or the page's code is typed in | 1.0.0 | The service's account routes are deployed ([T-62]) |
| `keypaste uninstall`: lists and removes what keypaste added to this computer, only what keypaste wrote, keypaste's Windows Hello key and a Mac's Touch ID keys included, each through the app installed with it, then removes keypaste itself and its files in `~/.keypaste`, but for the settings and rules or the log you keep, or names what does where it can't; with `--yes` it leaves both and names the route's own removal command; refuses while the app runs; a key it couldn't check is listed and doesn't leave the removal unfinished; an AI tool it can't be taken out of is named with its settings file and holds nothing back, with exit code 9; once finished, nothing starts keypaste for a request until the person opens it. The MSI's uninstall and Scoop's uninstall run it themselves; Homebrew, apt, dnf, the Mac app and archives leave it to the person first, and Homebrew's cask and formula say so | 1.0.2; removing keypaste itself unreleased | Run against temporary homes in tests only, keypaste's own removal with stand-ins for each system's tools; each route's removal is checked only by release exercises not yet run; the macOS link's removal not run as an administrator; neither key has been read through a real installed app |
| `keypaste` alone (status), `lock`, `doctor` | 1.0.0 | `doctor` says which keypaste account is signed in, from this computer alone |
| `keypaste update`: the installed and latest versions, how this copy was installed and the command that updates it | 1.0.2 | Asks dl.keypaste.com only when run and installs nothing; Homebrew's formula, Scoop, apt and dnf are recognised by where each installs keypaste and keypaste's record in it; apt and dnf before either publishes it ([T-9]) |
| Audit log: `log`, `log verify`, `log verify --expect <hash>` | `v0.3.0` | 1.0.0 adds `--json` and `--checkpoints`; 1.0.1 signs each line and checks the vault's anchor ([T-5]) |

## MCP bridge and approvals

| Capability | Version | Note |
|---|---|---|
| Bridge, holding no vault and never asking for a master password | `v0.3.0` | `keypaste mcp` in 1.0.0; `doctor` flags a client still on `keypaste-mcp` |
| Tools: `list_entry_names` and `request_credential`, one field of one item | `v0.3.0` | |
| Tools: `request_attachment`, `request_save`, and `run`, with `--allow-run` until 1.0.2 and always from then on | 1.0.0 | [T-35], [T-54] |
| Five tools, `find`, `run`, `ask`, `save` and `change`, in place of the nine before; a call to an earlier one does nothing and names the one to call | 1.1.0 | An AI tool that had allowed an earlier tool by name asks again ([the tools](mcp.md#the-tools-of-10)) |
| Tool: `request_save` without `value`: a value the person types is marked typed for that agent, as `request_value`'s save is | 1.0.1 | That agent is asked every time it asks for it ([T-77]); unreleased: it asks as the setting for that key says |
| Tool: `save` with `value`, a value the agent holds: saved as a new or existing key once allowed, the field marked as supplied by that agent in Details and the log until the value changes, the agent told where and its reference, never the value | 1.0.1; unreleased: Save keys it was given can be set to Without asking, and a save over a value always asks | A person who saves without checking keeps the value ([T-79]) |
| A variable two items in a stage hold with different values: an agent's run waits on the person's pick on a card, kept for the stage and shown and changed in Projects; equal values resolve silently | 1.0.1 | Only the person picks ([T-13]) |
| `ask` for a key keypaste doesn't hold: typed or generated on a card and saved, or replaced where the key has a value; another environment's value offered, never production's and never for production | 1.0.1; unreleased: Use once, Save as a field, Link to a project variable and suggestions under other names are gone | The agent never receives a typed value ([T-77], [T-78]) |
| Terminal approver `keypaste agent`, with time-limited grants and `policy.toml` rules | `v0.3.0`; as `keypaste approve` 1.0.0; removed in 1.0.1 | The keypaste app alone answers agents; with it closed, an agent's request starts it and waits on its unlock screen, and is refused, with the agent told to ask the person to open keypaste, when only the command is installed or the app can't start |
| Approvals: Deny, Allow once, and Always allow for a named agent, in the desktop app | 1.0.0 | Up to three waiting per agent, 45 seconds each ([T-36]); unreleased: Always allow says what it covers and until when, and also covers commands and saves |
| One card for every agent request, under the menu bar or tray icon: who asks, the question, the keys, the agent's reason apart from them, Details for the rest, Deny, Allow once and Always allow with its second step | Unreleased | Opens with nothing focused; the unlock card's field is the one exception ([T-2], [T-7]) |
| One waiting line for agents, terminal edits and a browser's requests: at most 12, three per asker, "n of N" with arrows, each card's 45 seconds starting on its turn, a browser's request at the front; an expired card stays until dismissed; the bridge, CLI and browser relay wait as long as the requests ahead could take | Unreleased | [T-11] |
| Moving 1.0.0's `projects.json` into each folder's sealed `.env.keypaste` at a vault's first unlock in the app | 1.0.1 | Removed, unreleased: the file is no longer read |
| Always allow lasts until the vault locks unless the person picks another end on the card | 1.0.1; unreleased: chosen on each card | Ends with the agent's connection too ([T-73]) |
| Runs and terminal edits asked each time | 1.0.0 | Unreleased: a run asks as the setting for its keys says; a terminal edit still has no standing answer |
| Agents' rules: each kind of value is Ask, Allow or Block, with per-agent rules; passkeys always blocked | 1.0.0 | Allow releases with nobody asked ([T-13], [T-14]); unreleased, replaced by rules by type |
| Settings for places: what agents may use, see, read, add and change, for everything, all development or production keys, a project's environment, an item or a folder, each Without asking, Asks or Never, for all agents or one, the more exact place deciding and of two for one place the stricter; every request asks until something is set, and a one-time code's setup key, a Private key and a Passkey are never read into a conversation; each type's release form, such as a one-time code's current code only; listings naming each field as `{name, type, release}`; prompts and log lines naming the type and what it gives | Unreleased | Seen and changed only in the app; a tool gets nothing from a vault until it is connected there; a type changed outside this computer's app keeps the stricter decision until confirmed there ([T-8], [T-13], [T-86]) |
| Waiting to unlock: a request to a locked vault waits up to 45 seconds on its unlock screen, then goes on or is refused. Agents and browsers wait; a listing or search waits only where no other vault answers. | 1.0.2 | The window comes forward without the keyboard, the field asleep until Unlock. Unreleased: the unlock card comes up in the icon's corner instead, for a browser too, unless keypaste's window is the one in use or the vault needs a YubiKey or a key file to be chosen, and takes the master password after a second with nothing typed. Checked on macOS only; Windows and Linux are best effort ([T-7], [T-69], [T-81]) |
| Starting keypaste for a request: with keypaste closed, an agent and a browser's unlock click start the app installed beside them, which puts up the vault's unlock card; the request waits there. A command installed alone starts nothing | 1.0.2 | At most once every 30 seconds per requester kind and vault; a failed start refuses. Tested with a fake start; the real start is checked by hand on each system before release (desktop checklist 53 to 56) ([T-39], [T-81]) |
| Several prompts waiting their turn each say "1 of N", and the next opens where the last was | 1.0.2 | Each keeps its own 45 seconds ([T-11]) |
| All agents: one set of settings every agent follows, and an agent's page holding only what differs for it | 1.0.1, as Every agent. Unreleased: for places, above | An agent with no name never runs a command |
| Exposure: `--expose` globs | `v0.3.0` | 1.0.0: `setup` and Connect register `--expose '**'`; 1.0.1 removes `setup --expose`, and the bridge still honours a narrower glob until `setup` runs again ([T-4]); unreleased: it limits only a bridge without a name, and what a named agent sees is set under Can see |
| Vault reach: `--all-vaults`, every vault of the local account read at each bridge start, Connect's default; Only these pins vaults with `--vault`; an agent's Vaults row and Change… | 1.0.0 | Reaches vaults added later; under another `KEYPASTE_HOME` or with `KEYPASTE_APPROVER`, Only these alone ([T-63]); unreleased: Connect no longer asks which vaults, and a tool gets nothing in a vault until it is connected there |
| Client setup: `keypaste setup` for Claude Code and Codex, printed configuration for Cursor and Claude Desktop | `v0.3.0` | |
| Client setup for Gemini CLI, Devin, VS Code, Cursor and Claude Desktop; the desktop's Connect an AI tool… | 1.0.0 | On Windows, pnpm or yarn installs are refused; the macOS app opened from Finder misses Node version manager installs ([T-40]) |
| One vault open in one app: a second desktop is refused | 1.0.0 | 1.0.2 and earlier refuse agents from a KeePassXC save behind the app until it merges; unreleased, their requests wait up to 45 seconds for it ([T-29], [T-11]) |
| Audit log: every call in `~/.keypaste/audit.jsonl`, hash-chained, without the released value | `v0.3.0` | 1.0.0 summarizes lookups older than 30 days ([T-5]) |

## Desktop app

Every row is 1.0.0 unless its note names 1.0.1. [The desktop guide](desktop.md) describes the app. Screens are checked headless, and installed packages were driven on runners, not by a person ([RELEASE](RELEASE.md#installation-verification)).

| Capability | Note |
|---|---|
| Open and create with a password, key file, both or a YubiKey; Windows Hello, or Touch ID or the Mac's password, after a lock | Not run against a physical YubiKey; the Mac's password not run on a real Mac ([T-37], [T-44]) |
| Change access in Settings › This vault › Unlock methods: each method, password, key file and YubiKey, with its state and its own Change… opening its form in place | [T-28]; unreleased: Unlock methods replaces Vault access |
| Items: templates, New's menu, custom fields, tags, URLs, one-time codes, attachments, duplicate, undo; Edit, from the header, an empty field's prompt, ⌘E or Return, opening every field of the item with its hidden values shown, Save writing it as one save and Cancel or Escape restoring it, a click on a value selecting it, the hidden values masked when the window loses focus, a menu opens, the window minimizes or hides or Hide a revealed value after passes untouched, a lock dropping the edit and naming the item after the unlock (unreleased); the Delete key on a field, asking first, with Undo (unreleased); New item in place in the item pane (unreleased); an item's rows and Edit follow its kind; database users grouped by server, with a `DATABASE_URL` built from the item's fields | 1.0.1 adds New item's split button, rows and Edit following the kind, and database users grouped by server with a built `DATABASE_URL`. No auto-type editor |
| Find over titles, groups, usernames, URLs and tags | Never reads a password, note or protected field |
| The window in three panes over its backdrop, the sidebar and list narrowing with the window to keep the item's title and actions together, the sidebar folding to a 56 px rail under 1100 and the item taking the list's place with a back arrow under 860; the title bar's New and Lock, at its right on a Mac and its left on Windows and Linux beside the ≡ app menu; the sidebar's heading and its vault menu; the list's All kinds menu; All items and its count without the projects' own variables, which their project, search, Favorites, tags, saved searches and Security list (unreleased); the list grouped by folder or none, items sharing a title told apart by a line under the name, a dot on items needing review, and the item's Details | 1.0.1; three panes, the rail, New and the menus in 1.1.0 |
| Suggestions at the sidebar's foot while something isn't set up: Touch ID or Windows Hello, the browser extension, an AI tool found, an import, keys left in notes; each line's button does it or opens its place, and × hides the line (unreleased) | Touch ID only where the app is signed for it and a fingerprint can be read |
| Folders (unreleased: ⋯ › Move to… opens a popover with No folder first, each folder's count and a search that narrows the folders): a vault's groups one level deep in the sidebar, nested ones flattened to their path, with counts; New folder, rename, delete (unreleased: the folder goes for good and its items to Trash, with Undo; 1.0.1 and 1.0.2 moved the folder itself to Trash); Move to folder and drag onto a folder, several items at once, the moved items leaving a list that no longer holds them, with Undo in the move notice; saved searches of tag, kind, folder, title, username, website, field, one-time code, attachment, change and expiry conditions, with counts, kept in the vault file; the tag box offers every tag in use | 1.0.1. The file is never restructured; a move says when it changes which connected agents see an item, since their globs match group paths; saved searches list their own vault's items |
| The title bar's [centred search field](desktop.md#search), filled at rest with its item count and shortcut, with an accent line in use, ringed only for focus reached by Tab, Escape clearing a search from anywhere in the window; scope (this folder with its subfolders while a folder or saved search is in view, this vault, all vaults while several are unlocked), the whole search as text with `title:`, `user:`, `site:`, `tag:`, `kind:`, `folder:`, `changed:`, `expires:`, `field:` and `has:` terms, read the same by `keypaste ls <text>` and saved searches, a filter form that writes them into the bar and reads them back, a menu of recent searches, the last used items and saved searches with their counts under their headings, up to ten suggestions ranked by fit with what matched in the accent, places and tags before items, each item with its username and its project or folder, a project's variable with its project and stage, each word matched separately with word starts first in one matcher shared with `keypaste ls <text>` and agents' `find_access`, Results under no heading, or Top results (the items titled as the whole search) then All results, matches marked, and Save this search opening the saved search editor with the search filled in | 1.0.1; its look, saved searches in its menu and Escape anywhere in 1.1.0. 1.1.0 also finds an item by its fields' and attachments' names and by values its page shows unmasked, never by one that starts hidden, naming the field it was found by; `keypaste ls` and agents match names only. Recent searches kept in memory per vault, forgotten on any lock; a search of every vault can't be saved, since a saved search belongs to one vault |
| Search from any app: ⌃⌘K or Alt+Shift+K, chosen or turned off in Settings, and Search… in the menu bar, tray and Dock, bringing the window forward on the search, which copies a password, username or one-time code and hands back to the app in use | 1.0.1; 1.0.0 opens quick search instead. None under Wayland; no person has pressed it ([T-7], [T-19]) |
| Copy and reveal, a copy cleared on a timer, a reveal hidden on leaving and, unreleased, on a timer, each timer's time chosen in Settings › Locking and privacy, and both on lock and on quit, with clipboard markers | The CLI's macOS and Linux copies carry no marker ([T-19]) |
| A person's own copy counted as use of the item, in KeePass's last access time and usage count, saved with the next save or once at lock or quit; search ranks by it | 1.0.1. The app's copies only, Copy as .env counting each item; `keypaste get` reads the file itself and counts nothing, as an agent's release or a browser fill doesn't. Used only when copied after the last change ([T-72]) |
| One row and one editor for every field: each value starts at one place after its label, with its eye and copy icons in a slot at the row's end, faint until the row is pointed at or holds the keyboard, so nothing moves on hover, reveal, copy or edit; every mask 12 dots; a shown secret's digits and symbols in their own colours; every copy route checks the copy icon and names the field in a toast; every hidden input with an eye; a reveal kept until Hide, plain values selected as in any text view, an item edited whole in Edit and a project's variables edited in place with changed fields marked | 1.0.1. A value shown stays readable until hidden, the item left, the window left or the idle lock ([T-25]) |
| Hide keypaste from screen capture in Settings › Locking and privacy, on Windows 10 version 2004 and later only, requests exclusion of keypaste windows from supported capture methods and warns on failure (unreleased) | Windows can refuse a request. A Windows-only test reads back the window setting. It does not check a recording or shared screen ([T-25]) |
| An item's kind icon in its list row, header and findings (unreleased) | The item list and the open item show the website's icon instead where the [icon library](https://icons.notinferred.com/) has one, asked for by the website's registered name alone ([What keypaste sends](network.md)) and never in Offline mode. An icon stored in the vault, such as one KeePass or KeePassXC wrote, stays in the file and isn't shown |
| Field types (text, hidden, web address, email, date, multi-line, one-time code, checkbox) and field order, kept as keypaste's data in the item, which KeePassXC keeps; a plain type shows in the clear, a new field named like a secret starts hidden | 1.0.1. A field with no type keeps today's masking; only keypaste reads the types and order. Unreleased: Hidden and Multi-line are Secret and Note, Private key, Certificate, Passkey, File and Reference join them, and a field without a type is given a guessed one, marked until confirmed. Unreleased: each field shown as its type says (a one-time code's current code and time left, a Private key's kind and fingerprint only, a Certificate's subject, issuer, names and expiry, warned within the days Settings › General › Warn before a certificate expires sets, 30 by default, a Passkey's site and account, a Reference's source with Go to field); a type chip opening the grouped type menu, marked guessed until chosen; Type… in a field's menu, in place of Protect field; `@` in a value linking another item's field; a looser type confirmed in a sheet; a row saying when a type changed elsewhere still decides as the earlier one, with Confirm; New item switching kind with filled fields kept, and keeping a pasted connection string whole as a Secret; notes, an item's own and custom ones, readable until hidden with Starts hidden in Type…, which alone hides one, a mark kept in the item that KeePassXC keeps; a field only guessed to be a note hidden until its type is chosen, unless its name is one that holds no secret ([T-25], [T-86]) |
| Generator and rotate | Rotation changes the vault, not the provider ([T-12]) |
| History: list, reveal and restore a revision | History is in the same file, not a backup |
| Trash: delete, restore, erase, empty; unreleased: one line per item with its age, Empty Trash in the list's header, Restore and Delete forever in the item's, its fields to read, and where it was, when it was deleted and when it was created; several chosen items restored or deleted forever together; each erase asked in one confirmation sheet naming up to three items with their age | A deleted item's one-time code shows as dots only and its files are not listed; "by you" beside Deleted lasts until keypaste quits |
| The vault screen, on a computer that has opened no vault: only what keypaste can't work without. KeePass files found, the databases KeePassXC last opened, are listed first, then Create a vault; with none found it opens on Create a vault (name, where it's saved, the master password typed twice, masked, with its strength). Open a file… and the terms of use are links at its foot | Unreleased. No tour, terms step, unlock-method step or terminal step: a new vault starts with its password alone, and Touch ID or Windows Hello, a key file, a YubiKey and the terminal link are in Settings. Nothing is agreed on the way: the terms are asked when an online service is first used |
| Notices in one place, at the window's foot over the content, which ends above them so nothing lies under one or moves down; toasts above them | 1.0.1. Unreleased: an update and an unmerged save by another program show in a strip across the window's foot |
| Settings › General's Accessibility: Text size, the interface's zoom; motion follows the system | Unreleased |
| Every save off the window's thread, in the order made, the title bar saying saving; quitting and the automatic locks wait up to 10 seconds for one under way | 1.0.1. A save takes as long as before |
| Safe saves: backups in `<vault>.backups`, merges with another program's save, refusal of a stale or lossy save | Data KeePassLib doesn't know, such as a newer KDBX version's, is left out of the save and kept only in its backup |
| Restore a backup from the unlock screen; export an encrypted copy | Nothing recovers a forgotten password or lost key file ([T-26], [T-37]) |
| The lock in one column on the window's backdrop: the vault's name, Use Touch ID or Use Windows Hello above the masked master password, Unlock first while requests wait, a wrong password underlined in red with one line; the vaults opened here in Open another vault… beside Restore a backup… | Unreleased. Key file, YubiKey, a vault missing from its place and a locked vault among several unlock as before ([T-7], [T-44]) |
| Lock: manual, idle (30 minutes by default); unreleased: on sleep and when the screen locks, both on by default, in place of 1.0.2's optional lock on minimize; closing the window keeps vaults unlocked | Delivered values stay delivered. Linux needs a login manager for sleep, and a locker that says so for the screen; no person has seen either lock on a real sleep yet ([T-23]) |
| The menu bar and tray icon, with Open, Search…, Lock and Quit; closing the window into it, asked once at the first close (Keep running or Quit when closed), and never asked where Linux shows no tray icon, where closing quits; on Windows and Linux, minimizing into it, off by default and never while a request waits | Closing into it 1.0.0; minimizing into it 1.0.2; the first-close question 1.1.0. 1.0.0 and 1.0.1 never showed the icon, so on Windows closing the window left keypaste running with no way back to it; it shows again 1.0.2. No person has checked it on Windows yet (desktop checklist item 62) |
| Security: Findings, Shared links and the Activity log in its list (unreleased; the log one sentence a line with Everyone, All items and All events), and as findings secrets in notes, dropped project tags, weak, reused or expiring passwords, weak key derivation, sync conflicts; an item left out of the checks, or hidden from browser fill, from its ⋯ menu, as marks in the vault KeePassXC reads | 1.0.1 for the item's two marks. YAML-style or multi-line values in notes are not found; other findings are dismissed on one computer only |
| Projects: one table of keys and environments, changed in place and saved at once with Undo, Discard and a question before unsaved changes are left (unreleased, where a list of stages and its variables were), missing values and secrets that are the same, one environment alone, hidden columns, a new key with a value for each environment, a value from a login's field, earlier values, a `.env` checked before it is saved with names alone for some environments, Copy as .env; rename and delete a project or an environment, asked with what goes; a menu of projects on the open one's name where the window has no sidebar | Copy as .env puts a whole environment on the clipboard ([T-66]); an idle lock clears unsaved values and says so at the next unlock |
| New project › Blank opens the table with `dev` and `prod`; nothing is saved until the first key | Unreleased. [Projects](desktop.md#projects) |
| Agents: Connect an AI tool…, settings, the waiting requests; unreleased: one line per agent with its state (In session, Recently seen, Not loaded yet, or its overrides), connecting a tool in this vault, Today with the Activity log, Repair…, Disconnect… naming the lines or command it removes, whether a moved vault is the same, and why agents get nothing | 1.0.1 moves Settings › Agents to Agents; unreleased moves Activity to Security |
| Prompt window, naming the agent as it names itself and the app keypaste read that in | keypaste can't check an agent's name; 1.0.1 removed the Verified mark ([T-3]) |
| Share links | Links on keypaste.com need a keypaste account, signed in from Share… or Settings › Account |
| Settings in three panes: General, This vault, Locking and privacy, Browser, Account and About in the list, Diagnostics opened from About, the open section as tables in the item pane; the terms of use, the privacy notice and every licence to read under About; the vault's folder opened from This vault | Unreleased |
| The states: an empty list's one line and link, loading rows while Shared links and the Activity log are read, Saving… then Saved in the item's header, a failed save's line and notice, and the reason across the pane while the vault's file can't be written | Unreleased. Read-only is shown for a file marked read-only or locked, and for a folder or disk that can't be written; keypaste does not yet tell when KeePassXC holds the file open |
| Settings › Account: signed in as, sign out, sign out of every computer | The service's account routes are deployed |
| Import from KeePass and other managers, with an editable plan for a KeePass file; unreleased: an export's review by kind; File › Import… and File › Export… open a sheet first | Not observed in an installed app |
| System notifications while in the background | No person has seen one ([T-51]) |
| Drag and drop, and Open With for `.kdbx` | Never run for real |
| The AppImage in the applications menu: opened from the AppImage, keypaste adds its entry, icon and Open With for `.kdbx`, pointed at that AppImage at each start; Help › Uninstall keypaste… and `keypaste uninstall` remove them | 1.0.2; never run on a real Linux desktop |
| Crash reports, on until turned off (unreleased; 1.0.2 and earlier send none until chosen) | The service that receives them is not switched on yet |
| Offline mode in Settings › General: nothing is sent over the internet, by the app or the `keypaste` command, and what needs it says why; other settings keep their values | Unreleased. A tool keypaste starts, such as your browser or an AI tool's own command, keeps its own settings ([T-9]) |
| Use keypaste from the terminal: Settings › General links the command, and on a Mac shows the line to add to one's own shell file for an account without an administrator password, which keypaste copies and never writes; a link Homebrew made to the app's own `keypaste` counts as linked (unreleased; it replaces the offer at the window's foot after each unlock, from 1.0.2). Open at login on macOS as the app's own login item (SMAppService), which follows a moved bundle, Settings saying when System Settings' Login Items waits for the person's yes; an earlier keypaste's LaunchAgent moved over once | 1.0.2; neither has run on a real Mac, and only a signed, notarized build can register ([checklist](desktop-checklist.md)) |
| Help › Uninstall keypaste…, over the window or the unlock screen; the MSI's uninstall removes the same, keypaste in each AI tool included. Unreleased: it then quits and removes the app and its files in `~/.keypaste`, but for the parts you untick, on every install but an archive, a disk image and a Mac folder the account can't change | 1.0.2. Never run on a real computer or from an installed MSI; the app's own removal only with stand-ins for each system's tools |
| Updates: a check at launch and daily, Check for updates, a download and check of what it finds, a notice at the window's foot with Update now, and an install at a quit 48 hours after this computer found the release while Install updates automatically is on, which it is not by default | Installs only after the checksum and, on macOS and Windows, the signer match; unreleased; the first update from a real release is unproven ([T-67]) |
| A copy that can't update itself says why: Move to Applications from the disk image or another disk, Get the installer for an archive's copy, and a package manager's command, its own updater off | 1.0.2; Move to Applications has not run on a real disk image ([T-67]) |
| A `.deb` and an `.rpm` of the app with the `keypaste` command, from keypaste's signed apt and dnf repository at dl.keypaste.com, which your system's updates update | 1.0.2; x64 Ubuntu 24.04+, Debian 13+ and the Fedora releases Fedora still supports; each release installed through its repository, signed with a throwaway key, and removed on clean Ubuntu 24.04, Debian 13 and Fedora 43 containers; 1.0.2's repository signed with keypaste's repository key and installed through on a clean runner (`install.yml` run 48697452883) ([T-67]) |
| Homebrew and Scoop: a cask of the app and a formula of the `keypaste` command for macOS and Linux, and Scoop entries of the app and the command for Windows, written for the version the update feed offers; Scoop's uninstall runs `keypaste uninstall`; Scoop's app opens `keypaste:` links and `.kdbx` from Open with, which its uninstall removes | 1.0.2; each installed through the public tap and bucket on clean runners (`install.yml` run 48697452883). Scoop's copy of the app posts no notifications, since its Start menu shortcut lacks the AppUserModelID Windows posts them under |

## Browser extension

1.0.0, with the desktop app.

| Capability | Note |
|---|---|
| Browser fill: pair keypaste's extension once per browser, then fill a site's logins from every open vault | Tested in Chrome, Edge, Brave, Firefox and LibreWolf under test IDs; extension 1.0.3 listed in the Chrome Web Store and Firefox Add-ons, Edge Add-ons at 1.0.1 (8.1g) ([T-48]) |
| A browser's one-time codes, generated passwords, saves and updates with Undo, draft logins from sign-up pages, and an unlock that finishes its request | 1.0.1, keypaste's side; the extension's bar, code fields and sign-up offers built and tested in its own tests and in CI's real browsers, in extension 1.0.3, listed in the Chrome Web Store and Firefox Add-ons (8.1g, 8.6) ([T-68], [T-69], [T-71]) |
| The list opening at a click in a login field; the popup telling Locked, Not running, Not paired and Unlocking in keypaste… apart, and pairing a locked keypaste in one press | The extension's 1.0.3, listed in the Chrome Web Store and Firefox Add-ons ([T-59], [T-69]) |
| Settings › Browser naming each pairing's extension version, and for one older than the app expects, the extension asking Chrome or Edge to check its store and Update… saying how to update by hand in each browser | Built, unreleased; the version comes with extension 1.0.3 (Chrome and Firefox; Edge has 1.0.1), and the app expects it only once every store lists it (S-0007g) ([T-60]) |
| Browser fill set up by the running app at start and every 30 seconds wherever keypaste's extension is installed, except in a browser you turned off; another program's manifest replaced only when you confirm or pass `--replace`, and the app saying when one takes keypaste's place; `keypaste browser on --found` for the same check once | 1.0.1. The extension is found by folder and file names in the browsers' profiles; one loaded unpacked, or in a profile outside the browser's usual folder, is not. The notice is a notification only on macOS and Linux ([T-49]) |
| Sites that share one sign-in, from Apple's password-manager-resources, bundled and pinned; an item's switch to fill any page of its registrable domain | 1.0.1; the switch has no screen yet ([T-70]) |
| A pick fills only the fields the page shows, and a sign-in split across pages continues with the next click or the fill shortcut, the password and then the one-time code, within two minutes on the same site | 1.0.1, keypaste's side; the extension's 1.0.3, listed in the Chrome Web Store and Firefox Add-ons (8.6) ([T-59]) |
| An `https` sign-in frame of the page's own site fills as the page; one from another site is offered only its own logins once keypaste knows it or you allow it, which Stop allowing in Settings › Browser takes back | 1.0.1, keypaste's side; Apple's frame on iCloud is built in; the extension's 1.0.3, listed in the Chrome Web Store and Firefox Add-ons (8.6) ([T-80]) |

## KeePassXC compatibility

These tests run against source; `v0.3.0` passed its own release's gate. This is a supported subset, not KeePassXC parity. `Keypaste.Core.Tests.KeePassXC.WorkflowsTests` runs the workflows below on vaults KeePassXC made behind a password, a password and key file, and a key file alone, and KeePassXC reads the whole vault back after every write.

| Run | Against |
|---|---|
| Every `ci` run that tests the backend on Linux, every merge's branch or queue run among them | Ubuntu 24.04's packaged KeePassXC 2.7.6 |
| Every run but a branch push, `main`'s merge queue included | Also the pinned Windows KeePassXC |
| Dispatch and release runs | The pinned Windows and macOS KeePassXC 2.8.0 |

| Workflow | CLI | Desktop |
|---|---|---|
| Open | `ls` | Unlock with a password, a key file or both |
| Edit and fields | `project set`, `set --field`, `rm --field` | Change the password, notes and URL; add, replace, type, reorder, protect and remove fields, in place |
| Tags | `project tag`, `project untag` | Add and remove a tag |
| Notes review and dropped tags | | Security |
| History, organize, delete and recover | `rm` | Restore a revision; rename in Edit; Trash |
| Backup, restore, change unlock methods, create | `init`, `unlock-methods` | Restore panel, export, Settings, Create |

**Kept after each write:** custom data, custom fields, tags, auto-type, attachments byte for byte, cipher and key derivation, and KeePassXC-Browser's data. A KDBX 3.1 vault is saved as KDBX 4.0, its original kept as the backup.

**Refused, with the vault left byte-identical:** a wrong password or key file; a key file keyed by its hash; a `Password` or `otp` field written from the CLI; a malformed project tag; removing a key-file-only vault's only factor; `set` on a path two items answer to; a move or restore onto a taken name; restoring a backup with a wrong password; creating over an existing vault.

**Not exercised:** a real YubiKey, ChaCha20, an Argon2 vault made by KeePassXC, custom icons.

[T-2]: ../THREATS.md#t-2--prompt-injection-through-the-agents-stated-reason
[T-3]: ../THREATS.md#t-3--confused-deputy-a-malicious-or-impersonating-client
[T-4]: ../THREATS.md#t-4--over-exposure-of-the-listing-surface
[T-5]: ../THREATS.md#t-5--audit-log-tampering
[T-7]: ../THREATS.md#t-7--where-the-master-password-is-typed
[T-9]: ../THREATS.md#t-9--exfiltration-and-telemetry
[T-11]: ../THREATS.md#t-11--prompt-fatigue-and-clicking-yes-to-make-it-stop
[T-12]: ../THREATS.md#t-12--a-standing-approval-used-under-a-reason-nobody-read
[T-13]: ../THREATS.md#t-13--an-allow-covers-a-kind-of-value-not-the-values-you-pictured
[T-14]: ../THREATS.md#t-14--an-allow-is-a-standing-grant-to-anything-that-can-reach-the-owner
[T-19]: ../THREATS.md#t-19--clipboard-scraping
[T-23]: ../THREATS.md#t-23--what-auto-lock-is-for-and-what-it-is-not
[T-25]: ../THREATS.md#t-25--a-value-on-screen-because-somebody-asked-to-see-it
[T-26]: ../THREATS.md#t-26--restoring-a-backup-while-the-app-is-locked
[T-28]: ../THREATS.md#t-28--a-keyfile-that-is-any-file-at-all-is-one-edit-from-losing-the-vault
[T-29]: ../THREATS.md#t-29--which-app-has-a-vault-open
[T-31]: ../THREATS.md#t-31--a-committed-reference-file-chooses-what-a-run-injects
[T-32]: ../THREATS.md#t-32--a-scoped-token-is-a-bearer-credential
[T-33]: ../THREATS.md#t-33--whoever-holds-a-share-link-can-open-it
[T-62]: ../THREATS.md#t-62--a-share-token-is-a-bearer-for-making-links
[T-64]: ../THREATS.md#t-64--moving-a-folders-env-into-keypaste-could-lose-or-leave-its-values
[T-66]: ../THREATS.md#t-66--copy-as-env-puts-a-whole-stage-on-the-clipboard
[T-35]: ../THREATS.md#t-35--a-run-keeps-values-out-of-the-result-not-out-of-the-agents-reach
[T-36]: ../THREATS.md#t-36--an-agents-settings-bind-only-the-bridge-that-names-them
[T-37]: ../THREATS.md#t-37--a-yubikey-protects-a-copied-vault-not-an-unlocked-one-and-a-lost-key-locks-it
[T-40]: ../THREATS.md#t-40--setup-edits-another-programs-configuration-file-and-starts-its-command
[T-43]: ../THREATS.md#t-43--a-terminal-asks-the-owner-to-change-the-vault
[T-44]: ../THREATS.md#t-44--quick-unlock-stands-in-for-the-master-password-after-a-lock
[T-48]: ../THREATS.md#t-48--the-browser-relay-holds-released-passwords-in-plaintext-and-anything-can-start-it-or-ask-to-pair
[T-49]: ../THREATS.md#t-49--another-program-answers-keypastes-host-name
[T-59]: ../THREATS.md#t-59--keypaste-believes-the-extension-about-which-page-asks-and-whether-the-person-picked
[T-68]: ../THREATS.md#t-68--a-page-or-the-extension-proposes-a-save-or-an-update
[T-69]: ../THREATS.md#t-69--an-unlock-a-browser-asked-for-finishes-its-request
[T-70]: ../THREATS.md#t-70--a-library-update-changes-which-sites-share-a-login
[T-51]: ../THREATS.md#t-51--a-notification-is-read-by-more-than-the-person
[T-54]: ../THREATS.md#t-54--an-agent-asks-the-person-to-save-a-value
[T-63]: ../THREATS.md#t-63--all-vaults-reaches-vaults-added-later
[T-65]: ../THREATS.md#t-65--a-terminal-allowed-to-load-a-stage-keeps-loading-it
[T-67]: ../THREATS.md#t-67--an-update-replaces-the-app
[T-71]: ../THREATS.md#t-71--generated-passwords-and-drafts-kept-in-the-vault
[T-72]: ../THREATS.md#t-72--the-vault-records-when-and-how-often-each-item-was-copied
[T-73]: ../THREATS.md#t-73--another-bridge-under-the-same-label-gets-an-always-allow-within-the-unlock
[T-75]: ../THREATS.md#t-75--a-former-holder-of-the-vault-keeps-the-seal-key
[T-76]: ../THREATS.md#t-76--a-sealed-file-copied-to-another-folder
[T-77]: ../THREATS.md#t-77--an-agent-fishes-for-values-through-missing-value-asks
[T-78]: ../THREATS.md#t-78--a-value-reused-across-stages
[T-79]: ../THREATS.md#t-79--an-agent-plants-a-value-it-supplies
[T-80]: ../THREATS.md#t-80--a-sign-in-frame-of-another-site
[T-81]: ../THREATS.md#t-81--a-same-user-program-brings-keypaste-forward-and-writes-rows-on-its-unlock-screen
[T-8]: ../THREATS.md#t-8--only-the-requested-field-leaves-and-only-on-one-path
[T-86]: ../THREATS.md#t-86--a-fields-type-changed-outside-this-computers-app
[T-87]: ../THREATS.md#t-87--a-file-variable-served-to-a-run
[T-88]: ../THREATS.md#t-88--a-reference-reaches-another-items-value
