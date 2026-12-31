# How keypaste protects you

Your vault is an encrypted file on your computer. Here's what can leave it.

- **An AI agent** can find names. If you or your rules allow **Read**, it gets the value in the conversation, where it can reach the AI provider.
- **A paired browser** can list matching titles and usernames together. A fill gives it at most one password. The page can read what gets filled.
- **A command** can use a whole environment of keys. **Use** gives them to the command, which can copy or send them anywhere, even if keypaste filters its output.

**Locking stops new reads.** It can't stop a running command, erase a copy or cancel a key. Replace an exposed key at the service that issued it.

## What agents may do

By default, agents can find items in your projects. A search can reveal titles, groups, field names, project and environment tags, site origins (such as `https://example.com`) and usernames the agent may read without asking. It leaves out ordinary tags and URL paths.

Connect a named tool in each vault it needs. An unnamed tool needs no connection, can't run commands and is told no names. It can ask for an item it names itself, at most what **All agents** can see. Its setup can narrow that further. Where keypaste can check a tool's maker, a program under that tool's name gets no names either unless its signature is that maker's, and asks each time. For Cursor on Windows, whose command line runs on Node.js, you can let any program use the name. Until you allow what a program without names asks for, its reply is the same whether the item exists, is hidden, is set to **Never** or was denied. How long it waits can still show that the item exists, since a card is up. The activity log says which.

- **Read** and **Use** normally ask. A project key marked **not secret** can be read without asking unless a stricter rule applies. A reference must pass checks at both ends.
- A request for a one-time code normally returns the current code. Reading its setup key, a private key or a passkey starts at **Never**. Only a rule covering that kind of value can allow it.
- A linked set needs approval of the whole list. The default limit is four values, also the maximum for unnamed tools. Named tools can request up to six if you raise the limit.
- A timeout releases nothing on that call. A question can stay in **Waiting for you** for up to an hour from the first request. A late yes can answer the next identical request or complete a save.
- If you type a missing key, the save reply leaves it out. Your rules may allow a later read. **Always allow** normally ends at lock. Check its scope and end time because another program can claim the same tool name.

[Review permissions](policy.md) when you add items or change keys. Hiding a value on screen doesn't restrict access. An unknown field type counts as **Secret**.

## Browser fill

Pair only when you started the connection and both codes match. One pairing can reach several unlocked vaults. With extension 1.1.0, choose a login or use the icon, shortcut or menu to fill a sole match directly. A later click can continue that sign-in for two minutes.

Check the address, including subdomains and [related sites](browser-fill.md). keypaste trusts the extension to identify the page and report your choice. New logins can save automatically. Updating a password asks first.

## Plaintext and file limits

An agent's command gets environment variables and paths to files served from memory. It can't take a private key as a project variable. keypaste can't wipe every copy from memory.

A key file, saved attachment or `project export --reveal` can leave unencrypted data on disk. On Windows, exports and settings inherit folder permissions. An [automatic .env file](env-file.md) can include **private keys**. Any program running as you can read it without asking.

## Locking and backups

Press **Ctrl+L** or **Cmd+L**. Minimizing or closing to the tray leaves vaults unlocked. By default the app locks after 30 minutes of inactivity and when the system reports sleep or screen lock. It normally hides revealed secrets after a minute and tries to clear copies after 15 seconds. Clipboard history can keep them.

Quick unlock can keep parts of your key in memory across locks with no time limit while the app runs, protected by Windows Hello or Touch ID, and still requires any hardware key you set up.

Keep your [unlock methods](help/unlock-your-vault.md) safe. Backups need the factors in use when made. Several edits can share one [backup](help/back-up-and-restore-your-vault.md) beside the vault. Keep another copy off the drive. History and backups may contain old passwords. Deletion doesn't securely erase them.

## The activity log

