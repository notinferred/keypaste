# keypaste share

Makes an encrypted link to one item's field, or the whole item, that opens a set number of times. Lists, revokes and opens links.

## Synopsis

```sh
keypaste share <item> [--field <name>] [--ttl <5m-7d>] [--views <1-10>] [--passphrase | --no-passphrase] [--to <label>] [--reveal] [--endpoint <url>] [--json]
keypaste share ls [--offline] [--json]
keypaste share revoke [<id>] [--expired] [--json]
keypaste share open <link> [--reveal] [--add] [--title <title>] [--from <host>] [--yes] [--json]
```

Every verb also takes `--vault <path>` and `--keyfile <path>`. `<item>` can be a `kp://` reference, which names its own field. Making a link needs a free keypaste account: `keypaste account login` signs this computer in, and the app and the CLI share one sign-in. Opening one needs none; signed in, it opens as you, so the sender sees who opened it.

## Options

| Option | Verbs | Effect |
|---|---|---|
| `--field <name>` | `share` | Which field: `item` for the whole item, `password`, `username`, `url`, `notes`, `login`, or a custom field named like an environment variable. The password by default. `login` is the username, password and URL. An item that holds a custom field called `item` or `login` is refused under that word: share it from the app. |
| `--ttl <5m-7d>` | `share` | How long the link works, `24h` by default. |
| `--views <1-10>` | `share` | How many times it opens, `1` by default. |
| `--passphrase` | `share` | Asks you for the passphrase, at least 20 Latin letters, digits, spaces and punctuation, instead of generating one. Hidden characters, such as a no-break space, are refused. |
| `--no-passphrase` | `share` | Makes a link that opens without a passphrase, so whoever holds it can open it until its views or time run out. |
| `--to <label>` | `share` | A label for your own list, never sent. |
| `--reveal` | `share` | Prints the link rather than copying it to the clipboard. `--print`, its name before 1.0.1, still works through 1.x with a one-line notice. |
| `--endpoint <url>` | `share` | Another share service. Or `KEYPASTE_SHARE_URL`. |
| `--offline` | `ls` | What this vault recorded, without asking the service. |
| `--json` | all | Machine-readable output. `share` prints the link's id, item, field, views, expiry and whether it was copied, and the link itself only with `--reveal`; `revoke` what it ended; `open` what the link holds, which takes `--reveal`. |
| `<id>` | `revoke` | The link's id from `share ls`, at least its first 6 characters. |
| `--expired` | `revoke` | Every expired link instead. |
| `--reveal` | `open` | Prints what the link holds. |
| `--add` | `open` | Adds it to the vault as a new item. |
| `--title <title>` | `open` | The new item's title under `--add`; the shared title by default. |
| `--from <host>` | `open` | Agrees to fetch a link made on a host other than keypaste.com. |
| `--yes` | `open` | Opens without asking first. Needed without a terminal. |

## Behaviour

- The item is encrypted on this computer and only ciphertext goes to keypaste.com. The key is in the link, so whoever holds the link can open it until its views or time run out.
- A link needs a passphrase of six generated words unless you say otherwise. It is printed once, on standard error, to send another way than the link.
- A link carries the title, username, password, website, notes and custom fields. Its one-time code and attachments stay behind, and a link holds 16 KB at most.
- `share open` spends one view. It first says how many opens are left and asks `Open it? [y/N]`. Signed in to a keypaste account, it opens as you, as the app does, so the sender's list shows who opened it and when, and it says so before the question: `opening tells its sender you received it as you@example.com, and when`. Not signed in, the sender sees "Opened (not signed in)". A sign-in the service no longer takes opens nothing, uses no view and says to sign in again.
- While the desktop app has the vault open, `share`, `share revoke` and `share open --add` send their change to the app, which asks you first and never shows a value: the link it would make, with its item, field, views, expiry and how it is sealed, the link it would end, or the item it would add from a link and who sent it. The app makes the link with your account and hands it back to be copied or printed; `--endpoint` can't be used then, and if copying fails the command ends the link, as when it makes one itself. `share open --add` reaches the app before it opens the link, so an app that doesn't answer, or is older than this version, spends no view. Deny exits 8.
- The first link made on keypaste.com asks you to agree to keypaste's terms of use. `--endpoint` and opening a link ask nothing.

## Examples

```sh
keypaste share github.com
keypaste share github.com --field item --views 2 --ttl 2h --passphrase
keypaste share kp://acme-api/staging/DATABASE_URL --reveal
keypaste share ls
keypaste share revoke 3f9a2c
keypaste share open 'https://share.keypaste.com/#…' --add
```
