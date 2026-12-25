# Use your vault's env in a project

Your project's variables live in the vault, and `keypaste project export` writes them to the `.env` your program loads.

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
Delete '/repo/shop/.env'? [y/N] n
```

`shop` names the project, the vault's set of this codebase's variables, and `dev` is its stage. keypaste lists names, never values, and writes nothing if a line is malformed. Each variable becomes an item of its own, titled with its name, with the type keypaste guesses from its name and value; `keypaste project set --type` changes it. Keep the file, since your program loads it, and keep `.env` in `.gitignore`: if `git log -- .env` prints anything, treat those values as leaked.

## 2. Add a variable

```sh
keypaste project set shop SENTRY_DSN
```

```
Value for SENTRY_DSN:
Set SENTRY_DSN on env/shop/SENTRY_DSN, created and tagged env:shop
```

It asks for the value, so it stays out of your shell history.

In the app, the stage's last row adds one: a Name and a Value. The Name turns into capitals as you type, so `sentry dsn` becomes `SENTRY_DSN`. In the app, a lower-case name such as `api_url` comes in by pasting `NAME=value` lines or importing a `.env`.

## 3. Write the `.env`

```sh
keypaste project export shop --reveal
```

It writes the `dev` stage to `./.env`, asking first when the file is there; `--stage` names another stage. The file holds the values in plain text, readable only by you on Linux and macOS, so never commit it.

## From the desktop app

New › Project… brings a `.env` from the clipboard or a folder into the project you name, and File › Import .env… into the project you choose, with a Stage menu. Import saves the values and leaves the file as it is ([desktop guide](desktop.md#projects)). Copy as .env puts a stage's values on the clipboard.

## Next steps

- [Run in CI](run-in-ci.md)
- [keypaste project](cli/project.md): stages, comparing them, exporting a plain `.env`, and how keypaste reads one
