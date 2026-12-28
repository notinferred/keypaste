# keypaste project

Lists, shows, sets, imports, exports and compares a project's variables, stage by stage.

## Synopsis

```sh
keypaste project ls     [--json]
keypaste project show   <project> [--stage <stage>] [--stages] [--json]
keypaste project set    <project> <KEY[=value]> [--stage <stage>] [--entry <item>] [--type <type>] [--value-file <file> | --generate …] [--json]
keypaste project rm     <project> <KEY> [--stage <stage>] [--entry <item>] [--yes] [--json]
keypaste project import <project> [<file> | --from-item <item>] [--stage <stage>] [--entry <item>] [--link] [--yes] [--keep | --delete-source] [--json]
keypaste project export <project> [<file>] --reveal [--stage <stage>] [--stdout] [--yes] [--json]
keypaste project diff   <project> [<stage>] [<other>] [--json]
keypaste project tag    <project> <item> [--stage <stage>] [--yes] [--json]
keypaste project untag  <project> <item> [--stage <stage>] [--yes] [--json]
```

Every verb also takes `--vault <path>` and `--keyfile <path>` ([flags every command takes](README.md#flags-every-command-takes)).

`<project>` is the project's name. A project's variables are the custom fields of the items tagged `env:<project>`, for the `dev` stage, or `env:<project>:<stage>`. `set` and `import` write a variable the stage has where it lives; a new one becomes its own item, `env/<project>/<KEY>`, titled with its name, its value in a field of the same name and tagged into the stage, unless `--entry` names an item to write on. When another item already has that title, such as the same variable's item for another stage, it takes the first free one, `<KEY> (2)` and so on. A field named in capitals is a variable on any item tagged into the stage; a lower-case one, such as `api_url`, is one only on the item titled with its name, wherever that item sits, so a login's ordinary fields never join the stage. `rm` moves the item to Trash with its value if Trash is on, the item holds nothing else and every stage it belongs to has another live item. Otherwise `rm` removes the field. The previous version stays in the item's history if it fits the vault's [history limits](../desktop.md#restore-an-earlier-version).

## Options

| Option | Verbs | Effect |
|---|---|---|
| `-s`, `--stage <stage>` | all but `ls` and `diff` | The stage, `dev` by default. |
| `--stages` | `show` | The project's stages only. |
| `--json` | all | Machine-readable output: `ls` and `show` list, `diff` prints an array of differences by name, and the others print one object of what they did, naming variables and never a value, except `export --reveal --stdout`, whose object holds the text. |
| `--entry <item>` | `set`, `rm`, `import` | The item to write a new variable on, rather than its own item. |
| `--type <type>` | `set` | The variable's type: `text`, `secret`, `url`, `email`, `date`, `checkbox`, `note`, `certificate`, `otp` or `private-key`. Without it a new variable is a `secret`, or the private key, one-time code or reference its value is, and an existing one keeps its type. A type that would show the value, `text`, `url`, `email`, `date`, `checkbox` or `note`, is stored as `secret` until you mark the key "not secret" in the app; no command can. A date is written `yyyy-MM-dd` and a checkbox `true` or `false`. |
| `--value-file <file>` | `set` | Read the value from this file, whole, such as a key of several lines ([a value from a file](README.md#a-value-from-a-file)). |
| `--link` | `import` | Store a variable whose value one other item's field holds as a reference to that field rather than a copy, so the value lives once. Without it the import names each such variable and the field it could link to. |
| `--from-item <item>` | `import` | Import the `.env` text the item holds in its notes, or in its one attachment named `.env`, `*.env` or `.env.*`, in place of a file. |
| `--generate` | `set` | Generate the value. With `--length <N>` (20 by default), or `--words <N>` and `--separator <C>` (`.` by default), `--no-symbols` and `--no-lookalikes`. |
| `--keep` | `import` | Keep the `.env` without asking. |
| `--delete-source` | `import` | Delete the `.env` afterwards without asking. |
| `--reveal` | `export` | Required, since the file holds the values in plain text. |
| `--stdout` | `export` | Print the values rather than write them to `./.env` or the file you name. |
| `--yes` | `rm`, `import`, `export`, `tag`, `untag` | Answer every question with yes; for `export`, that includes replacing a file that is there, which is otherwise asked. Needed without a terminal. `export` never overwrites a KeePass vault. |

`-p` and `--profile`, the names 1.0.0 gave `--stage`, `--profiles`, the name it gave `--stages`, and `export`'s `--dotenv` and `--force`, now `--reveal` and `--yes`, still work through 1.x and print a one-line notice. In `--json` output each project keeps `environments` and gains `stages`, holding the same stages, and each row of `show --stages` keeps `profile` and gains `stage`.

### Renamed from `keypaste env`

`keypaste env` was this command's name in 1.0.0. It now runs nothing, exits 1 and names the command to use: `env ls` is `project ls`, or `project show <project>` for one project's variables; `env pull` is `project import`; `env set`, `rm`, `export`, `diff`, `tag` and `untag` keep their verb under `project`.

## Behaviour

- `set` asks for the value, or reads it as one line from standard input, unless `--value-file`, `--generate` or `KEY=value` gives it. `KEY=value` leaves the value in shell history. More lines than it reads save nothing.
- `import` reads `./.env` unless you name a file, lists names and never values, and writes nothing if any line is malformed. It names the type each new variable is given. Without `--keep` it then offers to delete the file.
- `export` writes each variable, and an agent's run receives it, in its type's form: a checkbox as `true` or `false`, a date as `yyyy-MM-dd` and a one-time code as its current code, never its setup key. A reference, such as one `--link` made, gives its source's value in its source's form. A private key or passkey is refused, or left out of an agent's run of the whole stage.
- `export` writes the values in plain text, as a `.env`, the one way keypaste puts them on disk unencrypted: on Linux and macOS only you can read the file; on Windows it takes its folder's permissions.
- `ls`, `show` and `diff` ask for the master password even while the app has the vault unlocked, so an agent typing in your terminal learns no name it isn't allowed to see.
- `diff` names a key one stage lacks or cannot release, and a value two stages share. It never prints a value.
- `prod`, `production` and their `-…` forms are [protected stages](../policy.md#protected-stages).

<a id="how-keypaste-reads-a-env"></a>

## How keypaste reads a `.env`

It differs from `motdotla/dotenv` in three ways:

- **Comments.** A `#` starts a comment only after a space, so `PASSWORD=hunter2#42` keeps `#42`.
- **Duplicate keys.** keypaste refuses them until you resolve them.
- **Escapes.** Inside double quotes, `\n`, `\r`, `\t`, `\\` and `\"` expand. For a literal Windows path, write `'C:\temp'` in single quotes.

Avoid `docker run --env-file` with an exported `.env`: it keeps quotes as literal text.

<a id="what-keepassxc-sees"></a>

## What KeePassXC sees

Ordinary items: `env/<project>/<KEY>`, tagged `env:<project>` or `env:<project>:<stage>`, each with one field holding the variable, protected unless its type can be shown, and its type in keypaste's field layout. You can edit them in KeePassXC without keypaste.

## Examples

```sh
keypaste project import shop --keep
keypaste project set shop DATABASE_URL --stage staging
keypaste project set shop SESSION_SECRET --generate --length 40
keypaste project show shop --stages
keypaste project diff shop dev staging
keypaste project export shop .env --reveal
```

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | Usage error |
| 2 | Internal or environment error |
| 3 | Vault, project or item not found |
| 4 | Wrong master password |
| 8 | Refused: you answered no, at the terminal or in the app's prompt, and nothing was written |
