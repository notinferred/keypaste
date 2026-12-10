# Install keypaste

Put the keypaste app on your Mac, Windows PC or Linux computer.

**Before you start:** a Mac with Apple silicon, or a 64-bit Windows or Linux PC.

## On a Mac

1. Download keypaste for macOS from [keypaste.com/download](https://keypaste.com/download/).
2. Open the downloaded disk image and drag keypaste into Applications.
3. Open keypaste from Applications. macOS asks whether to open an app downloaded from the internet: click Open.

## On Windows

1. Download the Windows installer from [keypaste.com/download](https://keypaste.com/download/).
2. Open it. If Windows warns that it doesn't recognize the app, [check the installer](#check-the-windows-installer) before you go on.
3. Wait while it installs. It asks nothing, and keypaste opens when it finishes. After that, open keypaste from the Start menu.

## On Linux

1. Download the AppImage from [keypaste.com/download](https://keypaste.com/download/).
2. In your file manager, open the file's properties and allow it to run as a program.
3. Open it. After that, open keypaste from your applications menu.

keypaste opens on its first screen, where you [create or open a vault](create-or-open-a-vault.md).

keypaste offers each new version itself: see [Keep keypaste up to date](keep-keypaste-up-to-date.md). Updating or removing keypaste never touches your vaults.

## Check the Windows installer

The installer is signed by Dan Ochoa Barrios, who publishes keypaste. Windows may still warn that it doesn't recognize the app, and name its publisher, until enough people have installed it. [Microsoft explains why](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

Before you go on, check the signature:

1. Right-click the installer and choose **Properties**.
2. Open **Digital Signatures**. The signer is **Dan Ochoa Barrios**.
3. Select it and click **Details**. Windows says the signature is OK.

Or, in PowerShell, in the folder that holds the installer:

```powershell
$signature = Get-AuthenticodeSignature .\keypaste-app-<version>-win-x64.msi
$signature.Status
$signature.SignerCertificate.Subject
```

The status is `Valid`, and the subject starts with `CN=Dan Ochoa Barrios`. If the signer is anyone else, or the installer isn't signed, don't run it: delete it and download it again from [keypaste.com/download](https://keypaste.com/download/).

If the warning names Dan Ochoa Barrios as the publisher, you can choose to run the installer anyway.

## If it doesn't work

- **On a Mac, Open at login doesn't stay on.** keypaste is running from the disk image, which goes away when you eject it. Quit keypaste, drag it into Applications, eject the disk image and open keypaste from Applications.
- **On Linux, nothing opens.** keypaste needs an X11 or XWayland session, and FUSE 3, which most distributions install as `fuse3`. A Wayland session without XWayland can't start it.

## Related

- [Create or open a vault](create-or-open-a-vault.md)
- [Fill a password in your browser](fill-a-password-in-your-browser.md)
- [Uninstall keypaste](uninstall-keypaste.md)
- [Full details](../desktop.md#install): what each system needs, and removing keypaste
