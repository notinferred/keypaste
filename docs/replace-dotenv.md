# Use your vault's env in a project

Your project's variables move from `.env` into the vault. The repository keeps only references, and `keypaste run` fills them in when your program starts.

## Prerequisites

- The `keypaste` command and a vault chosen with `keypaste use` ([Give an AI agent its first key](start.md) makes one).
- A project with a `.env`.

## 1. Import the `.env`

From the project's folder:

```sh
keypaste project import shop
```

```
› Master password:
shop/dev: 3 new, 0 updated, 0 unchanged
  new       DATABASE_URL on env/shop/DATABASE_URL
  new       PORT on env/shop/PORT
  new       STRIPE_KEY on env/shop/STRIPE_KEY
  typed     DATABASE_URL, PORT, STRIPE_KEY: secret (guessed)
Each new variable gets an item of its own, created and tagged into shop/dev.
Import 3 variables into shop/dev? [y/N] y
Imported 3 variables into shop/dev.
Deleting removes the file from the directory. It does not overwrite the blocks it
used: on an SSD, on a copy-on-write filesystem, or on any volume with snapshots or
backups, the old contents can outlive the file. If these values may have leaked, rotate them.
Delete '/repo/shop/.env'? [y/N] y
```

`shop` names the project, the vault's set of this codebase's variables, and `dev` is its stage. keypaste lists names, never values, and writes nothing if a line is malformed. It keeps `${NAME}` inside a value as written, so your program gets those characters, and names each variable that has one: write the whole value in its place. Each variable becomes an item of its own, titled with its name, with the type keypaste guesses from its name and value; `keypaste project set --type` changes it. Deleting doesn't remove the file from git history either: if `git log -- .env` prints anything, treat those values as leaked.

## 2. Link the folder

```sh
keypaste project use shop
```

```
  ✓ sealed .env.keypaste for shop · this folder allowed on this computer
```

`.env.keypaste` holds two lines and no value: the project, `[shop id=…]`, and a seal keypaste checks before it uses the file. Commit it or leave it ignored, as you like, and keep `.env` in `.gitignore`. A teammate's clone asks once on their computer whether that folder uses `shop` ([kp:// references](references.md#envkeypaste)).

## 3. Run

```sh
keypaste run -- npm start
```

```
keypaste run: resolving .env.keypaste in /repo/shop → project shop stage dev
```

Everything after `--` is your command. It gets the variables in its environment, and no file holds them. While the desktop app has the vault open, it asks there instead of for your master password. Always allow there stops the question for this stage, folder and terminal app until you remove it in Settings.

If the stage lacks a variable the file names, keypaste says which and starts your command without it. If your program still reads other values, something sets them over keypaste's: `launchSettings.json` or `load_dotenv(override=True)` ([keypaste run](cli/run.md#what-the-command-receives)).

## 4. Add a variable

```sh
keypaste project set shop SENTRY_DSN
```

```
Value for SENTRY_DSN:
Set SENTRY_DSN on env/shop/SENTRY_DSN, created and tagged env:shop
```

It asks for the value, so it stays out of your shell history. Export the reference file again to add it there.

In the app, the stage's last row adds one: a Name and a Value. The Name turns into capitals as you type, so `sentry dsn` becomes `SENTRY_DSN`. In the app, a lower-case name such as `api_url` comes in by pasting `NAME=value` lines or importing a `.env`.

## From the desktop app

Projects does steps 1 and 2 in one. New › Project… brings a `.env` from the clipboard or a folder into the project you name, and File › Import .env… into the project you choose, with a Stage menu. Then **Import and keep the file** saves the values and leaves the file as it is, or **Import and convert to references** saves them, writes `.env.keypaste`, adds `.env` to `.gitignore` and removes `.env` if it hasn't changed since keypaste read it. Converting can't be undone ([desktop guide](desktop.md#the-projects-folder)).

## Load them in every terminal

Instead of `keypaste run` for each command, the shell hook loads the stage into your terminal when you `cd` into the folder and unloads it when you leave. In the folder you linked in step 2, add the line `keypaste hook zsh` (or `bash`, `fish`, `pwsh`) prints to your shell's startup file, and allow each terminal once ([keypaste hook](cli/hook.md)).

## Next steps

- [Run in CI](run-in-ci.md)
- [keypaste hook](cli/hook.md): every shell, what it never loads, and switching stages
- [keypaste project](cli/project.md): stages, comparing them, exporting a plain `.env`, and how keypaste reads one
- [keypaste run](cli/run.md) and [kp:// references](references.md)
