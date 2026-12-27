# Create or open a vault

Make a vault for your passwords, or open one you already have.

A vault is an encrypted file on your computer. Its master password is the one password that opens it. KeePassXC and other KeePass apps open the same file, so a KeePass file you already use works as it is.

**Before you start:** [install keypaste](install-keypaste.md).

![keypaste's first screen, Create a vault, asking its name, where it is saved and a master password typed twice](images/first-screen-dark.png)

## Create a vault

1. Open keypaste. On a computer that hasn't opened a vault, it shows **Create a vault**, or lists the KeePass files it found with **Create a vault** under them. Later, click **Create a vault…** at the foot of the unlock screen.
2. Give the vault a name. **Saved in** shows where its file goes; click **Change…** to put it elsewhere.
3. Type a master password in **Master password**, and again in **Type it again**.
4. Click **Create vault**.

Nothing can recover a forgotten master password. Write it down and keep it somewhere safe.

If you want the vault to need a key file or a YubiKey as well, add one in **Settings › This vault** under **Unlock methods**. Keep a copy of a key file somewhere other than beside the vault.

## Open a vault you already have

1. Open keypaste and click **Open a file…** at the foot of the window, or drag the file onto it. Once you've opened a vault on this computer, click **Open another vault…** there, then **Open a vault…**. The first time, a file KeePassXC opened recently is listed under **KeePassXC last opened**: click it.
2. Type its master password and press Enter.

To open another vault beside the first, click the vault's name at the top of the sidebar, then **Open KeePass file…**.

## If it doesn't work

- **"Wrong password or key file."** Check Caps Lock. If the vault also needs a key file, click **Use a key**, then **Key file…**, and choose it.
- **A recent vault says missing.** The file has moved, or the drive holding it isn't connected. Choose it in **Open another vault…**, click **Locate…** and find it.

## Related

- [Unlock your vault](unlock-your-vault.md)
- [Import from another password manager](import-from-another-password-manager.md)
- [Back up and restore your vault](back-up-and-restore-your-vault.md)
