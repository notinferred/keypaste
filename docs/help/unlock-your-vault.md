# Unlock your vault

Open your vault with its master password, then, if you turn it on, with Touch ID or Windows Hello each time it locks.

**Before you start:** a vault you have [created or opened](create-or-open-a-vault.md) in keypaste, and its master password.

## Unlock with your master password

1. Open keypaste. It shows your vault's unlock screen.
2. Type your master password and click **Unlock**.
3. If the vault needs a key file or a YubiKey too, click **Unlock with a key file too** or **Unlock with a YubiKey too**, choose it, and touch the YubiKey when asked.

## Unlock with Touch ID or Windows Hello

Touch ID and Windows Hello are off until you turn them on, for each vault on each computer.

1. Unlock with your master password.
2. Open **Settings › This vault** and turn on **Touch ID** or **Windows Hello** under **Unlock methods**. Confirm when it asks. The same choice may be waiting under **Suggestions** in the sidebar.
3. When keypaste has locked, open it again.
4. Click **Unlock with Touch ID** on a Mac, or **Unlock with Windows Hello** on Windows. When your Mac can't read a fingerprint, such as with its lid closed, click **Unlock with your Mac password** and enter the password you log in to your Mac with.

While it is on, keypaste asks for it once each time you unlock with your master password, so that it can reopen the vault next time. If you cancel, the vault still opens.

When you bring keypaste forward yourself, from the Dock, the menu bar or the tray, it asks for Touch ID or Windows Hello straight away.

![The unlock screen offering Unlock with Windows Hello; a Mac offers Touch ID in its place](images/unlock-touch-id.png)

## When keypaste locks

keypaste locks after 30 minutes without keyboard or mouse use. To change that, open **Settings › Locking and privacy** and choose a time under **Lock after**, from one minute to eight hours. To lock now, press Ctrl L, or ⌘L on a Mac.

## If it doesn't work

- **There's no Touch ID or Windows Hello button.** Type your master password, then check that it is on in **Settings › This vault**. While it is on, keypaste still asks for the master password after you quit keypaste, after the master password or key file changes, and on a Mac it may ask after a fingerprint is added or removed. Linux has no quick unlock.
- **"Wrong password or key file."** Check Caps Lock, and whether the vault needs a key file or a YubiKey too.
- **You've forgotten the master password.** Nothing can recover it, and a backup opens only with the password it was made under.

## Related

- [Create or open a vault](create-or-open-a-vault.md)
- [Use your vault on several computers](use-your-vault-on-several-computers.md)
- [Full details](../desktop.md#open-and-unlock-a-vault): unlocking from your browser, and several vaults