[Activity](audit-log.md) records who asked, what they asked for and the decision locally. It omits released values, but an agent's reason or command can contain secrets. A command opening the vault itself logs each value before giving it, or the item once when it shares it, but can list names without a record. Some browser checks, such as whether a site has a code, leave no line.

You choose how long to keep activity, a year by default. After 30 days, lookups become daily summaries. The vault keeps a checkpoint for the log. If verification fails, a save can leave that checkpoint unchanged. Anyone who can write the log can cut off later entries undetected by that checkpoint.

## What goes online

The app requests icons by site domain and can send crash reports by default. Crash reports omit exception messages, vault names and paths. **Settings → General → Offline mode** stops [keypaste's internet requests](network.md), including ones you initiate. Pending reports can go out when you turn it off.

Where the app manages updates, it checks for and downloads them. Choose **Update now** or enable installation at quit after a 48-hour wait. The app checks the checksum and, on Windows and macOS, the signer. [Check a download yourself](verify-a-download.md).

## Sharing

keypaste encrypts the item locally. [The link](share-links.md) carries the key. Anyone with it can open it while valid unless you add a passphrase. The command generates one by default. Send it separately. Opening can spend a view before you enter the passphrase.

You rely on the service to enforce view limits and report openings. Recipients see your email. You see opening times and who opened the link if signed in.

Our [privacy policy](../PRIVACY.md) explains what we collect and why. We keep information as long as needed for those purposes and may share it with authorities when required by law and with whoever takes over keypaste. To request deletion, email <contact@keypaste.com>.

## Security laws

These are our commitments.

1. **Unlock locally.** The master key stays in the process that opens the vault. We never receive your vault, master password or key file and can't unlock it for you.
2. **Limit access.** Agents get only what your answers and rules allow, never the vault. A linked set requires approval of the full list. Save replies omit values you type. A browser fill releases credentials for one matching login.
3. **Record every agent request and every refusal.** We log decisions locally before releasing names or credentials to agents or browsers. If logging fails, we deny release. [Failed writes or interrupted waits](audit-log.md#limits-of-the-log) can leave a refusal missing or duplicated. [Direct reads, browser checks and retention](#the-activity-log) limit what the log shows.
4. **Keep secrets off disk in plaintext.** Pass them to commands in memory. The only file exceptions are key files, attachments and exports you request and automatic `.env` files you enable.
5. **Keep secrets and item names out of analytics and diagnostics.** This applies to the app, command, bridge and browser extension, without exception.
6. **Use established cryptography.** We never write our own cryptography or change the vault format. KeePassLib writes KDBX 4. New vaults use Argon2d. Existing ones may retain weaker settings.
7. **Deny access on every error path.** A failed check never gives anyone permission.
8. **Keep the code open.** All keypaste code that handles your vault is open source and stays open: the [app, command and bridges](../src) and the [extension](https://github.com/notinferred/keypaste-extension). Anything we ever make closed runs apart from them and never gets your vault or master key. For each service we run on our servers, we publish [what it can and cannot see](network.md).
9. **Limit dependencies.** [Pin packages](../Directory.Packages.props) and explain why each new one needs access to secrets.
10. **Disclose security fixes.** Take [private reports](../SECURITY.md#report-a-problem) and announce [breaches and serious bugs](../SECURITY.md#what-happens-next).
11. **Separate processes.** The AI bridge and browser relay forward requests to the app. Neither opens a vault.
12. **Check saves.** Before replacement, reopen and check the encrypted bytes in memory. Keep backups, which can cover several edits.
13. **Leave you in control.** keypaste never starts agents or projects on its own. Other programs running as you can read files, memory or the clipboard. The tool or operating system enforces its [sandbox](developers/sandbox-your-ai-tool.md).
14. **Test compatibility.** We test opening vaults made since keypaste 0.5.0 and check what keypaste writes with real KeePassXC 2.7 or later. Other apps may interpret [field types and rules](kdbx.md) differently.

[What can go wrong](../THREATS.md) · [Report a problem](../SECURITY.md#report-a-problem)
