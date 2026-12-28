# Uninstall keypaste

Take keypaste off your computer, with everything it added, and keep your vaults.

**Before you start:** know how you installed keypaste: from keypaste.com, or with Homebrew, Scoop, apt or dnf.

If keypaste is offline, uninstalling removes the local sign-in but can leave it active at the service, so [sign out everywhere](../share-links.md#your-keypaste-account) when online if unsure.

## Uninstall from keypaste

1. In keypaste, choose **Help › Uninstall keypaste…**. It shows what happens to each part. To keep your settings and agent rules, or your activity log, untick its row.
2. Choose **Remove and quit**. If you installed keypaste with apt or dnf, your computer then asks for an administrator's password.

keypaste removes everything it added to your computer, then itself. This works for the Mac's disk image, Homebrew, the Windows installer, Scoop, apt, dnf and the AppImage.

For the `keypaste` command alone, or without opening the app, quit keypaste, run `keypaste uninstall` in a terminal as yourself, without `sudo`, and answer `y`. If it says it can't tell whether keypaste is running, give yourself write access to the folder it names and run it again. Add `--keep-settings` or `--keep-log` to keep that part.

If keypaste can't remove itself, it says what is left: see [By hand](#by-hand).

## What goes and what stays

- **Removed:** keypaste in each AI tool, or the tool's settings file named where keypaste can't, browser fill in each browser, Open at login, the `keypaste` command, `keypaste:` links, keypaste's Windows Hello or Touch ID keys, and the app.
- **Moved to the Trash,** or the Recycle Bin on Windows: your settings and the agents' rules, and the activity log, in one folder, unless you untick them. Empty the Trash to delete them for good.
- **Kept if you untick it:** your settings and agent rules, or your activity log, in the `.keypaste` folder. It works again if you install keypaste later. If you keep activity for more than a year, keep both: that choice is one of the settings.
- **Kept:** your vaults and their backups, your key files, your keypaste account, and any file in the `.keypaste` folder that keypaste didn't write. Each AI tool's settings file as it was before keypaste stays beside it, named `<name>.keypaste-backup`.

Uninstalling removes the login item. If you keep your settings, Open at login stays off when you reinstall. Removing the settings in the usual [keypaste folder](../files.md#keypastes-home) clears the record of the [first start](install-keypaste.md#open-at-login). The next install can turn Open at login back on, so keypaste opens locked when you log in.

Until you open keypaste again, an AI tool, a terminal or a browser won't start it. Remove the browser extension from your browser's extensions page.

## By hand

keypaste can't remove itself from an unpacked archive, a disk image or a Mac folder your account can't change. Run **Help › Uninstall keypaste…** or `keypaste uninstall` first, then remove what is left:

- **An archive:** delete `keypaste`, with `libargon2.1.dylib` beside it on a Mac, or `keypaste.exe` and `argon2.dll` on Windows. For the desktop app's archive, delete its folder.
- **A Mac app you can't change:** ask an administrator to drag keypaste from Applications to the Trash.
- **Settings, rules, activity log and sign-in:** delete the `.keypaste` folder in your home folder, with `rm -rf ~/.keypaste` on a Mac or Linux, or `Remove-Item -Recurse "$HOME\.keypaste"` on Windows. If you set `KEYPASTE_HOME`, delete keypaste's files in that folder instead. Move a vault you keep there first.

### With the way you installed it

You can also let the way you installed keypaste remove it. These keep the `.keypaste` folder.

- **Windows, from the installer:** open **Settings › Apps**, find keypaste, and choose **Uninstall**. If keypaste is open, it is first asked to lock your vaults and quit. Windows shows no list of AI tools keypaste could not be taken out of: to see one, use **Help › Uninstall keypaste…** instead.
- **Scoop:** run `scoop uninstall keypaste-app`, or `scoop uninstall keypaste` for the command alone. `keypaste-app` includes the `keypaste` command, so install one or the other, not both.
- **Homebrew:** quit keypaste, run `keypaste uninstall --yes`, then `brew uninstall --cask keypaste`, or `brew uninstall keypaste` for the command alone. Homebrew alone leaves keypaste in your AI tools and browsers.
- **Ubuntu or Debian:** quit keypaste and run `keypaste uninstall --yes`, then remove the package with its source and key:

   ```sh
   sudo apt purge keypaste
   sudo rm /etc/apt/sources.list.d/keypaste.sources /etc/apt/keyrings/keypaste.gpg
   ```

- **Fedora:** quit keypaste and run `keypaste uninstall --yes`, then remove the package with its repository and key:

   ```sh
   sudo dnf remove keypaste
   sudo rm /etc/yum.repos.d/keypaste.repo
   sudo rpmkeys --delete B7B828BFC6A72D4E39CB8B8672C6AE44B93394E3
   ```

## If it doesn't work

- **`keypaste uninstall` says keypaste is open.** Quit keypaste, then run it again.
- **keypaste opens again and says it couldn't remove all of it.** The password was cancelled or a step failed. Uninstall again, or remove what it lists [by hand](#by-hand).
- **keypaste is gone and its settings or activity log are still there.** A file another program holds open can't go, and keypaste is no longer there to say so. Look in the `.keypaste` folder in your home folder: the files, or a folder named "keypaste settings and activity log", may be left. Move anything of yours out, then delete them.
- **keypaste names an AI tool that is "Still connected", or that it couldn't check.** The rest is removed all the same. Open the settings file it names, such as `~/.claude.json`, and delete what it says, such as `"keypaste"` under `"mcpServers"`. In the window, note them before you quit keypaste, since quitting removes it.
- **Claude Code still lists keypaste in one project.** keypaste was added for that project alone, where it doesn't look. Run `claude mcp remove keypaste` in the project's folder.
- **`keypaste uninstall` says "Not finished".** Remove what it names by hand, as [the full details](../desktop.md#when-the-app-is-already-gone) say.
- **keypaste is already deleted, or is 1.0.1 or earlier,** which has no **Help › Uninstall keypaste…**. Remove its parts [by hand](../desktop.md#when-the-app-is-already-gone).

## Related

- [Install keypaste](install-keypaste.md)
- [Back up and restore your vault](back-up-and-restore-your-vault.md)
- [Full details](../desktop.md#removing-keypaste)
