# Uninstall keypaste

Take keypaste off your computer, with everything it added, and keep your vaults.

**Before you start:** know how you installed keypaste: from keypaste.com, or with Homebrew, Scoop, apt or dnf.

## What uninstalling keeps

Uninstalling removes what keypaste added to your computer: keypaste in each AI tool, browser fill in each browser, Open at login, the `keypaste` command's link, on Windows keypaste's Windows Hello key, on a Mac the Touch ID keys keypaste left in the keychain if it quit unexpectedly, and on Linux the handler for `keypaste:` links and the AppImage's entry in the applications menu. It keeps your vaults, their backups and the `.keypaste` folder in your home folder, which holds this computer's settings, the agents' rules, the audit log and your keypaste.com sign-in. To delete those too, see [Delete everything](#delete-everything). Until you open keypaste again, an AI tool, a terminal or a browser won't start it.

## On a Mac, from the disk image

1. In keypaste, choose **Help › Uninstall keypaste…**. It lists what keypaste added, removes it once you agree, and quits.
2. Drag keypaste from Applications to the Trash.

## On a Mac, with Homebrew

1. In keypaste, choose **Help › Uninstall keypaste…**.
2. Run `brew uninstall --cask keypaste`.

Homebrew's removal only quits keypaste, so do step 1 first.

## On Windows, from the installer

Open **Settings › Apps**, find keypaste, and choose **Uninstall**. From keypaste 1.0.2 on, this removes everything keypaste added, keypaste in each AI tool included. If keypaste is open, the uninstall first asks it to lock your vaults and quit.

## On Windows, with Scoop

Run `scoop uninstall keypaste-app`, which first asks an open keypaste to lock your vaults and quit, or quit keypaste and run `scoop uninstall keypaste` for the command alone. `keypaste-app` includes the `keypaste` command, so install one or the other, not both. Scoop runs keypaste's own removal first. Removing `keypaste-app` also removes its `keypaste:` links and keypaste from Open with for `.kdbx` files.

## On Ubuntu or Debian

1. Quit keypaste.
2. In a terminal, run `keypaste uninstall` as yourself, without `sudo`. Removing the package runs as an administrator and doesn't touch your home folder, where keypaste's entries are.
3. Remove the package, then the source and key added when you installed it:

   ```sh
   sudo apt purge keypaste
   sudo rm /etc/apt/sources.list.d/keypaste.sources /etc/apt/keyrings/keypaste.gpg
   ```

## On Fedora

1. Quit keypaste.
2. In a terminal, run `keypaste uninstall` as yourself, without `sudo`. Removing the package runs as an administrator and doesn't touch your home folder, where keypaste's entries are.
3. Remove the package, then the repository and key added when you installed it:

   ```sh
   sudo dnf remove keypaste
   sudo rm /etc/yum.repos.d/keypaste.repo
   sudo rpmkeys --delete B7B828BFC6A72D4E39CB8B8672C6AE44B93394E3
   ```

## On Linux, from the AppImage

1. In keypaste, choose **Help › Uninstall keypaste…**, or quit keypaste and run `keypaste uninstall`. Either removes keypaste from your applications menu.
2. Delete the AppImage.

## The command alone

- **With Homebrew:** run `keypaste uninstall`, then `brew uninstall keypaste`.
- **From an archive:** run `keypaste uninstall`, then delete `keypaste`, with `libargon2.1.dylib` beside it on a Mac, or `keypaste.exe` and `argon2.dll` on Windows. For the desktop app's archive on Windows, choose **Help › Uninstall keypaste…** in it instead, then delete its folder.

## Delete everything

Uninstalling leaves these. Delete each one you want gone:

- **Settings, rules, audit log and sign-in:** delete the `.keypaste` folder in your home folder, with `rm -rf ~/.keypaste` on a Mac or Linux, or `Remove-Item -Recurse "$HOME\.keypaste"` on Windows. If you set `KEYPASTE_HOME`, delete that folder instead.
- **Your AI tools' original settings:** each file keypaste edited keeps its original beside it, named `<name>.keypaste-backup`.
- **The browser extension:** remove it from your browser's extensions page.
- **Your vaults and their backups:** they are your files, where you keep them. Delete one only if you no longer need anything in it.

## If it doesn't work

- **`keypaste uninstall` says keypaste is open.** Quit keypaste, then run it again.
- **It says "Not finished".** Remove what it names by hand, as [the full details](../desktop.md#when-the-app-is-already-gone) say.
- **keypaste is already deleted, or is 1.0.1 or earlier,** which has no **Help › Uninstall keypaste…**. Remove its parts [by hand](../desktop.md#when-the-app-is-already-gone).

## Related

- [Install keypaste](install-keypaste.md)
- [Back up and restore your vault](back-up-and-restore-your-vault.md)
- [Full details](../desktop.md#removing-keypaste)
