# Run in CI

Your CI job will start its command with a project's variables from a vault that holds only what the pipeline needs.

## Prerequisites

- The `keypaste` command on your computer and in the CI image ([install the CLI](install.md)).
- Your CI's secret store, such as GitHub Actions secrets.

## 1. Make a vault for the pipeline

On your own computer:

```sh
keypaste init ci.kdbx
KEYPASTE_VAULT=ci.kdbx keypaste project set ci DATABASE_URL
```

```
New master password:
Confirm master password:
Created /home/you/ci.kdbx
› Master password:
Value for DATABASE_URL:
Set DATABASE_URL on env/ci/DATABASE_URL, created and tagged env:ci
```

Give it a long random master password. A vault committed to a public repository can be guessed offline for as long as it exists, so keep it out of the repository if you can.

## 2. Store the master password

Add the master password to your CI's secret store, for example as `KEYPASTE_MASTER`.

## 3. Pipe it to `keypaste run`

In GitHub Actions:

```yaml
env:
  KEYPASTE_VAULT: ci.kdbx
steps:
  - run: printf '%s\n' "$KEYPASTE_MASTER" | keypaste run --no-session ci -- npm test
    env:
      KEYPASTE_MASTER: ${{ secrets.KEYPASTE_MASTER }}
```

`keypaste run` reads one line of standard input as the master password and leaves the rest to your command. The job's log shows only your command's output, and its exit code is the step's.

Without a terminal, commands that ask before acting, such as `project import` and `project rm`, need `--yes`.

## Scoped tokens were removed

keypaste 1.0.1 removed scoped tokens and bundles: `keypaste token`, `run --token` and `run --bundle` now say they were removed and run nothing. Nothing replaces them yet; a pipeline vault and its master password, as above, give a job only what that vault holds. A token or bundle made with 1.0.0 still works wherever 1.0.0 runs until it expires, so rotate the values it covered once your job has moved.

The values are in your command's environment, so it, its child processes and its logs can read them. Rotate a value that reached a log.

## Next steps

- [keypaste run](cli/run.md): every option
- [kp:// references](references.md)
- [Use your vault's env in a project](replace-dotenv.md)
