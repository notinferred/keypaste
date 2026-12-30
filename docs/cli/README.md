# CLI commands

`keypaste` is one command with a verb for each task. `keypaste <command> --help` prints every flag of a command, and `keypaste version` prints the version. [Use the command that comes with the app](../desktop.md#use-keypaste-in-a-terminal) or [install it alone](../install.md).

```sh
keypaste <command> [flags]
```

## Items

| Command | Does | More |
|---|---|---|
| `get` | Copies an item's password, or another field, to the clipboard, or prints it with `--reveal`. It waits 15 seconds, or `--timeout <seconds>`, then clears the copy; Ctrl+C clears it at once, and `--timeout 0` leaves it. In 1.1.0 it leaves a later copy alone, even an image. If clearing fails, it says so and exits 2. `--field` reads another field, such as `username`, `url`, `notes` or a custom field, and `--attachment <name> -o <file>` saves an attachment to a new file. | |
| `show` | Shows an item's fields with each one's type, its attachments and tags; values with `--reveal`, a one-time code as its current code. | |
| `set` | Creates an item, or changes its password or any other part. The password is asked for, read as one line from standard input, read from a file with [`--value-file`](#a-value-from-a-file) or generated with `--generate`, and never printed. `--username`, `--url` and `--notes` set those in one change; a new item asks for its password too, and an item already there only with `--password`. With input piped, a new item needs `--password` or `--generate` as well, so a piped master password is never taken for the item's. `--field` sets custom fields: a new one takes the type `--type` names, such as `text`, `secret`, `note`, `date` or `otp`, or the type keypaste guesses from its name and value, marked as a guess you confirm in the app; the type decides whether it is masked and protected, and an existing field keeps its own. `--attach <file>` adds or replaces an attachment, and creates the item holding it when it isn't there yet. `--generate` changes the vault only, so change the password at the site or provider too; it takes `generate`'s flags, which `keypaste generate --help` lists. | |
| `rm` | Moves an item to the Trash, or deletes it when the vault has no Trash. `--field` removes one custom field and `--attachment` one attachment. The item keeps the previous version if it fits the vault's [history limits](../desktop.md#restore-an-earlier-version). | |
| `ls` | Lists groups and items, or finds items holding each word of the text in their title, group, username, website or tags, listed by path: `ls <text>`. Several words, quoted or not, are one text, so `ls git hub` finds what `ls 'git hub'` finds. The text takes the app's search terms, such as `ls 'tag:work folder:"Work / AWS" git'`; see [Search](../desktop.md#search). | |
| `generate` | Prints a password, 20 characters by default as `set --generate` makes one, or a passphrase with `--words N`; it is not stored. `--length`, `--no-upper`, `--no-lower`, `--no-digits`, `--no-symbols`, `--symbols <set>`, `--exclude <chars>`, `--no-lookalikes`, `--min-digits N` and `--min-symbols N` shape the password, and `--separator`, `--capitalize` and `--number` the passphrase, as they do on `set --generate`. `--rules '<rules>'` meets a site's rules written as its `passwordrules` attribute, such as `minlength: 12; required: digit;`, and `--site <domain>` the rules Apple's password-manager-resources lists for the site, bundled with keypaste; with either, only `--length` and `--no-lookalikes` go too. | |
| `share` | Shares an item or one of its fields by an encrypted link that opens a set number of times; `ls`, `revoke` and `open` manage them. | [keypaste share](share.md) |

### A value from a file

`--value-file <file>` on `set` and `project set` saves what the file holds as the value, so a value of several lines, such as a private key, is saved whole:

```sh
keypaste set Work/server --value-file server.pem
keypaste set Work/server --field 'Deploy key' --value-file deploy.pem
keypaste project set shop TLS_CERT --value-file tls.crt
```

A private key gets the type `private-key`, which keypaste never gives to a command: an agent's run of the project goes without it and says so, one that asks for it by name is refused, and `project set` tells you. When the command needs the key, add `--type secret`.

- A file of one line gives that line without the line break it ends with, as a token file does. A file of several lines is kept exactly, `CRLF` and its last line break included, since programs that read a key file need it there. One line followed by blank lines counts as several lines, so its line breaks are kept.
- The file is UTF-8 text of at most 32 KiB. A byte order mark at its start is left out of the value. A file that is empty or blank, holds other control characters than tabs and line breaks, or isn't UTF-8 is refused; `set --attach` takes any file.
- It can be a pipe, such as a shell's `<(command)`, but never standard input, where the master password is read from.
- It gives one value, so it goes with one `--field`, and not with `--generate`, `--password`, `--attach` or `KEY=value`.
- A type shown on one line, such as `text` or `url`, takes no value of several lines. A new field gets a guessed type that keeps them, and a new variable is a `secret`.
- keypaste only reads the file, which still holds the secret afterwards.

Standard input gives one line of UTF-8 for each value, after the master password when the vault isn't open in the app; other bytes are refused, and a byte order mark is left out. When it holds more, `set`, `project set`, `share`, `init` and `unlock-methods` save nothing and exit 1, so a value is never cut to its first line. The same holds for several lines pasted at a prompt, and none of them reaches your shell. A paste that pauses for more than 300 ms after a line, as over a slow connection, can still save that line and leave the rest to your shell. An input left open and silent for two seconds counts as finished.

## Projects

| Command | Does | More |
|---|---|---|
| `project` | Lists, shows, sets, imports, exports and compares a project's variables by stage: `ls`, `show`, `set`, `rm`, `import`, `export`, `diff`, `tag` and `untag`. `env`, its 1.0.0 name, names it and runs nothing. | [keypaste project](project.md) |

## Agents

| Command | Does | More |
|---|---|---|
| `setup` | Connects AI tools by registering the bridge, `keypaste mcp`, for them to start, or takes keypaste out with `--remove`. You never run `keypaste mcp` yourself, so the help leaves it out; `keypaste mcp --help` explains it. | [keypaste setup](setup.md), [The bridge and its tools](../mcp.md) |
| `agents` | Disconnects an agent from every vault on this computer, or starts a vault's agent rules over. | [keypaste agents](agents.md), [Agents' settings](../policy.md) |
| `doctor` | Checks the vault, the AI tools and the app, and says what to fix. | |
| `log` | Shows the audit log; `log verify` checks its hash chain. | [The audit log](../audit-log.md) |

## Vault

| Command | Does | More |
|---|---|---|
| `import` | Copies in another KeePass file or another password manager's export, or keeps a KeePass file where it is. | [Import](../import.md) |
| `account` | Signs in to make share links on keypaste.com. Opening a link needs no account. | [keypaste share](share.md) |
| `browser` | Turns keypaste on or off as each browser's extension host. | [Browser fill](../browser-fill.md) |
| `lock` | Locks the vault now and pauses every agent. | [The bridge and its tools](../mcp.md) |
| `init` | Creates a new vault. | [Give an AI agent its first key](../start.md) |
| `use` | Chooses the vault used when no `--vault` is given, or prints it. | |
| `unlock-methods` | Changes the vault's unlock methods: its master password with `--password`, and a key file with `--new-keyfile <file>` or `--remove-keyfile`. It asks for the current master password first, never creates a key file or leaves a vault without a password, and keeps the vault as it was as a backup. `access`, its name before 1.1.0, works through 1.x and prints a one-line notice naming it. | |

## Version, update and uninstall

Help names these three beneath its flags, since none of them is part of the everyday work.

| Command | Does | More |
|---|---|---|
| `version` | Prints the version. | |
| `update` | Says how to update this copy: the installed and latest versions, how it was installed and the command that updates it. It asks dl.keypaste.com only when you run it, and installs nothing. | [keypaste update](update.md) |
| `uninstall` | Shows what happens to each part, as the app's window does, and once you agree removes what keypaste added to this computer, then keypaste itself and what it wrote in `~/.keypaste`, your settings, agents' rules and activity log to the Trash; `--keep-settings` and `--keep-log` leave that part there. If offline, the local sign-in is removed but can remain active at the service. [Sign out everywhere](../share-links.md#your-keypaste-account) if unsure. Where keypaste can't remove itself, it and `~/.keypaste` stay, without the sign-in once you agree, and the last line says what removes it. With `--yes` it asks nothing, lists each thing and removes only what keypaste added outside its folder. Your vaults, their backups and anything keypaste didn't write stay. Quit the app first. Exits 9 when all that is left is keypaste in AI tools it can't be taken out of, naming each one's settings file and what to delete there, and 2 when anything else is left, naming each file, or couldn't be checked; a Windows Hello or Touch ID key it couldn't check is listed as left, since it opens nothing alone. | [Removing keypaste](../desktop.md#removing-keypaste) |

## Removed commands

A removed command runs nothing. It exits 1 and names the command that replaced it, or says it was removed.

| Removed | Use instead |
|---|---|
| `add` | `set` |
| `search <text>` | `ls <text>` |
| `rotate` | `set --generate` |
| `field ls`, `attachment ls` | `show` |
| `field mv` | Rename the field in the keypaste app |
| `field rm` | `rm <item> --field <name>` |
| `attachment add`, `attachment replace` | `set <item> --attach <file>` |
| `attachment rm` | `rm <item> --attachment <name>` |
| `attachment save` | `get <item> --attachment <name> -o <file>` |
| `approve`, `agent`, `mcp serve` | Removed in 1.0.1: the keypaste app answers agents, so open it and unlock your vault ([How approvals work](../approvals.md)). With the vault open in no app, an agent's request is refused. `keypaste mcp` still accepts the flags 1.0.0's `setup` wrote into AI tools' configurations |
| `env` | `project` ([keypaste project](project.md)) |
| `mcp setup` | `setup` |
| `mcp policy`, `agents ls`, `agents set`, `agents forget` | The app's Agents ([Agents' settings](../policy.md)) |
| `clients` | `agents` |
| `get --show` | `get --reveal` |
| `token` | Removed in 1.0.1, with no replacement yet; in CI, use a vault of its own ([Run in CI](../run-in-ci.md)). Tokens already in a vault stay in its `.keypaste/tokens` group untouched |

