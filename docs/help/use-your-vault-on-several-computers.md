# Use your vault on several computers

Keep one vault in step on each of your computers, through a file-sync service you already use.

**Before you start:**

- keypaste [installed](install-keypaste.md) on each computer.
- A file-sync service, such as Dropbox or Syncthing, keeping a folder in step on each computer.

## Set it up

1. On the computer that has your vault, quit keypaste and move the vault file into your sync folder.
2. Open keypaste, click **Open another vault…** at the foot of the unlock screen and choose your vault, which it lists as missing. Click **Locate…** and choose the file in its new place. Unlock it.
3. On each other computer, wait for the file to arrive, then open keypaste, click **Open a file…** at the foot of the window and choose it. If you've opened a vault on that computer before, click **Open another vault…** there, then **Open a vault…**. Unlock it with the same master password.
4. If the vault needs a key file, copy the key file to each computer yourself, and keep it out of the sync folder.

Changes saved on one computer appear on the others within about a minute of the file syncing. If two computers changed the same field, the newer version of the item wins and the other goes to the item's history. If the times match to the second, keypaste picks the same version on both computers.

Each computer keeps its own Touch ID or Windows Hello unlock, paired browsers, connected AI tools and the settings for each agent. They don't travel with the vault.

## If it doesn't work

- **"Another device's changes weren't merged."** Two computers saved at once, and your sync service kept a second copy of the vault. Click **Security** at the left of keypaste's window, and under **Changes from another device** click **Review and merge**, then **Merge**.
- **keypaste locked on its own and your password doesn't work.** The master password or key file was changed on another computer. Unlock with the new one.
- **Changes keep clashing.** Edit on one computer at a time, and let the file sync before you edit on another.

## Related

- [Back up and restore your vault](back-up-and-restore-your-vault.md)
- [Unlock your vault](unlock-your-vault.md)
- [Full details](../desktop.md#working-beside-the-cli-and-keepassxc)
