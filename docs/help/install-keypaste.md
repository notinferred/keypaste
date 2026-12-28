# Install keypaste

Put the keypaste app on your Mac, Windows PC or Linux computer.

**Before you start**, check the [system requirements](../install.md). The app runs on Apple silicon and Intel Macs, and on Windows and Linux computers with x64 or Arm64 processors. On x64 the processor must support x86-64-v2.

## On a Mac

If you use [Homebrew](https://brew.sh), run this in Terminal, then open keypaste from Applications:

```sh
brew install --cask notinferred/keypaste/keypaste
```

Or download it:

1. Download keypaste for macOS from [keypaste.com/download](https://keypaste.com/download/).
2. Open the downloaded disk image and drag keypaste into Applications.
3. Open keypaste from Applications. macOS asks whether to open an app downloaded from the internet: click Open.

## On Windows

1. Download the Windows installer from [keypaste.com/download](https://keypaste.com/download/). Choose `win-x64` for an Intel or AMD processor or `win-arm64` for an Arm processor. The Arm installer requires Windows 11 or later.
2. Open it. If Windows warns that it doesn't recognize the app, [check the installer](#check-the-windows-installer) before you go on.
3. Wait while it installs. It asks nothing, and keypaste opens when it finishes. After that, open keypaste from the Start menu.

If you use [Scoop](https://scoop.sh), you can run this in PowerShell instead:

```powershell
scoop bucket add keypaste https://github.com/notinferred/scoop-keypaste
scoop install keypaste/keypaste-app
```

Scoop's copy shows no notifications from keypaste, which the installer's copy does.

## On Linux

On Ubuntu 24.04 or later, Debian 13 or later or a Fedora release Fedora still supports, add keypaste's repository once with the commands for [Ubuntu and Debian](../install.md#ubuntu-and-debian) or [Fedora](../install.md#fedora). Your system's updates then keep keypaste up to date.

On another distribution:

1. Download the AppImage from [keypaste.com/download](https://keypaste.com/download/).
2. In your file manager, open the file's properties and allow it to run as a program.
3. Open it. After that, open keypaste from your applications menu.

keypaste opens on its first screen, where you [create or open a vault](create-or-open-a-vault.md).

keypaste offers each new version itself, unless Scoop or your system's updates installed it, which update it instead: see [Keep keypaste up to date](keep-keypaste-up-to-date.md). Updating or removing keypaste never touches your vaults.

## Open at login

From 1.1.0, the installed app turns on **Open at login** the first time you open it on each computer. This happens once per user, including after an update. If you turned it off in keypaste 1.0.2, you may need to do so once more. That version kept no record of your choice.

When you log in, the usual window opens locked. Typing stays in the app you're using. Turn off **Settings › General › Open at login** or remove keypaste from your system's startup apps and it stays off through updates.

- On a Mac, macOS shows a login item notice. If keypaste needs your approval, Settings tells you where to allow it in **System Settings › General › Login Items**.
- On Windows, look in **Settings › Apps › Startup**. Windows 11 can show a notice if Startup App Notification is on.
- On Linux, look in your desktop's startup applications. Whether you see a notice depends on the desktop.

## Check the Windows installer

The installer is signed by Dan Ochoa Barrios, who publishes keypaste. Windows may still warn that it doesn't recognize the app, and name its publisher, until enough people have installed it. [Microsoft explains why](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

Before you go on, check the signature:

1. Right-click the installer and choose **Properties**.
2. Open **Digital Signatures**. The signer is **Dan Ochoa Barrios**.
3. Select it and click **Details**. Windows says the signature is OK.

You can also check the signature in PowerShell. Open PowerShell in the folder that holds the installer. Replace `<version>` with the version in the filename. For the Arm installer, replace `win-x64` with `win-arm64`.

```powershell
$signature = Get-AuthenticodeSignature .\keypaste-app-<version>-win-x64.msi
$signature.Status
$signature.SignerCertificate.Subject
```

The status is `Valid`, and the subject starts with `CN=Dan Ochoa Barrios`. If the signer is anyone else, or the installer isn't signed, don't run it: delete it and download it again from [keypaste.com/download](https://keypaste.com/download/).

If the warning names Dan Ochoa Barrios as the publisher, you can choose to run the installer anyway.

## If it doesn't work

- **On a Mac, keypaste is still on the disk image.** Open at login can't start an app from a disk image you've ejected. Quit keypaste, drag it into Applications, eject the disk image and open keypaste from Applications.
- **On Linux, nothing opens.** keypaste needs an X11 or XWayland session, and the AppImage needs FUSE 3, which most distributions install as `fuse3`. A Wayland session without XWayland can't start it.

## Related

- [Create or open a vault](create-or-open-a-vault.md)
- [Fill a password in your browser](fill-a-password-in-your-browser.md)
- [Uninstall keypaste](uninstall-keypaste.md)
- [Full details](../desktop.md#install): what each system needs, and removing keypaste