While the desktop app has the vault open, commands that edit it send their change to the app, which saves it once you allow it; `set --attach` sends a file of up to 5 MiB, and the app's question names it and its size. Each command asks you once. When what it names isn't there, or nothing would change, the app says so and asks whether to tell the terminal; until you allow that, the terminal gets the same answer either way. So `set` with `--username`, `--url` or `--notes` at a keyboard asks for a password whether or not the item is new; only a new item takes it, and Return leaves it out. In a script, add `--password` or `--generate` for a new item. `share`, `share revoke` and `share open --add` are sent too ([keypaste share](share.md)). `project ls`, `show` and `diff` open the vault themselves and ask for the master password. `unlock-methods` and `import` are refused instead, since they would send a password across to the app: change the master password or key file in the app's Settings › This vault › Unlock methods › Change…, import with File › Import from another app…, or run `keypaste lock` first.

`access`, renamed `unlock-methods` in 1.1.0, still works through 1.x with the same output and `--json`, and prints a one-line notice naming the new one first. A flag renamed in 1.0.1 still works through 1.x and prints a one-line notice naming the new one: `share --print` is `--reveal`, and `project export --dotenv` and `--force` are `--reveal` and `--yes`. `--yes` answers every question a command asks, and `--reveal` is the only flag that lets a value out.

