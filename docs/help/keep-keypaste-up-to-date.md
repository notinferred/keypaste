# Keep keypaste up to date

Get each new version of keypaste, and choose when it installs.

**Before you start:** keypaste [installed](install-keypaste.md). On a Mac, open it from Applications.

## Let keypaste check for you

keypaste looks for a new version when it opens and once a day, and downloads one it finds. To turn that off, open **Settings › General** and, under **Updates**, turn off **Check for updates automatically**. A check sends only the version you run, and your IP address as any request does ([what we see](https://keypaste.com/privacy/#update-checks)).

## Check now

1. Open **Settings › General**.
2. Under **Updates**, click **Check now**.

keypaste says it's up to date, or which version is available.

## Install an update

1. When a new version is out, keypaste downloads it and checks it is really keypaste's: its checksum everywhere, and on a Mac or Windows its signature too.
2. A notice at the bottom of the window says **keypaste <version> is ready.** **What's new** shows what changed, and **×** hides the notice until keypaste next opens.
3. Click **Update now**. keypaste quits and opens the new version. Unlock your vault again, since quitting always locks it.

If you don't, the update waits for **Update now**. To have it install the next time you quit keypaste yourself, once two days have passed since keypaste found it, turn on **Install updates automatically** in **Settings › General**; keypaste then stays closed until you open it, and **Disable automatic updates** in the notice turns it off again. Your vaults and settings stay as they were.

## If it doesn't work

- **keypaste names a command instead of updating.** Scoop, apt or dnf installed it and updates it: run the command shown in **Settings › General**, or let your system's updates run.
- **"This copy of keypaste can't update itself."** It runs from the disk image, an archive or a source build. On a Mac, drag keypaste into Applications and open it from there. Otherwise, download the new version from [keypaste.com/download](https://keypaste.com/download/) and install it as before.
- **"Couldn't reach dl.keypaste.com."** Check your connection, then click **Check now**.
- **keypaste says nothing changed** because the download didn't match or wasn't signed by keypaste. Your copy is untouched. Download keypaste from [keypaste.com/download](https://keypaste.com/download/) instead.
- **"keypaste can't write to the folder it's installed in."** Move keypaste to a folder you can write to, such as Applications, or download the update from keypaste.com.
- **"Updating needs an administrator."** On a Mac, your account can't change keypaste where it's installed, such as a standard account with keypaste in Applications, and nothing was downloaded. Ask an administrator to update keypaste, or download it from [keypaste.com/download](https://keypaste.com/download/) and drag it to Applications, entering an administrator's name and password when asked.

## Related

- [Install keypaste](install-keypaste.md)
- [Back up and restore your vault](back-up-and-restore-your-vault.md)
- [Full details](../desktop.md#install)
