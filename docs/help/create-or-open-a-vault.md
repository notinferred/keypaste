# Create or open a vault

Make a vault for your passwords, or open one you already have.

A vault is an encrypted file on your computer. Its master password is the one password that opens it. KeePassXC and other KeePass apps open the same file, so a KeePass file you already use works as it is.

**Before you start:** [install keypaste](install-keypaste.md).

![keypaste's first screen, with Create a vault… and Open a vault… and the list of recent vaults](images/first-screen.png)

## Create a vault

1. Open keypaste and click **Create a vault…**.
2. Choose where to save the file and give it a name.
3. Type a master password in **New master password**, and again in **Confirm master password**.
4. If you want the vault to need a key file or a YubiKey as well, choose one under **Key file** or click **YubiKey…**. Otherwise, skip this step.
5. Click **Create vault**.

Nothing can recover a forgotten master password. Write it down and keep it somewhere safe. If you chose a key file, keep a copy of it somewhere other than beside the vault.

## Open a vault you already have

1. Open keypaste and click **Open a vault…**, or drag the file onto the window. A file KeePassXC opened recently is listed under **KeePassXC last opened**: click it.
2. Type its master password and click **Unlock**.

To open another vault beside the first, click **Add vault…** at the foot of the sidebar.

## If it doesn't work

- **"Wrong password or key file."** Check Caps Lock. If the vault also needs a key file, click **Unlock with a key file too** and choose it.
- **A recent vault says missing.** The file has moved, or the drive holding it isn't connected. Click **Open a vault…** and find it.

## Related

- [Unlock your vault](unlock-your-vault.md)
- [Import from another password manager](import-from-another-password-manager.md)
- [Back up and restore your vault](back-up-and-restore-your-vault.md)
