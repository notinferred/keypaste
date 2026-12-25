# Run in CI

Your CI job will get a project's variables from a vault that holds only what the pipeline needs.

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

## 3. Write the values for the job

In GitHub Actions:

```yaml
env:
  KEYPASTE_VAULT: ci.kdbx
steps:
  - run: printf '%s\n' "$KEYPASTE_MASTER" | keypaste project export ci --reveal
    env:
      KEYPASTE_MASTER: ${{ secrets.KEYPASTE_MASTER }}
  - run: npm test
  - run: rm -f .env
    if: always()
```

`keypaste project export` reads one line of standard input as the master password and writes the `dev` stage's values to `./.env`, which your command or its framework loads. `--stage` names another stage. The last step deletes the file, whatever the tests did.

`.env` holds the values in plain text until that step runs, so anything in the job can read them. Keep it out of artifacts, caches and images, and on a runner you host yourself never leave it behind. Rotate a value that reached a log.

Without a terminal, commands that ask before acting, such as `project import` and `project rm`, need `--yes`, and so does `project export` when the file is already there.

## Scoped tokens were removed

keypaste 1.0.1 removed scoped tokens and bundles, and `keypaste token` says so. Nothing replaces them yet; a pipeline vault and its master password, as above, give a job only what that vault holds. A token or bundle made with 1.0.0 still works wherever 1.0.0 runs until it expires, so rotate the values it covered once your job has moved.

## Next steps

- [keypaste project](cli/project.md): every option, and stages
- [Use your vault's env in a project](replace-dotenv.md)