## Flags every command takes

| Flag | Effect |
|---|---|
| `--vault <path>` | Which vault to use. Or set `KEYPASTE_VAULT`; with neither, the vault chosen with `keypaste use` or in the app. |
| `--keyfile <path>` | The key file the vault needs too. Or set `KEYPASTE_KEYFILE`. |
| `--json` | Machine-readable output, on every command a script reads: `get`, `show`, `ls`, `set`, `rm`, each `project` verb, `share`, `share ls`, `share revoke`, `share open`, `log`, `log verify`, `doctor`, `agents`, `browser`, `import` and `unlock-methods`. One thing is an object and a list an array of objects, with snake_case keys. A field is named as `{"name", "type", "release"}`: its type's token, such as `secret` or `otp`, and what it gives, `value`, `current-code`, `use-unseen` or `never`. A write prints what it did, by name; a value appears only with `--reveal`. |
| `-h`, `--help` | Help for any command. |

[Files and environment variables](../files.md) lists every variable keypaste reads.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | Usage error |
| 2 | Internal or environment error |
| 3 | Vault or item not found |
| 4 | Wrong master password |
| 5 | The audit log is not the file keypaste wrote |
| 6 | `setup` found AI tools and every one refused, or could not be started or reached |
| 7 | `doctor` found something that needs fixing |
| 8 | Refused: you said no, in the keypaste app's prompt or to a terminal's `[y/N]`, or a rule you set refused it, so nothing was done. A prompt nobody answered, or a busy one, exits 2 |
| 9 | `uninstall` removed everything but keypaste in the AI tools it names, which you take out by hand |
| 130 | Ctrl+C stopped the command |

Data goes to standard output and diagnostics to standard error. Passwords are never echoed, and Escape at a prompt cancels. On a terminal, an error or refusal shows what is wrong in red and what to do in grey, a warning in amber and what is done in green; output that is piped or redirected, or run with `NO_COLOR` set or `TERM=dumb`, has no colour.
