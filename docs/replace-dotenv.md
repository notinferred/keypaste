# Replace your `.env` in 5 minutes

Move a project's `.env` into an encrypted vault, then start your app with its variables injected, with no file on disk. Each variable becomes a protected field of a KDBX 4 item, which KeePassXC and other KeePass apps can read and edit.

> This guide describes the source build headed for 1.0.0. The published `v0.3.0` differs ([FEATURES](FEATURES.md)).

## 1. Create a vault

```sh
keypaste init ~/keypaste.kdbx
export KEYPASTE_VAULT=~/keypaste.kdbx
```

Put the `export` in your shell profile, or run `keypaste use ~/keypaste.kdbx` once. Otherwise every command needs `--vault`.

Back up the `.kdbx` off this machine now. The copies keypaste keeps in `<vault>.backups` cover a bad save, not a lost disk. Anyone with a copy can guess passwords offline, so use a strong master password.

<a id="minute-1--import-what-you-already-have"></a>

## 2. Import your `.env`

From the directory holding it:

```sh
keypaste env pull dev --keep
```

`dev` names the project. keypaste reads `./.env` unless you give a path. Before writing, it lists the names, never the values:

```
note: a trailing ' #' comment was removed from: PORT. Quote the value if the '#' was part of it.
dev/dev: 4 new, 0 updated, 0 unchanged
  new       DATABASE_URL, MOTD, PORT, STRIPE_KEY on env/dev/.env
env/dev/.env will be created and tagged into dev/dev.
Import 4 variables into dev/dev? [y/N]
```

