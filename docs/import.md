# Import

Bring in another KeePass file, or another password manager's export. An import copies everything or nothing, and replaces nothing already in your vault. To bring in a project's `.env`, see [Use your vault's env in a project](replace-dotenv.md).

## What it reads

- A KeePass file (`.kdbx`), copied with its fields, attachments, tags, icons, times and history. Its Trash is left behind, and the file itself is only read, never written.
- Bitwarden JSON, 1Password 1PUX, LastPass CSV, 1Password CSV and KeePassXC CSV exports. An encrypted export is refused with how to make one keypaste reads.
- A Bitwarden or 1Password item, or a LastPass typed note, lands as the kind its category names, such as Card, Identity, Database, Server, Wi-Fi, API key or SSH key, so the app shows it with that kind's icon and rows. A category keypaste has no kind for lands as a plain item.
- Its fields take that kind's names, the ones New item's templates write, whichever manager it came from: a card's expiry is one Expiration date as `MM/YY`, and an identity's street lines are one Address beside City, State, Postal code and Country. A field the kind has no name for keeps the export's name, and an expiry keypaste cannot read as a month and year keeps the export's fields as they were. A KeePass file's fields keep their names.
- Each field gets a type: the one a KeePass file keeps for it, or keypaste's guess from its name and value, safe-first. A KeePass file an earlier keypaste wrote is converted as the [vault upgrade](desktop.md#a-vault-an-earlier-keypaste-used) converts one, and one a newer keypaste wrote is refused.

Every part of an export that cannot be copied is named, with why.

## In the desktop app

File › Import from another app… opens a sheet that asks whether the file is a KeePass file or another app's export, and which file, warning that an export holds every secret in plain text; Continue counts what comes in by kind and names the folder it goes into, `imports`, before anything is written.

## In a terminal

Preview first, then copy:

```sh
keypaste import old.kdbx --vault mine.kdbx --dry-run
keypaste import old.kdbx --vault mine.kdbx --into old
```

Items land under a group named after the file, or the one `--into` names. `--skip-existing` skips an exported item whose title your vault already has, rather than keeping both. A KeePass file's key file is found beside it as `<name>.keyx` or `<name>.key`, or named with `--source-keyfile`.

While the app holds the vault, `keypaste import` is refused, and says to import with the app's File › Import from another app…, or run `keypaste lock` first.

## Keep a KeePass file where it is

To keep editing an existing KeePass file in place instead of copying it:

```sh
keypaste import old.kdbx --in-place
```

From then on `--vault old.kdbx`, `KEYPASTE_VAULT` or `keypaste use old.kdbx` opens it. With no vault configured yet, `keypaste import` does this by itself. KeePassXC keeps opening the same file ([KeePass and AI agents](keepass-and-agents.md)).

## After importing an export

Delete the export: it holds your passwords unencrypted. Deleting a file does not overwrite the disk blocks it used, so on an SSD or a disk with snapshots or backups the old contents can outlive it.
