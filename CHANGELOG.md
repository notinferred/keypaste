# Updating keypaste

## 1.2.0

Released January 2, 2027.

- **Who made an AI tool.** A request, the Agents page and the activity log say who signed Claude Code or Codex on a Mac and Windows, and Cursor's editor on Windows, and warn you about a program that only uses the name. Any other tool, and every tool on Linux, is shown as a name any program can use.
- **What a tool does without asking is for that tool,** not for any program with its name. keypaste asks once about each tool you had connected. Where it can't check who made one, what you allow ends when it quits, unless you let any program use its name. [Which program a setting is for](docs/policy.md#which-program-a-setting-is-for).
- **Scope and Access.** A tool's page now says what it can find, and what happens when it uses something. Outside your projects a tool has to search. Reading values into the conversation is off for every tool until you turn it on. [How they work](docs/policy.md#scope).
- **Never on a field** now also holds where another field includes it, such as a database address with its password.
- **Deny or Allow.** Allow is for this time only. Always allow is gone: what you chose with it works until it ends, and you change it in Agents.
- **Configure access** on a card opens the [setting that decides the request](docs/approvals.md#configure-access), while it waits.
- **Tools keypaste doesn't recognize** see no names and ask for each use, now also to run a command. [Connect or refuse them](docs/policy.md#a-tool-keypaste-doesnt-recognize) from the card.
- **Commands that could reveal a secret** ask with [that part marked](docs/policy.md#running-commands). A command's card also says how long it may run.
- **Something off in Scope** asks once when a connected tool tries it.
- **Fewer interruptions.** A repeated request joins the one waiting, and a second Deny ends its cards. After three cards denied or unanswered in ten minutes, a tool's requests share a line under Agents. A card says when you last allowed or denied it, a notice says what a lock ended, and Settings has the limits.
- **One refusal.** A tool gets the same reply for what you denied or hid as for what you don't have. A wait can show it that a card was up.
- **Less in memory.** When an AI tool asks for a value, keypaste no longer makes readable copies of all your passwords and notes.
- **The password generator** is smaller. A long password or passphrase takes two lines, and the length slider is easier to set. Copy and Apply no longer wait for the vault to save, except for a website or an AI tool's request.
- **The pointer.** It now matches what a click does everywhere in the app: a text beam where you type or select, a hand where something opens, and the arrow on buttons, menus, hidden values and project cells you can't change.
- **Large vaults.** The list after you unlock, opening an item or a project, and saving are faster in a vault with thousands of items. Saving no longer freezes the window for seconds in very large projects.
- **Saving** is faster in a vault with strong key settings, except with a YubiKey.
- What's new closes the “Updated to…” notice.
- Clear history puts the keyboard on Cancel, and Escape cancels only the question.
- Scope and Access show more of a long project or folder name, so you can tell two apart.
- When a vault locks, the search filter drops that vault's folder and field names.
- What you allow a tool until keypaste locks no longer ends when you set a field's type.
- **Never** still holds in a vault you moved after keypaste's agent settings on this computer were damaged, and keypaste says it can't use the rest. If that vault's own settings were damaged too, keypaste says they are missing.
- What you allow all agents no longer reaches a tool that was missing from Agents when you allowed it.
- An item kept in another project's folder is named by its own project, and a tool is never told whose folder it is in.
- The app icon has more room around its symbol again.
- A failed copy no longer counts as a use, or returns you to another app, when a different copy succeeds.
- Two items with the same name in one folder each show their own star, shared mark and project in the list, no longer the other's.
- **A vault that would not open.** Two copies upgraded on different computers and then merged could make keypaste quit each time you unlocked the vault. It opens again, with every value.
- **Opening an older vault.** Its one-time upgrade no longer takes close to a minute when projects hold thousands of variables.
- **Names that look alike.** An item from another app with two fields or attachments whose names differ only by an invisible character, or by how an accent or a Japanese character is written, keeps both. The app used to lose one at its next save. Update every computer that uses the vault, since an older keypaste still loses one. Auto-Type now needs such a name spelled as the field has it.
- **A vault a newer keypaste saved** while it is open here is left as it is, and keypaste says to update.
- **Save what's open here** is offered only for a file that is damaged or is no vault, once it has stopped changing. It replaces only the file it was offered for, and keeps a copy of it. A file keypaste just can't open is left as it is.

Restart your AI tools after updating.

## 1.2.0-rc.1

Test build of 1.2.0, not offered for general use.

## 1.1.2

Released December 31, 2026.

- **Locking while a key is on its way.** Locking now also stops several values at once, a command not yet cleared to start, and a browser's login or code. Restart your AI tools after updating, or they can't read several values at once or run commands.
- **Commands in the activity log.** `get`, `show --reveal` and `project export` now log each value before giving it, and give nothing if they can't.
- **One-time codes in a project.** A project's table now shows and copies the current code, never the setup key. It no longer shows or copies a private key or a passkey.
- **Databases.** Choose the engine, then fill in only what it uses, or press **Paste address**. `DATABASE_URL` now always follows the fields, and a password with `/` or `@`, IPv6 and a secure Redis work in it. An older item whose connections differ asks which is right.
- **Lock.** It no longer waits for a project that is being saved, and no longer closes keypaste when an AI tool's request ends at the same moment.
- **Quit.** It waits up to five seconds for a save, then asks before closing.
- **Undo in a project.** It puts back exactly what that save changed. If any of it was changed since, it changes nothing and says what was.
- **Environments in a project.** A row over the table shows which environment is in view, and creates, renames, copies and deletes them at any window size. **All** shows where each key is missing instead of every value side by side.
- **A folder's `.env` on Windows.** A save your editor makes just as keypaste writes the file is no longer lost.
- **Agent settings.** The app tells you each time a change couldn't be written to the activity log.
- **One password generator.** Every new password now comes from one window. Rotate opens it too, so it no longer replaces a password unseen.
- **New passwords on websites.** The browser extension now opens keypaste's own generator, and the page gets a password only when you press Apply. Needs extension 1.1.2; update both.
- **New's menu.** Login, API key, Database and Note come first, and the other kinds are under More.

## 1.1.2-rc.1

Test build of 1.1.2, not offered for general use.

## 1.1.1

Released December 29, 2026.

- **Commands run by an AI tool.** A command no longer gets a variable keypaste said it left out.
- **Locking while an AI tool reads a value.** Locking now stops a single value until the moment it's handed over. Restart your AI tools after updating, or they can't read values.
- **`keypaste lock`.** It no longer says the app didn't answer when locking takes more than a second.

## 1.1.0

Released December 28, 2026. You can now give an AI tool different access to each project, environment or item. This release also fixes problems with one-time codes, browser logins and sharing a single field.

### Before you open your vault

1. **Pause scheduled jobs and back up your vault.** Even `keypaste get` can upgrade a vault. Without a terminal, the command can upgrade the vault without asking and tell you afterward.
2. **[Update every computer](docs/install.md) that uses the vault.** Update the app, command and AI bridge together, then restart connected AI tools. Older copies don't understand the new protections for private keys, passkeys and one-time codes. Macs need macOS 15 or later. On x64 you need an x86-64-v2 processor.
3. **Choose when to upgrade.** The app asks before upgrading a vault used by an earlier keypaste. **Not now** leaves it locked and unchanged. The upgrade keeps a copy for four weeks. If keypaste detects a read-only mark, it upgrades in memory only. On macOS and Linux, removing write access just for your account may still let keypaste replace the file through its folder. Existing permissions can work again after you unlock a read-only vault.

On Linux, the AppImage is not signed. [Check the download and its signed release record](docs/verify-a-download.md) before running it.

### Check for exposed secrets

- **One-time codes.** In 1.0.1 and 1.0.2, a custom One-time code field with any name except `otp` gives its setup key rather than its current code. If you shared one or a tool could read it, **set the code up again at the site**. The field now gives the current code by default. Updating can't invalidate a copied setup key.
- **Browser logins.** In 1.0.2 a login saved or updated from the browser could later fill text from its notes into a website. Review those notes and replace any secrets that may have reached the site. keypaste now rejects references and placeholders in usernames and passwords sent by the browser.
- **Shared fields.** A link you made for one field in the app could include more. Review those links in **Security → Shared links**. Revoke any you're unsure of and replace exposed secrets. A single-field link now shares the item title and the selected field, which can include other secrets through references or placeholders.
- **Visible notes.** Notes can now show in full and appear in search. Use **Type… → Starts hidden** for sensitive notes. This affects the display only.

### Review your settings

- **[Agents](docs/policy.md).** Earlier blocks carry over as **Never**, sometimes more broadly. Earlier automatic permissions don't carry over. Review each computer. A key marked **not secret** can be read without asking across environments. Named agents can now ask to run commands unless you blocked them.
- **[Sharing](docs/share-links.md).** Anyone with a new link from the app can open it unless you add a passphrase. The command still generates one by default.
- **Locking.** Minimizing or closing to the tray can leave vaults unlocked. Press **Ctrl+L** or **Cmd+L** to lock. Enable Touch ID or Windows Hello again for each vault on each computer.
- **Startup and privacy.** Check **Open at login** in **Settings → General**. It can turn on during the update. Crash reports are on by default unless you turned them off. Change this in **Settings → About → Diagnostics**. Website icons reveal site domains. **General → Offline mode** stops [keypaste's internet requests](docs/network.md).
- **Appearance.** The app now uses a dark theme only. If you used light or high contrast, you can still adjust **Text size** in **Settings → General**.

### If you use scripts or AI tools

- Remove `keypaste hook init` from shell startup. `keypaste run`, `hook`, `stage` and `project use` are gone. Existing `.env.keypaste` files stay on disk and are ignored. Name the project explicitly. [Automatic .env files](docs/env-file.md) are **unencrypted** and can include private keys.
- The [agent tools](docs/mcp.md#the-tools) are `find`, `run`, `ask`, `save` and `change`. The agent's `run` still works. `--allow-run` has no effect. Manage access in the app. `keypaste agents rm` disconnects a tool across vaults on this computer.
- `keypaste unlock-methods` replaces `keypaste access`. The old name still works. For a new `set --field`, use `--type` in place of `--plain`.
- Check items created by scripts for passwords used in the wrong place and replace those passwords. When piping input to create an item with `set` and `--username`, `--url` or `--notes`, add `--password` or `--generate`. Check older multi-line keys for truncation and use `--value-file` for them.
- Check JSON parsers. In `get --json`, `field` is now an object. `show --json` and `share open --reveal --json` use `type` and `release` instead of `protected`.

### If you skipped an update

Read the [steps above](#before-you-open-your-vault) first. The [earlier release notes](docs/changelog-older.md) include every release candidate.

1.1.0 candidates <a name="110-rc3"></a>[rc.3](docs/changelog-older.md#110-rc3) · <a name="110-rc2"></a>[rc.2](docs/changelog-older.md#110-rc2) · <a name="110-rc1"></a>[rc.1](docs/changelog-older.md#110-rc1) · [Full 1.1.0 notes](https://github.com/notinferred/keypaste/blob/7865bc34e7f96919a4fb12fbfa55864f1a02cc91/CHANGELOG.md#110)

## 1.0.2

Check [one-time codes, browser login notes and shared fields](#check-for-exposed-secrets). [1.0.2 notes](docs/changelog-older.md#102) · <a name="102-rc5"></a>[rc.5](docs/changelog-older.md#102-rc5) · <a name="102-rc4"></a>[rc.4](docs/changelog-older.md#102-rc4) · <a name="102-rc3"></a>[rc.3](docs/changelog-older.md#102-rc3) · <a name="102-rc2"></a>[rc.2](docs/changelog-older.md#102-rc2) · <a name="102-rc1"></a>[rc.1](docs/changelog-older.md#102-rc1)

## 1.0.1

Check [one-time codes and shared fields](#check-for-exposed-secrets). [1.0.1 notes](docs/changelog-older.md#101) · <a name="101-rc3"></a>[rc.3](docs/changelog-older.md#101-rc3) · <a name="101-rc2"></a>[rc.2](docs/changelog-older.md#101-rc2) · <a name="101-rc1"></a>[rc.1](docs/changelog-older.md#101-rc1)

## 1.0.0

If an agent might have read a KeePass 2 counter-based code secret (`HmacOtp-*`), reset that token at its issuer. If you used scoped tokens or bundles, [move your jobs](docs/run-in-ci.md) and rotate their keys. [1.0.0 notes](docs/changelog-older.md#100)

0.5.0 candidates <a name="050-rc1"></a>[rc.1](docs/changelog-older.md#050-rc1)

0.3.1 candidates <a name="031-rc2"></a>[rc.2](docs/changelog-older.md#031-rc2) · <a name="031-rc1"></a>[rc.1](docs/changelog-older.md#031-rc1)

## 0.3.0

Use the [desktop app](docs/install.md) to answer agents and [update scripts](#if-you-use-scripts-or-ai-tools) before running them. [0.3.0 notes](docs/changelog-older.md#030)

0.2.1 candidates <a name="021-rc3"></a>[rc.3](docs/changelog-older.md#021-rc3) · <a name="021-rc2"></a>[rc.2](docs/changelog-older.md#021-rc2)

## 0.2.0

In 0.1.0 and 0.2.0, saving while another program saves the same vault can undo its change. Update before saving. [0.2.0 notes](docs/changelog-older.md#020) · <a name="020-rc1"></a>[rc.1](docs/changelog-older.md#020-rc1)

## 0.1.0

In 0.1.0, env export can delete your vault. Update before exporting. Check for edits or passwords taken from the wrong item when names were ambiguous. [0.1.0 notes](docs/changelog-older.md#010) · <a name="010-rc1"></a>[rc.1](docs/changelog-older.md#010-rc1)

[Report a security problem](SECURITY.md#report-a-problem)