If any line is malformed, nothing is written. A value that changed on import is explained [in the FAQ](#why-did-my-value-change-when-i-imported-it).

<a id="minute-2--check-it-then-delete-the-file"></a>

## 3. Check it, then delete the file

```sh
keypaste env ls dev
keypaste get env/dev/.env --field DATABASE_URL --reveal
```

`--keep` left the file in place. Once you are satisfied, run `keypaste env pull dev` again and answer the deletion prompt:

```
Deleting removes the file from the directory. It does not overwrite the blocks it
used: on an SSD, on a copy-on-write filesystem, or on any volume with snapshots or
backups, the old contents can outlive the file. If these values may have leaked, rotate them.
Delete '/repo/app/.env'? [y/N]
```

If the file changes while keypaste asks, it keeps the file; run the pull again. Deleting a file does not remove it from git history:

```sh
git log --oneline -- .env     # if this prints anything, treat those values as leaked
```

<a id="minute-3--run-your-app"></a>
<a id="run-your-app"></a>

## 4. Run your app

```sh
keypaste run dev -- npm start
```

Everything after `--` is the command. While the desktop app or `keypaste approve` holds the vault unlocked, this asks it from a terminal instead of you typing the master password: it shows the project, variable names, command and directory, and logs the run ([approvals](approvals.md#runs-that-ask-for-a-projects-variables)). A refusal starts nothing. With nothing holding the vault, it asks for the master password each time.

- **Only the app.** `--session` asks the app or `keypaste approve` and never opens the vault itself, so with neither it starts nothing.
- **Never the app.** `--no-session` always opens the vault with the master password. With the password piped in, as a script does, it opens the vault itself without the flag too.
- **From the desktop.** Environments takes a pasted `.env` or imports the file into the stage you choose, then Import and keep the file saves its values and leaves it as it is, or Import and convert to references saves them and replaces the file with `.env.keypaste`, removing the old file only if it is unchanged since it was read. Copy ▾ copies the run command ([desktop](desktop.md#environments)).

The child gets the variables in its environment and keypaste's stdin, stdout and stderr. keypaste closes the vault before starting it, passes signals to it, and returns its exit code. The child can still log or forward the values, and locking the vault cannot take them back ([SECURITY](../SECURITY.md)).

<a id="minute-4--the-rest-of-the-repo"></a>

## 5. Update the repository

- Keep `.env` in `.gitignore`.
- Keep `.env.example`, so contributors know which variables to set.
- Document the workflow in your README:

```sh
keypaste env pull dev
keypaste run dev -- npm run dev
```

To commit the variable names without values, use a `.env.keypaste` ([below](#stages-and-references)). Use separate vaults when stages need different access.

<a id="profiles-and-references"></a>

## Stages and references

A project holds one set of variables per stage, such as `dev`, `staging` or `prod`. Everything above used `dev`. Every env verb and `run` take `-p <stage>`:

```sh
keypaste env set acme-api DATABASE_URL -p staging
keypaste env ls acme-api --profiles
keypaste env diff acme-api dev staging
keypaste run -p staging acme-api -- npm start
```

- A stage's variables live on the item `env/<project>/.env` or `.env.<stage>`; `--entry` names another.
- On those items, keypaste's own under `env/<project>`, any name a shell can export is a variable, lower case included, such as `api_url`. On any other item tagged into the stage, such as a login, only fields named in capitals are, so its ordinary fields never join the stage.
- `env diff` names a key one stage lacks or cannot release, and a value two stages share. It never prints a value.
- `prod`, `production` and their `-*` forms are [protected stages](policy.md#protected-stages): every run that asks the app or `keypaste approve` is asked live.

`keypaste env export acme-api -p staging > .env.keypaste` writes a `kp://` reference per variable, such as `DATABASE_URL=kp://acme-api/staging/DATABASE_URL` or `kp://acme-api/staging/api_url`, which can be committed. `keypaste run --env-file .env.keypaste -- npm start` resolves every reference or starts nothing. Once the desktop app has saved a folder for a project, `keypaste run -- npm start` there finds the project itself, in the stage set for that folder (`dev` unless you chose another); `-p` still picks one.

A reference file's literal values are listed before the vault opens, because a cloned repository's file can set values such as `HTTPS_PROXY`.

## CI

Use a dedicated CI vault holding only what the pipeline needs:

```sh
keypaste init ci.kdbx
KEYPASTE_VAULT=ci.kdbx keypaste env set ci DATABASE_URL
```

Keep its master password in the CI's secrets. A vault in a public repository is open to offline guessing forever, so use a long random password or keep it out.

```yaml
env:
  KEYPASTE_VAULT: ci.kdbx
steps:
  - run: printf '%s\n' "$KEYPASTE_MASTER" | keypaste run --no-session ci -- npm test
    env:
      KEYPASTE_MASTER: ${{ secrets.KEYPASTE_MASTER }}
```

keypaste reads one line of stdin for the password. With stdin piped it always opens the vault itself and reads that line, even on a machine where the app holds the vault, so the password is never left on stdin for the command to read; `--no-session` says so explicitly. Without a terminal, `rm`, `env rm`, `env pull` and `env export --dotenv` need `--yes`.

<a id="the-escape-hatch"></a>

## Exporting a `.env` again

```sh
keypaste env export dev --dotenv --stdout
keypaste env export dev .env --dotenv
```

```
! plaintext secrets are about to be written to disk
  /repo/app/.env will hold 4 values from env/dev in the clear. Anything
  that can read the file can read them, including your editor's swap file and
  your backups. `keypaste run` injects these without a file; this is the way out.
Write 4 values to '/repo/app/.env'? [y/N]
```

- Overwriting needs `--force`.
- On Linux and macOS only you can read the file. On Windows it takes its folder's permissions, so export only into a private folder.
- Avoid `docker run --env-file`, which keeps quotes as literal text.

## FAQ

### What if I lose my master password?

The vault cannot be recovered. Keep a written copy somewhere physically secure, and backups of the `.kdbx` and any key file. Otherwise, rotate each credential at its provider.

### How do I sync it between machines?

Sync the `.kdbx` with a file-sync service. The desktop app and `keypaste approve` merge a synced save; the CLI's other commands refuse to overwrite one. Edit in one place at a time.

### Can my teammate use the same vault?

Anyone with the file and master password can read all of it, with no per-person revocation. Use a dedicated work vault.

### Does it work offline?

Yes. Only share links, and the keypaste account that makes them, go online ([SECURITY](../SECURITY.md#plaintext-and-file-limits)).

### What does KeePassXC see?

Ordinary entries: `env/dev/.env`, tagged `env:dev`, with a protected field per variable. You can edit them in KeePassXC without keypaste ([compatibility tests](FEATURES.md#keepassxc-compatibility)).

### Can I keep using `direnv`?

You don't need it. keypaste's [shell hook](cli/hook.md) loads a mapped folder's variables into your terminal when you enter the folder, after you allow that terminal once, and unloads them when you leave or keypaste locks. Like direnv's, the values reach every process the terminal starts; for one command, use `keypaste run`.

### Why did my value change when I imported it?

keypaste parses differently from `motdotla/dotenv` in three ways:

- **Comments.** A `#` starts a comment only after a space, so `PASSWORD=hunter2#42` keeps `#42`.
- **Duplicate keys.** keypaste refuses them until you resolve them.
- **Escapes.** Inside double quotes, `\n`, `\r`, `\t`, `\\` and `\"` expand, as in C or Python. For a literal Windows path, write `'C:\temp'` in single quotes.

## Exit codes

| exit code | meaning |
| --- | --- |
| 0 | success |
| 1 | usage error |
| 2 | internal or environment error (including no usable clipboard, and an item name two items answer to) |
| 3 | vault or item not found |
| 4 | wrong master password |
| 5 | the audit log is not the file keypaste wrote |

`keypaste run` returns the child's exit code: 127 if the command is missing, 126 if it is not executable. Data goes to stdout and diagnostics to stderr.
