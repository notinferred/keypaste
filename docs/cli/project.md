# keypaste project

Lists, shows, sets, imports, exports and compares a project's variables, stage by stage, and links a folder to a project.

## Synopsis

```sh
keypaste project ls     [--json]
keypaste project show   [<project>] [--stage <stage>] [--stages] [--json]
keypaste project set    [<project>] <KEY[=value]> [--stage <stage>] [--entry <item>] [--generate …] [--json]
keypaste project rm     [<project>] <KEY> [--stage <stage>] [--entry <item>] [--yes] [--json]
keypaste project import [<project>] [<file>] [--stage <stage>] [--entry <item>] [--yes] [--keep | --delete-source] [--json]
keypaste project export [<project>] [<file>] [--stage <stage>] [--reveal] [--stdout] [--yes] [--json]
keypaste project diff   [<project>] [<stage>] [<other>] [--json]
keypaste project tag    [<project>] <item> [--stage <stage>] [--yes] [--json]
keypaste project untag  [<project>] <item> [--stage <stage>] [--yes] [--json]
keypaste project use    [<project>] [--yes] [--json]
```

Every verb also takes `--vault <path>` and `--keyfile <path>` ([flags every command takes](README.md#flags-every-command-takes)).

`<project>` is the project's name. Left out, it is the project the nearest `.env.keypaste` at or above this folder names, up to the repository's root or your home folder, once its seal verifies against the vault in use and this computer allowed that folder ([Allow this folder](../references.md#allow-this-folder)); otherwise name one. While the keypaste app has the vault unlocked, `set`, `rm`, `import`, `tag` and `untag` send the app the file itself, never the project its first line spells: the app checks its seal and asks Allow this folder the first time, as for a run, then asks about the change naming the project the file's seal vouches for. A file the app can't verify, a folder you don't allow, or a project in another vault the app has unlocked writes nothing. With one operand, `import` reads it as the file when it contains `/` or `\` or starts with `.`, such as `./shop.env` or `.env.local`, and otherwise as the project, whatever files the folder holds. A project's variables are the custom fields of the items tagged `env:<project>`, for the `dev` stage, or `env:<project>:<stage>`. `set` and `import` write on the stage's home item, `env/<project>/.env` or `env/<project>/.env.<stage>`, created and tagged when missing, unless `--entry` names another. On those home items any name a shell can export is a variable, lower case included, such as `api_url`; on any other item tagged into the stage, such as a login, only fields named in capitals are, so its ordinary fields never join the stage.

## Options

| Option | Verbs | Effect |
|---|---|---|
| `-s`, `--stage <stage>` | all but `ls` and `diff` | The stage, `dev` by default. |
| `--stages` | `show` | The project's stages only. |
| `--json` | all | Machine-readable output: `ls` and `show` list, `diff` prints an array of differences by name, and the others print one object of what they did, naming variables and never a value, except `export --reveal --stdout`, whose object holds the text. |
| `--entry <item>` | `set`, `rm`, `import` | The item to write on, rather than the stage's home item. |
| `--generate` | `set` | Generate the value. With `--length <N>` (20 by default), or `--words <N>` and `--separator <C>` (`.` by default), `--no-symbols` and `--no-lookalikes`. |
| `--keep` | `import` | Keep the `.env` without asking. |
| `--delete-source` | `import` | Delete the `.env` afterwards without asking. |
| `--reveal` | `export` | Write the values in plain text as a `.env`, `./.env` by default, instead of the sealed `.env.keypaste`. |
| `--stdout` | `export` | Print the values rather than write them. |
| `--yes` | `rm`, `import`, `export`, `tag`, `untag`, `use` | Answer every question with yes; for `export`, that includes replacing a file that is there, which is otherwise asked. Needed without a terminal. `export` never overwrites a KeePass vault. |

`-p` and `--profile`, the names 1.0.0 gave `--stage`, `--profiles`, the name it gave `--stages`, and `export`'s `--dotenv` and `--force`, now `--reveal` and `--yes`, still work through 1.x and print a one-line notice. In `--json` output each project keeps `environments` and gains `stages`, holding the same stages, and each row of `show --stages` keeps `profile` and gains `stage`.

### Renamed from `keypaste env`

`keypaste env` was this command's name in 1.0.0. It now runs nothing, exits 1 and names the command to use: `env ls` is `project ls`, or `project show <project>` for one project's variables; `env pull` is `project import`; `env set`, `rm`, `export`, `diff`, `tag` and `untag` keep their verb under `project`.

## Behaviour

- `set` asks for the value unless `KEY=value` gives it, so a value stays out of shell history.
- `import` reads `./.env` unless you name a file, lists names and never values, and writes nothing if any line is malformed. Without `--keep` it then offers to delete the file.
- `export` writes the project's sealed `.env.keypaste`: its project line and seal, which load the whole stage a run chooses, and no value or stage ([kp:// references](../references.md#envkeypaste)). `--stage` names the stage it checks as a run would use it. The first seal makes the project's seal key, so while another keypaste holds the vault and the project has none, it is refused; export from the app then. With `--reveal` it writes values in plain text, the one way keypaste puts them on disk unencrypted: on Linux and macOS only you can read the file; on Windows it takes its folder's permissions.
- `diff` names a key one stage lacks or cannot release, and a value two stages share. It never prints a value.
- `prod`, `production` and their `-…` forms are [protected stages](../policy.md#protected-stages).

<a id="use"></a>

## Link a folder: `use`

```sh
keypaste project use acme-api
```

Writes a sealed `.env.keypaste` in this folder naming the project, or, with one already here, seals it as it is, and allows this folder on this computer, so `keypaste run` and the shell hook here use the project without asking whether the folder may ([Allow this folder](../references.md#allow-this-folder)). Without a project it seals the file here for the project it names. A file written before 1.0.1, without a project line, gets one only when it names nothing but that project; its stage-named references become stage-free.

Sealing a file that is here is your word that it is right, as Seal again in the app is. So when its seal does not hold, `use` first prints the whole file against the copy last verified on this computer, `+` for a new line and `-` for one gone, or every line as new when there is none, then each literal with its value, and asks `Seal .env.keypaste as shown? [y/N]`. Without a terminal it needs `--yes`, which answers for you and still prints all of it. A file whose seal already holds is sealed again without asking. The done line counts the literals it sealed:

```
  ✓ sealed .env.keypaste for acme-api · this folder allowed on this computer · 1 literal in the clear
```

It opens the vault itself, so while the app has the vault unlocked it is refused; seal the folder in the app instead.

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
keypaste project use shop
keypaste project export shop > .env.keypaste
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
