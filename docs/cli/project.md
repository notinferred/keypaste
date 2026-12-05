# keypaste project

Lists, shows, sets, imports, exports and compares a project's variables, stage by stage.

## Synopsis

```sh
keypaste project ls     [--json]
keypaste project show   [<project>] [--stage <stage>] [--stages] [--json]
keypaste project set    [<project>] <KEY[=value]> [--stage <stage>] [--entry <item>] [--generate …]
keypaste project rm     [<project>] <KEY> [--stage <stage>] [--entry <item>] [--yes]
keypaste project import [<project>] [<file>] [--stage <stage>] [--entry <item>] [--yes] [--keep | --delete-source]
keypaste project export [<project>] [<file>] [--stage <stage>] [--dotenv] [--stdout] [--force] [--yes]
keypaste project diff   [<project>] [<stage>] [<other>]
keypaste project tag    [<project>] <item> [--stage <stage>] [--yes]
keypaste project untag  [<project>] <item> [--stage <stage>] [--yes]
```

Every verb also takes `--vault <path>` and `--keyfile <path>` ([flags every command takes](README.md#flags-every-command-takes)).

`<project>` is the project's name. Left out, it is the project the desktop app saved for this folder, as `run` finds it. With one operand, `import` reads it as the file when it contains `/` or `\` or starts with `.`, such as `./shop.env` or `.env.local`, and otherwise as the project, whatever files the folder holds. A project's variables are the custom fields of the items tagged `env:<project>`, for the `dev` stage, or `env:<project>:<stage>`. `set` and `import` write on the stage's home item, `env/<project>/.env` or `env/<project>/.env.<stage>`, created and tagged when missing, unless `--entry` names another. On those home items any name a shell can export is a variable, lower case included, such as `api_url`; on any other item tagged into the stage, such as a login, only fields named in capitals are, so its ordinary fields never join the stage.

## Options

| Option | Verbs | Effect |
|---|---|---|
| `-s`, `--stage <stage>` | all but `ls` and `diff` | The stage, `dev` by default; in a folder the app saved, that folder's stage. |
| `--stages` | `show` | The project's stages only. |
| `--json` | `ls`, `show` | Machine-readable output. |
| `--entry <item>` | `set`, `rm`, `import` | The item to write on, rather than the stage's home item. |
| `--generate` | `set` | Generate the value. With `--length <N>` (20 by default), or `--words <N>` and `--separator <C>` (`.` by default), `--no-symbols` and `--no-lookalikes`. |
| `--keep` | `import` | Keep the `.env` without asking. |
| `--delete-source` | `import` | Delete the `.env` afterwards without asking. |
| `--dotenv` | `export` | Write the values in plain text as a `.env`, `./.env` by default, instead of `kp://` references. |
| `--stdout` | `export` | Print the values rather than write them. |
| `--force` | `export` | Replace a file that is there. It never overwrites a KeePass vault. |
| `--yes` | `rm`, `import`, `export`, `tag`, `untag` | Go ahead without asking. Needed without a terminal. |

`-p` and `--profile`, the names 1.0.0 gave `--stage`, and `--profiles`, the name it gave `--stages`, still work through 1.x and print a one-line notice. In `--json` output each project keeps `environments` and gains `stages`, holding the same stages, and each row of `show --stages` keeps `profile` and gains `stage`.

### Renamed from `keypaste env`

`keypaste env` was this command's name in 1.0.0. It now runs nothing, exits 1 and names the command to use: `env ls` is `project ls`, or `project show <project>` for one project's variables; `env pull` is `project import`; `env set`, `rm`, `export`, `diff`, `tag` and `untag` keep their verb under `project`.

## Behaviour

- `set` asks for the value unless `KEY=value` gives it, so a value stays out of shell history.
- `import` reads `./.env` unless you name a file, lists names and never values, and writes nothing if any line is malformed. Without `--keep` it then offers to delete the file.
- `export` prints `kp://` references, safe to commit ([kp:// references](../references.md)). With `--dotenv` it writes values in plain text, the one way keypaste puts them on disk unencrypted: on Linux and macOS only you can read the file; on Windows it takes its folder's permissions.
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

Ordinary items: `env/<project>/.env`, tagged `env:<project>`, with a protected field per variable. You can edit them in KeePassXC without keypaste.

## Examples

```sh
keypaste project import shop --keep
keypaste project set shop DATABASE_URL --stage staging
keypaste project set shop SESSION_SECRET --generate --length 40
keypaste project show shop --stages
keypaste project diff shop dev staging
keypaste project export shop --stage staging > .env.keypaste
keypaste project export shop .env --dotenv
```

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | Usage error |
| 2 | Internal or environment error |
| 3 | Vault, project or item not found |
| 4 | Wrong master password |
