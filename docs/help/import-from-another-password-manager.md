# Import from another password manager

Bring your passwords into keypaste from another password manager or another KeePass file.

**Before you start:**

- Your vault unlocked in keypaste.
- An export from Bitwarden (JSON), 1Password (1PUX or CSV), LastPass (CSV) or KeePassXC (CSV), or a KeePass file. keypaste can't read an encrypted export.

## Import an export

1. Choose **File › Import from another app…**, or drag the file onto keypaste's window.
2. Choose the export file.
3. Check **What comes in**. If your vault already has items with the same titles, choose **Keep both** or **Skip them**. The items go into the folder `imports`.
4. Click **Import**, which shows how many items it brings in.
5. Delete the export file, then empty your computer's trash. It holds your passwords unencrypted, and keypaste doesn't delete it for you.

## Import a KeePass file

1. Choose **File › Import from another app…** and choose the KeePass file.
2. Click **Copy into** your vault. To keep using that file as it is instead, click **Open as its own vault**.
3. Type the file's password under **Password for this file**, choose its key file if it has one, and click **Unlock**.
4. Click **Import**.

![The Import a KeePass database sheet, offering Copy into acme or Open as its own vault](images/import-preview-dark.png)

keypaste only reads the file you import from, and an import adds items without replacing any already in your vault.

## If it doesn't work

- **keypaste says the export is encrypted.** It says how to make an export it can read. Export again that way.
- **Some items or fields weren't copied.** keypaste names each part it couldn't copy, and why, after the import, under **Not imported**.
- **Import isn't available.** Unlock the vault you want the items in.

## Related

- [Create or open a vault](create-or-open-a-vault.md)
- [Back up and restore your vault](back-up-and-restore-your-vault.md)
- [Full details](../import.md)
