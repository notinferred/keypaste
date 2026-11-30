# Changelog

Published versions are available at `https://dl.keypaste.com/v<version>/` with checksums and corresponding source. From 1.0.0, Windows programs and the installer are signed with keypaste's Authenticode identity, and macOS code is signed with its Developer ID and notarized; Linux binaries and the AppImage are unsigned and attested, and earlier CLI/MCP binaries are unsigned and un-notarized. [RELEASE.md](docs/RELEASE.md) records platform support and verification requirements. The release workflow requires a section matching each tag.

## 1.0.0

keypaste updates itself. The desktop app checks dl.keypaste.com for a new version when it opens and once a day, which Settings › General's Check for updates automatically turns off, and Check now asks at once. A new version shows as Update to <version> in the app menu and in Settings, with a line on what changed; nothing installs until you choose it. Update downloads the package, refuses it unless its SHA-256 matches the release's published checksum and, on macOS, it is notarized and signed by the same Developer ID team as the running app, or on Windows signed by the same publisher, and then quits and opens the new version, keeping your vaults and settings. It works with every vault locked. On Linux the AppImage's checksum is its only check. The check sends only keypaste's version ([PRIVACY](PRIVACY.md#update-checks)).

You can choose which vaults an AI tool reaches. Connecting a tool now gives it All vaults by default: every vault in the app's sidebar under On this Mac or On this PC, including vaults you add later, read each time the tool starts keypaste, so adding a vault no longer means connecting the tool again. With more than one vault, Connect asks All vaults or Only these, with the vaults to tick. A connected tool's Rules show Vaults, All vaults or the vaults' names, and Change… opens Vaults <tool> can reach, whose Save rewrites the tool's configuration as Connect does, keeping its backup, without connecting it again. Tools connected before keep exactly the vaults they had, shown as Only these, until you save. Every request is still asked about or settled by the agent's settings, and logged, whichever vault it is for. By hand, `keypaste mcp --all-vaults` does the same in place of `--vault`; it reaches nothing outside the vaults the app lists, and a vault you close in the app is no longer reached once the tool restarts keypaste. With `KEYPASTE_HOME` or `KEYPASTE_APPROVER` set, All vaults can't be chosen, and Connect says why.

The dot that ends keypaste's "k." icon and "keypaste." wordmark is now system blue instead of amber, in the app icon, the welcome screen, the prompts and the browser extension's icon. The terminal still shows what needs you in amber. The icon's "k." is also a quarter larger on its tile, and the icon sits on each system's own grid: on a Mac at the size of other apps in the Dock, with Apple's corner and soft shadow; on Windows and Linux with the small margin their icons keep; and in the Chrome Web Store with the store's padding.

Share links open in keypaste, never in a browser. share.keypaste.com's page no longer decrypts or shows a value: it says how many times the link opens, "This opens once. After you open it, the link stops working.", and when it expires, and offers Open in keypaste and Get keypaste; loading it spends nothing. The app says the same before anything is spent, then Open opens the link in a sheet, with its passphrase if it has one, and shows its fields to copy, then Add to vault as a new item or Add to an item's field, each with Undo; File › Open share link… takes a pasted link, and a link opened while keypaste is locked waits for the unlock. What the sheet shows stays until you add it or close it, and while the link won't open again, closing, Lock and Quit ask first; a lock keypaste must make says the share is gone, and a link that doesn't open says why and whether a view was used. After Create, the link stays in the Share sheet with Copy, Done and Revoke link, under its terms, such as "Opens once. Expires in 24 hours."; keypaste doesn't keep its key, so Settings › Share links can't show it again. `keypaste share open <link>` does the same in a terminal, `--reveal` printing it and `--add` adding it to your vault. Making a link is one step: the share button beside an item's star, or Share…, shares the whole item, its title, username, password, website, notes and custom fields, or the fields you pick, and `keypaste share <item> --field item` shares the whole item. A link holds up to 16 KB. A link made on a host other than keypaste.com is fetched from only once you agree to that host.

A share link now says who sent it and tells its sender who opened it, as keypaste.com records it. Every link carries the item's title. Before Open, the receive sheet names the sender, "From alice@example.com", and says what opening tells them: "Opening tells them you received it as bob@example.com." while you're signed in to a keypaste account, whose sign-in the open then sends, or "Opening tells them it was opened." If keypaste.com no longer takes your sign-in, the link doesn't open and no view is used, and the sheet asks you to sign in again instead of opening it without your account. Add to vault keeps the sender's title, tags the item `shared` and ends its notes with "Shared by alice@example.com on 29 Nov 2026", or "Shared on 29 Nov 2026" when the sender isn't known, and a new sidebar place, Shared with me, lists those items once there is one. Settings › Share links' Check status says who opened each link: "Opened by bob@example.com · 29 Nov", "Opened (not signed in) · 29 Nov" or "Not opened yet". `keypaste share open` prints the sender under what it opened, opens without your sign-in, and `--add` marks the item the same way. Who sent and who opened a link is keypaste.com's word, not signed by the apps; signed shares come with keypaste Cloud.

Edit in the app now edits a whole item in one sheet: its title, username, password, website and notes, each custom field's name, value and protection, adding and removing fields, and its tags, behind one Save that writes one revision in the item's history. Rename…, Replace value… and Rename field… are gone from the menus, since Edit does each, and Add field… in an item's ⋯ menu opens Edit with a new field ready to name, in place of its own small form. A protected value's box starts empty and keeps the value until you type or generate a new one. Renaming a field a project reads as a variable, or changing a project tag, says what it changes before Save writes it. Cancel and Escape ask before dropping changes, and Return in the notes starts a new line. Restoring the revision before an edit puts back everything but the title, which Edit changes back; Edit › Undo no longer reverses a rename.

An item reads as Passwords on a Mac does. Its tile and title are centred, and its fields are a card of rows, each a label at the left and a grey value at the row's end, with no button or icon in a row: Username, Password, One-time code, Website, Notes and Modified. Security's verdict on the password, weak, reused, expired or strong, is a card under it with Change password…, custom fields have a card of their own, and attachments, tags, agent access, environments, where browsers fill it and History share a last card, each with at most one quiet action. The star, Share, Edit and ⋯ sit at the pane's top right as quiet buttons, and the pane has no Copy password button or other filled button. A click on a value copies it, and on the username or website also selects it, so Copy copies the same again; a drag selects part. A password, one-time code or custom field shows while the pointer rests on it in a window in front, and Space shows or hides the focused one, in place of the Reveal button; it is still never selectable text. Ctrl-click, or ⌘-click on a Mac, opens the website, as Open website in the item's new context menu does. A custom field's Generate, protection and Remove are in its context menu and the Item menu, and an attachment's Replace and Remove too. Edit opens a sheet over the window: the tile, the title large and centred, each field's label at the left and its value at the row's end, typed in place with no box and the row lit while you type in it, a username's matches listed under it, a custom field's Generate, shield and bin as small quiet buttons, Add field as a row, the tags, then Cancel and Save, and a save that can't be written says why above Save. A shared link's fields, once opened, read the same way. New item is the same sheet, with the template's tile and an empty title, Title in grey, its rows showing grey examples such as `user` and `https://example.com`, Generate at the password's end, a database's connection string still filling the fields it holds, Add field, the tags, and Cancel and Save at the bottom right; More templates… shows its calmer tiles in that sheet, and Save waits for a title instead of naming the item "New login". History lists each earlier revision by when it was saved and what changed, and the chosen one is a card of rows, the label at the left and the old value at the row's end: an old password shows while the pointer rests on it or by Space, a click or Copy copies it with the clipboard's countdown, and there is no Reveal or Copy button; Restore this revision is the card's one quiet button.

Share links on keypaste.com now need a free keypaste account, which you sign in to with your email. Links are still encrypted on your computer and the account only lets you make them: it reads no vault and holds no key, and opening a link needs no account. Share… shows the sign-in when you're signed out, and Return in its email field sends the link. Open the email on the computer you asked from: its page hands the link to keypaste, which signs in only if that computer asked for that sign-in, so a link somebody else asked to be mailed to you signs nobody in. Opened on a computer without keypaste, the page shows a code to type into keypaste's waiting sheet, or into `keypaste account login` while it waits. In a terminal, `keypaste account login` does the same, `keypaste account status` says which account you're signed in to, `keypaste account logout` signs this computer out, `--everywhere` every computer, and `keypaste account delete` deletes the account and stops its links opening. Settings › Account in the app shows the account and does the same, and `keypaste doctor` says whether you're signed in. `keypaste share` says to run `keypaste account login` before it asks for your master password, and a share to your own service with `--endpoint` needs no account. The app and the command line share the sign-in, kept in `account.json` in keypaste's folder, readable only by you.

keypaste asks for its terms of use only when you first use one of its online services: sending a sign-in link for a keypaste account, making a share link on keypaste.com, or turning crash reports on in Settings. The app's first start opens straight on the unlock screen. The terms and their date are unchanged, and agreeing once covers every service until the terms change: the app and the command line keep the one agreement in `app.toml`, so agreeing in one is agreeing in the other. `keypaste account login` and `keypaste share` show where the terms are and ask once in a terminal; a piped run, as a script or an agent makes, is refused until you have agreed, and `keypaste share` no longer prints a line linking the terms. A share to your own service with `--endpoint` asks nothing, and crash reports stay off until you turn them on and agree.

The lock screen names the vault as its heading, over a wider password field and Unlock button, and Unlock waits for a password as an outlined button instead of a grey bar. Security lists weak, reused and expired passwords and items about to expire as Items lists items, each with its icon, its title and why it is flagged, opens the item when you press its row, and offers Change password… on a weak one, which opens the item to edit with the password generator open; a line under Security's heading says the checks run on this computer, with Learn more after it. The password generator's length and word count show every number whole at any zoom, where 20 showed as 2. The rail no longer shows a dimmed place for Access.

Closing keypaste's window into the menu bar or tray no longer locks your vaults: they stay unlocked, and agents still get their answers, until the idle lock, Ctrl+L or ⌘L, Lock in the menu bar or tray, `keypaste lock` or quitting. On a Mac the Dock icon stays while a vault is unlocked, so the Dock and ⌘Tab still reach keypaste.

Environments manages a project's values, and `keypaste run` and the shell hook run programs with them; the app itself starts no program. A stage's variables are one card of rows, each name at the left and its masked value at the row's end, as an item reads; a row names the item it lives on only when that is not the stage's usual one, and its menu copies, replaces or removes it. The last row takes `NAME=value`, or a whole `.env` pasted, and lists each name as new, replacing the current value, unchanged or refused, and the other stages that change with it, before anything is saved; it never shows a value, and you never choose an item for a new key. Copy ▾ copies the stage as a `.env` through the clipboard that clears itself, asking first for a protected stage, or its `kp://` references, or the run command. Under the project's name is the folder it lives in on this computer and the stage that folder uses, with Change…; when the folder holds a plain `.env` with names the stage lacks, Move into keypaste saves its values, writes `.env.keypaste`, adds `.env` to `.gitignore` and deletes `.env` while it still holds what was read. Settings › General shows the shell hook's line for your shell, with Copy, or, until a terminal can run `keypaste` on a Mac or Linux, Link first ([desktop](docs/desktop.md#environments)).

`keypaste run` in a terminal asks the desktop app or `keypaste approve` when one holds the vault unlocked, as `--session` did, so you type no master password and Activity lists the run; with nothing holding the vault it asks for the master password as before. With its input piped, as in a script, it opens the vault and reads the master password from the pipe as before, so a piped password is never left for the command to read. `--session` still asks only the app, and the new `--no-session` always opens the vault with its master password, for a script that pipes the password in. The run command a project offers to copy is now `keypaste run -p <stage> <project> -- <command>`, adding `--vault` only when the vault isn't the one chosen for the terminal or another open vault has a project of the same name. Copying it while a terminal can't find `keypaste` yet, on a Mac or Linux, offers Link the keypaste command…. When `TMPDIR` names a folder too long for the socket keypaste reaches the app through, `keypaste run`, the shell hook, `keypaste doctor`, `keypaste approve` and an AI tool's bridge say so instead of failing or reading it as nothing unlocked.

A project's folder now has a stage of its own, `dev` unless you choose another, and `keypaste run` and `keypaste env export` in that folder use it when `-p` names none; a `.env.keypaste` found there still keeps the stage it names. `projects.json` may hold a folder without a command, and its `stage` and `autoload`; a mapping that sets neither is written exactly as before, and one with a command still works with keypaste 1.0.0's `keypaste run`. A folder saved through a link, such as macOS's `/tmp` for `/private/tmp`, matches the terminal's directory either way, and keeps the path as you chose it.

A terminal can load a mapped folder's variables through keypaste's shell hook while keypaste is unlocked. The first load in a terminal asks in the app or in `keypaste approve`, naming the project, stage, variable names, folder, shell and terminal app, with Deny and Allow in this terminal; after that the same shell reloads them without asking each time it enters the folder, until keypaste locks, and every load is logged. A protected stage such as `prod` never loads this way, a load from anything but the terminal's own shell is refused, and in VS Code's or Cursor's terminal Deny is the default. The log's new method words are `shell-grant`, `protected` and `unbound`.

`keypaste hook zsh` (or `bash`, `fish`, `pwsh`) prints the one line that installs the hook in your shell's startup file; keypaste never edits it. Leaving the folder or locking keypaste unloads the variables at the next prompt and puts back earlier values, Deny or Ctrl+C holds until the terminal leaves the folder, and `keypaste stage <name>` switches the stage in that terminal. The hook names and never loads a variable that changes how the shell runs, such as `PATH` or `LD_PRELOAD`, loads nothing into a terminal an AI agent runs, and stops exporting the loaded names just before `claude`, `codex`, `cursor-agent` or `aider` starts, a list `KEYPASTE_HOOK_STRIP` changes ([hook](docs/cli/hook.md)).

Agents › Activity says who acted on each line: an agent by its name, or you, in the browser you paired, for its pairings and fills. A new filter, Your browser, lists the browser's lines alone, and Agents no longer includes them. The browser's lookups, which list a page's logins by name and release no password, are listed under Your browser alone, and under the other filters the line above the table counts them; the audit log itself still records every lookup, and `keypaste log` shows them all. An item's Agent access card counts only what agents received, not the logins your browser filled, which Activity lists under Your browser.

You can copy from keypaste without the mouse. In the item list's search, Down and Up choose through the matches and Return chooses the first, with the keyboard still in the search, and Ctrl+C, or ⌘C on a Mac, copies the chosen item's password unless you have selected some of the search's text. A search that hides the chosen item now chooses its first match instead of closing it. Shift+Ctrl+C, or ⇧⌘C, copies the chosen item's username and Ctrl+T, or ⌘T, its one-time code; both are in the Item menu, and each is off when the item has none.

A keyboard shortcut opens quick search from any app: ⌃⌘K on a Mac and Alt+Shift+K on Windows and Linux, which those systems don't use themselves. Search… in the menu bar or tray menu, and in the Dock menu on a Mac, does the same. Quick search is a small window that searches every unlocked vault as the item list does and shows each match's title, username and vault, never a password, note or field's value. Down and Up choose a match, and Return copies its password, which clears after the countdown as any copy does, and closes the window so the app you were in has the keyboard back; on a Mac keypaste hides. Shift+Ctrl+C or ⇧⌘C copies the username and Ctrl+T or ⌘T the one-time code the same way, Ctrl+Return or ⌘Return, or Open in keypaste, opens the item in keypaste's window, and Escape closes quick search, as clicking elsewhere and any lock do. With every vault locked it asks Touch ID or Windows Hello first where they can reopen a vault, then opens; where they can't, it shows the unlock screen. With an agent's request waiting it brings that prompt forward instead, with Deny holding the keyboard and the allows waiting a second as always. Settings › General's Search from any app chooses other keys or turns them off, and says when another app already uses them, and The shortcut opens can choose the keypaste window instead, which comes forward on Items with the search empty and ready to type in. It needs no permission: macOS, Windows and X11 hand keypaste that one chord and no other key. Under Wayland, which lets no app take a key from the others, there is none.

Bringing keypaste forward yourself, from the Dock, the menu bar or tray icon, or your browser's Unlock…, now asks Touch ID or Windows Hello at once for a vault they can reopen, as pressing the notification already did; if you cancel, Unlock with Touch ID or Windows Hello stays on the screen. Where the unlock screen offers it alone, that button has the keyboard and answers Return. An agent's request never asks.

Your browser's Unlock… and New login… now hand you back to the browser. Once the vault Unlock… named opens, by its master password, Touch ID or Windows Hello, keypaste hides so the browser is in front and the key icon lists that vault's logins; on Windows and Linux it goes into the tray, and stays in front while Keep in tray is off. A vault you unlock after bringing keypaste forward yourself keeps it in front. New login… opens titled with the page's site, such as github.com, with the page's address as its website, as before, and the username the vault uses most filled in, and Save or Cancel hides keypaste again.

New's menu in the sidebar shows its choices again; it had opened empty. An item's notes can be selected, and copying a selection clears it from the clipboard after the countdown, as Copy password does. The Agents screen's list starts level with Items' instead of lower.

The app's title band is thinner, New spans the sidebar, the item list shows its count beside its title with the search under it, and a new sidebar place, Other, lists identities, SSH keys and Wi-Fi networks.

With several vaults open, an agent asking for a locked one, one of several or one you locked alone while another stays open, now brings up keypaste's notice, and the agent hears that the app is open and the vault is locked instead of being told to run `keypaste approve`. Sharing an item from a second open vault shares that vault's item, where before it said the item was missing, or shared the other vault's value when both held a copy, and the Share dialog closes when its vault locks, taking the item and the passphrase you typed with it. Settings › Share links and Settings › Scoped tokens show and create links and tokens in the vault Settings shows, not always in the first vault you opened. When the run command a project offers to copy names its vault and the vault's file path holds characters a terminal could run or change, the project shows no command to copy and says why.

An item list or an agent's request reading the vault no longer fails, or closes the window, when an edit such as an agent's approved save lands at the same moment. The Environments card says approval required, not set, for an item in a protected stage such as prod, since agents are always asked for it, and removing a misspelled protected tag no longer suggests the item's group might still protect the item; only the item's own tags can.

On a Mac, Open at login stays off and Settings offers no Link when keypaste runs from the disk image or from the temporary copy macOS makes of a downloaded app: Settings says to move keypaste to Applications first, so neither the login item nor `/usr/local/bin/keypaste` points at an app that is gone once you eject or quit it.

Your browser's list of logins on a page now comes from the vaults unlocked in keypaste at that moment. It kept to the vaults chosen or listed in keypaste when the browser started, so a vault you opened after that could read as locked until the browser restarted.

Close vault now forgets the vault everywhere keypaste listed it: the unlock screen's recent vaults, the vaults listed after an unlock, and the vault chosen for agents and the terminal, which passes to the vault you opened most recently that is still there. A recent vault whose file is gone offers Locate…, which lists the file where it is now in its place, and Remove from list.

When keypaste is locked, the browser extension's toolbar popup shows Locked with its unlock button instead of Can't reach keypaste, and it finds an unlocked vault when another of your vaults is locked.

`keypaste get` and `keypaste share` leave the clipboard alone when it clears if you copied something else in the meantime. `keypaste get` closes the vault and forgets the master password before it waits to clear the clipboard, and its `--timeout` refuses more than 4294967 seconds, about 49 days, instead of crashing and leaving the secret on the clipboard. `keypaste share --ttl` with a very large number says which spans it takes instead of crashing. `keypaste` on its own says the vault was chosen in the app or with `keypaste use`, and `keypaste approve --help` says each agent's settings are kept on this computer, sealed with the vault's key, not in the vault.

If `app.toml` can't be read, keypaste no longer removes agent log days older than a year: it keeps the whole log until the file is fixed, still folding lookups older than 30 days, and `keypaste doctor` says that deleting the file sets the log back to being kept for one year.

An agent's page asks one question instead of a grid of eight kinds by four answers: When Claude Code asks, or whichever agent it is, is one menu, the default marked as the default, Ask every time or Block, for every kind at once, and Per kind… holds a menu for each kind, which also offers Allow without asking. An agent whose kinds already differ keeps exactly what it had: its page opens Per kind… and the one menu says Varies by kind. Following a default that is Allow, where the agent had its own Ask or Block, now asks you to confirm as Allow does. Connecting an AI tool leads with Add it for me, now always the sheet's main button, and the entry to paste and the name for a tool set up by hand are under Set it up by hand, which opens by itself when keypaste can't change the tool's settings or you're giving an agent a name. Activity's Result column is wider, so results such as You picked it in the page read whole.

Always allow on a prompt now takes effect at once, in the app and with `a` at `keypaste approve`, with no second question; it is still offered only where it was, and `keypaste approve` then shows the `keypaste clients <agent> --forget <key>` command that undoes it, as well as the agent's page in the app. Allowing on a prompt that stayed on screen while the computer slept releases nothing once its time to answer has passed: it counts as unanswered, and a late Deny still holds the same request back for a minute. When an agent gives up on a save or an item change it asked for, the agent log records it once, saying what happened, instead of adding a second line that says the approver could not be asked. A click on a prompt's allow answers as soon as the prompt has had focus for 0.3 seconds, while Return and Space still wait a second, and a click on a prompt without focus only brings it forward. A revealed value no longer hides itself after 30 seconds: it stays until you press Hide, leave the item or the window, or keypaste locks.

On a Mac, the app now unlocks a vault again with Touch ID after you lock it or it locks when idle or minimized, as it does with Windows Hello on Windows. After each unlock with the master password, Touch ID asks to keep it, and the unlock screen then offers Unlock with Touch ID above the master password, which stays. Only fingerprints enrolled at that moment reopen it: adding or removing one, `keypaste lock`, opening another vault, a changed password or key file and quitting need the master password. The vault's key parts stay in the app's memory; the key that seals them is kept in the Mac's keychain, on that Mac only, and deleted when it is no longer needed. Only keypaste's signed app can use Touch ID. Pressing the notification that an agent asked for a locked vault now asks Touch ID or Windows Hello straight away where it can reopen that vault, and keypaste's signed Mac app now carries the entitlement macOS needs to show the notification that a request is waiting for your answer during Focus, as a time-sensitive notification; no one has seen it do so yet.

The README is now a short introduction, installation moved to [docs/install.md](docs/install.md), and every guide and reference is rewritten to be shorter and organised by task.

The browser extension's list of logins on a page is shown and placed only once its fonts and colours have loaded, so it no longer opens a little too large and then shifts.

`recommendations.json` no longer names the items, fields, projects or reminders you dismissed: each dismissal is kept as a digest under a key the vault holds, which the first dismissal in a vault without one saves into it. Dismissals an earlier build wrote still hold and are rewritten that way at your next dismissal or review in that vault.

A KDBX 3.1 vault's first save in keypaste keeps a copy of the file in `<vault>.backups` however recent the last one is, and the app, the CLI and `keypaste approve` say once that KeePass before 2.35 can't open the saved vault and where the old file is. That notice, and the one about another program's data, now say the copy stays among the backups for up to about four weeks, and attributes and header fields KeePassLib does not know are kept and named as unknown elements are.

A vault opened through a symbolic link keeps its backups in `<vault>.backups` beside the file the link points to, which is the file its saves replace, so opening it by the link and by the file no longer splits them; copies an earlier build kept beside the link are still listed, restorable and rotated when the vault is opened through that link. A browser's pairing now survives the relay naming the same vault by another path.

A new vault's first save, in `keypaste init` or the app's Create, writes a temporary file beside it and renames it into place, so a crash leaves no partial vault at the path and trying again works; the new file is readable by its owner alone on macOS and Linux. On macOS every save, backup, restore and export is flushed past the drive's cache.

A save on a full disk fails at once, naming the cause, instead of retrying for about two seconds, and removes the file it could not finish. A save or restore whose folder the system would not flush to the disk says so, in the app's notice, on stderr or in `keypaste approve`'s terminal, since a power cut before the system writes it could bring back the earlier file. Watching an open vault for another program's save reads the whole file only when its size or time changed, and once a minute regardless, rather than every five seconds, so a large or cloud-only vault is not reread or downloaded while nothing changes.

Each vault's agent settings in `~/.keypaste/agents/` no longer keep the sites where a browser filled a login; a file an earlier build wrote is rewritten without them at the first unlock, sealed, with every setting kept and one line in the log.

Security in the app suggests strengthening a vault whose password protection is weaker than keypaste's, AES-KDF or Argon2 below keypaste's settings, and `keypaste doctor` notes it; Strengthen says first that KeePass before 2.35 can no longer open the vault, while current KeePass, KeePassXC and the mobile apps can, then saves it with keypaste's Argon2 and keeps a copy of the file as it was. Nothing changes until you choose it.

A save that leaves out data another program or a newer KeePass format wrote in the vault, which keypaste can't keep, first keeps a copy of the file in `<vault>.backups` however recent the last one is, and the app, the CLI and `keypaste approve` say once where that copy is; saving goes on as before.

Unlocking a vault in the app, a CLI command or `keypaste approve` warns, and still opens it, when the file is an older copy than the one this computer last opened or saved, as a backup another program restored, a sync tool bringing back an earlier version or someone replacing the file leaves it; restoring a backup in keypaste is not warned of. Each keypaste save counts up a number the vault carries for this.

Conflicted copies OneDrive and iCloud Drive leave beside a vault are found as Syncthing's, Dropbox's and Nextcloud's are, and `keypaste approve` names each one it finds in its terminal and says where to merge it, as the app's Security lists it.

`keypaste init` and restoring a backup from the desktop app's unlock screen are refused while another keypaste process holds the vault, naming it, as the commands that save already were, and both are refused while file locking is turned off (`DOTNET_SYSTEM_IO_DISABLEFILELOCKING`).

The macOS app and CLI are signed with keypaste's Developer ID under the hardened runtime and notarized before they publish. The disk image carries its ticket stapled, so macOS can check it offline; the CLI is a bare program that can't carry one, so macOS checks it online. On Windows, the programs keypaste compiles and the MSI are signed with keypaste's Authenticode identity and timestamped. The Linux AppImage is not signed; verify it with its published hash and GitHub's build attestation, as for the Linux CLI ([SECURITY](SECURITY.md#verifying-a-release)).

A save no longer overwrites another program's save that lands while keypaste derives the vault's keys or writes the file: it is refused as a save over an earlier change is, and an overwrite you chose still replaces it.

A vault opened through a symbolic link is saved and restored by replacing the file the link points to with one rename, so the link stays and a failed or interrupted save no longer leaves the vault empty; on Windows the same holds for a file marked as a reparse point that is not a link, as OneDrive marks some.

`keypaste approve` merges another program's save of its vault while it runs, as the app does, saying in its terminal what it merged, and answers agents from the merged copy without a restart.

`keypaste approve` answers a request whose standard input has closed as having nobody to answer, saying so, with no refusal cooldown; an agent's listing that was withdrawn or failed is logged as cancelled or failed, not as no approver; an expiry that passes while a vault is unlocked shows in Security without a save; the locked screen follows `app.toml` being deleted and keeps reading it where the system refuses a file watch; on Linux, Open at login follows an AppImage that was moved; a share link counts as a use only in the vault it was made from; and on macOS the app no longer quits when a screen reader is running and an announcement clears.

The browser extension takes keypaste's look and words: Connect is Pair, each popup names its state and the step that fixes an error, the in-page list has a row for every state, and a login field's button is a key.

The desktop app is redrawn to one set of buttons, menus, focus rings and grouped rows: search sits at the top of the list, Lock on the rail, unlock and first launch drop the grid, prompts show their time as a bar, Agents connects a tool from one sheet with its setup prompt and config, Security moves a note's keys together, and Settings is one list of sections.

The desktop app shows each vault as one flat list; new items go to the top level, and groups already in a file are kept untouched.

The desktop app asks for crash reports on their own at first launch; they stay off unless you say yes, and accepting the terms no longer turns them on.

Saving a vault that needs a hardware key now reads the new file back, and backups and saves are flushed to disk.

A save that would lose an item nobody deleted is refused, and backups now keep one copy a day for a week and one a week for four weeks besides the last five.

The window does less: with one vault the sidebar lists its places with no account around them, item rows drop their times (the time is the row's tooltip and the item's Modified line), prompts are headed by the keypaste wordmark with a tighter item picker and quote, and an item's tile shows the mark of a popular service its website belongs to, or an icon for its kind or a local host, from icons keypaste carries and never downloads ([desktop](docs/desktop.md#layout)).

New item opens a grid of templates, Login, API key, Environment, Card, Note, Identity, SSH key, Server, Database, Wi-Fi and Blank item, whose tile opens a form that saves in any open vault and takes any field; the "+" beside the list's title makes the kind its place lists, or offers a short menu on All items, and a card or identity is tagged so agent settings treat its protected fields as card or identity values ([desktop](docs/desktop.md#new-item-and-the-generator)).

The window now works with several vaults: Add vault… at the sidebar's foot or in the File menu opens or creates another vault, Close vault takes one out, a locked vault shows its own unlock form while the others stay open, another program's save of any open vault is merged within five seconds, All Accounts and Favorites list and search every open vault's items, Settings, Agents and Security act on the vault you pick, and the browser's Unlock… and New login… open that vault's unlock or a new login for the site ([desktop](docs/desktop.md#layout)).

A project in Environments is headed by its tile, its name and its stages as one segmented control, a dot marking a stage that lacks a value; the selected stage's variables flag "Missing in prod" and "Same as staging", with Add stage and Edit's menu ([desktop](docs/desktop.md#environments)). dev, staging and prod are now called stages in the app, the CLI's sentences and help, the bridge's tool descriptions and the documents; the `env:<project>:<stage>` tag, `--profile` and every JSON name are unchanged.

Connect lets you choose the vaults an AI tool can reach, the one in view by default, and the tool sees them all through one keypaste connection whose searches name each item's vault, while each vault's own rules and prompts decide; a locked vault is named as locked without holding up the others, and the browser's list of logins no longer says keypaste is locked while another vault is open ([mcp-setup](docs/mcp-setup.md#the-tools)).

Clicking keypaste's key icon in a login field opens keypaste's list of the site's logins from every open vault, by name and with no password, saying which vaults are locked; the login you pick fills at once, and the log records it as `picked` with the page's origin. Nothing is asked of keypaste as a page loads, and on an `http` page, a single-label host or a form posting to another site the list warns before you pick.

Every prompt is now a card from keypaste: who is asking, marked Verified only when keypaste checked with the system that it is keypaste started by that AI tool, then the question, the item by its title, the agent's own words and Details. Return allows once after the card has been up a second and Escape denies; the terminal names an item by its title and group, and a run's environment as its stage.

Pressing Connect in keypaste's extension brings keypaste's pairing window at once, showing the same six digits as the extension; pair only if they match. Pair a browser in Settings and `keypaste approve --pair-browser` are gone, one pairing per browser serves every open vault, kept on this computer rather than in a vault, and a browser paired before needs to pair once more.

Each vault keeps its own agent rules on this computer, and `keypaste clients` changes the rules of the vault it names. The app holds several vaults open at once underneath, each with its own connection for agents, locking together and showing one prompt at a time.

The desktop takes a native look: macOS's light and dark greys, your system's accent colour in place of amber, followed as you change it, the system's own fonts, grouped rows like System Settings, a macOS segmented control and a tinted selection with no bar.

The window is laid out like Outlook for Mac: a rail of Items, Agents, Security and Settings, a sidebar with New and each open vault's places (All items, Logins, API keys, Environments, Notes and Trash) with their counts, the search in the title bar, items as monograms in sections of Today, This week and Older, and an item headed by its tile and its fields grouped as System Settings groups them. Recommendations is now Security, on the rail, and switches and checkboxes take your accent colour. The star on an item tags it `favorite`, which KeePassXC shows as a tag, and Favorites lists those items; an item's fields say Website and One-time code; and Settings › Reduce transparency draws the sidebar solid on macOS.

Settings shows each switch's whole label, and the extension says when it can't reach keypaste and names Settings › Browser.

keypaste's extension fills in real Chrome, Edge, Brave, Firefox and LibreWolf on Windows, macOS and Linux. LibreWolf takes the Firefox add-on and reads Firefox's setting, so Settings › Browser fill and `keypaste browser` turn the two on and off together. A click or Connect made while the extension is starting is no longer lost; a page of another site you move to in the same tab no longer gets the last site's logins; and on macOS, turning on Brave writes the file Brave reads, which is Chrome's, so Chrome turns on and off with it, as on Windows.

keypaste fills a login in the browser through its own extension, naming the site when it asks you; a page that just loads asks you nothing, `keypaste approve` asks the same question in its terminal, and every login filled is recorded in Activity.

An agent's request for a value of an item tagged into a protected stage, such as `env:billing:prod`, is now asked every time with Deny or Allow once, whatever Agents allows or an Always allow kept, as a run of its set already is.

Recommendations now lists an item whose KeePass expiry date is within Settings › Remind me before an item expires (off, 7, 14 or 30 days, 14 by default), and an item tagged `needs-update`, each with a button that opens in your browser the provider's page for a new key, a login's change-password page or the item's URL; keypaste makes no request and changes nothing at the provider.

An agent can ask with `request_item_change` to move an item it sees whole to Trash, mark it expired with KeePass's own expiry date, or delete for good an item it created itself through a `request_save` you approved; each is asked every time in the app or at `keypaste approve`, Deny or Allow, and made only once you allow it. It can add or remove the item's `needs-update` tag without asking. Every change is recorded in the agent log before the vault is saved, and one that cannot be recorded is not made.

The app and `keypaste approve` fold an agent's or your browser's lookups older than 30 days into one audit line per agent or browser pairing per day and remove whole days older than Settings › Keep the agent log for (a year by default, never under 30 days), sealing what stays with the vault's checkpoint key; every other line keeps its bytes, and `keypaste log verify` checks the seal.

An agent can ask with `request_linked_set` for up to four fields of one item and the items `find_access` links to it, such as a database's host, username and password, in one prompt that you allow once or deny; a set is always asked about, a blocked field refuses it whole, and each released field is its own audit line.

Each audit line the app or `keypaste approve` writes for a request names the program that connected, its process id, path and whether its code signature checks out, in a new `caller` object; nothing is refused because of it.

An agent can search the items it may see with `find_access`, by text, host, kind, project or a related item, and gets each item's handle, origin, username when Settings shows it, the items it shares a site, a project or an account with, and the projects the items found belong to with their environments, never a value. Hosts and references, a new switch beside Usernames in Agents, off by default, adds the host in a `Host` field and links between items one of whose fields references the other.

Turning on Usernames or Hosts and references in Agents first asks you to confirm, saying what every agent will then see and that it reaches their AI tool's provider; Cancel leaves the switch off, and turning one off still takes effect at once.

The app and `keypaste approve` sign the audit log every 64 lines they write and when the vault locks, with a key kept in the vault, and `keypaste log verify --checkpoints` and Activity's Verify chain check those signatures, so rewriting the log before the last one needs the unlocked vault.

On Linux and macOS keypaste turns off core dumps of its own memory as it starts, and the commands `keypaste run` and an agent's `run` start inherit that; `ulimit -S -c` turns them back on for a command; the desktop packages leave out .NET's `createdump`, the app opens no .NET diagnostics port, and secret buffers stay out of swap where the system allows.

keypaste has its own browser extension, a simplified fork of KeePassXC-Browser for Chrome, Chromium, Edge, Brave, Firefox and LibreWolf that pairs with keypaste and fills logins, in keypaste's design; it is not in the stores yet.

Settings › Browser fill and `keypaste browser` turn keypaste on and off as Chrome's, Chromium's, Edge's, Brave's and Firefox's host for keypaste's own browser extension, and show which program each browser starts and whether the extension is installed in it. keypaste no longer answers KeePassXC-Browser.

keypaste.com's pages carry structured data for search engines.

Quitting the desktop app just after its window moved no longer ends it with a crash report.

An item's kind (Login, API key, Database, Server or Secure note) is kept as its KeePass icon, so KeePassXC shows the same icon, and Item › Change kind changes it without touching its fields.

New item and the password generator open as sheets over the window, Import sits at the sidebar's foot, an open item has a share button, and a username box completes a username the vault already uses.

The desktop app shows Items, Agents and Trash as a list beside the chosen item, with an item's fields in grouped rows you press to copy. The keypaste wordmark leaves the unlocked window, and the vault's name, save state and Lock sit at the foot of the sidebar.

History and the activity log are one Activity screen under Agents, which keeps sortable, resizable columns.

The sidebar has its own + for a new project, imports and sharing, and the item list's + adds an item by its kind.

A username box suggests the usernames and email addresses the vault already uses.

Every place that makes a password uses one generator, which changes the field only when you press Apply.

In the desktop app you can give an item a one-time code (TOTP) by pasting the setup key or `otpauth://` link a site shows, in New item or from the item's pane or the Item menu, which can also replace or remove it. keypaste keeps it in the protected `otp` field, where KeePassXC 2.8 reads it, and the item shows the live code and its countdown.

The desktop app's password generator now lets you choose a character password's length, with a number or a slider, which kinds of character it uses (letters, digits, symbols), and whether to leave out lookalikes such as 0 and O.

In the desktop app, an item with a one-time code no longer lists its `otp` field (or `TOTP Seed`, `TOTP Settings` or KeePass 2's `TimeOtp-*` fields) among its custom fields, so the pane no longer offers to reveal the seed. The fields stay in the vault, the export and the history.

The desktop app locks after 30 minutes without input by default, where it locked after five. Settings still offers one minute to eight hours, and a saved choice is kept.

`keypaste share revoke --expired` now writes one audit line for each link it forgets, as a single revoke does, naming the link's item. If a line can't be written the links stay forgotten and the command says so.

When the audit log has opened but can no longer be written, the desktop app now says so once in a pop-up with the fix and keeps a message on Agents until a line is written.

A scoped token you have just created and not yet copied now stays on its screen when another device's changes are merged, and leaving the screen asks first.

On Windows, an agent's request no longer misses a locked desktop app, and is told no keypaste app is open, when several agents ask at once while the app is busy.

On a Mac whose every display is asleep, the desktop app now waits for a display and then starts, instead of crashing at launch.

The desktop app's first-launch screen now says that continuing agrees to the terms of use for keypaste's online services and to sending crash reports, and that the software itself is under AGPL-3.0. The wording is a draft until the terms are approved.

The first time you share from a keypaste home, `keypaste share` prints one line on stderr linking keypaste.com's terms of use. It asks nothing, and a share to another service with `--endpoint` doesn't print it.

The desktop app's merge notice and the merge's audit line no longer say another program's settings for an agent now apply: those records in the vault decide nothing, and an Always allow you remove stays removed through a merge.

Agents' status mark in the desktop app now differs by shape as well as colour: a filled dot while answering agents, a ring while not, a diamond while refusing them.

A share link now records the item it was made from, on its audit line and its row, so Share links says which of two items with the same name it shares. Links and audit lines made before this stay as they were.

When the audit log won't open and keypaste is refusing agents, the desktop app now says so once in a pop-up with the fix, and keeps a message on Agents until the log opens.

An item open in the desktop app now shows what another device, program or terminal changed, at once or, if you are editing it or have typed into one of its forms, when that form closes. Saving an edit or a rename now writes only what you changed, so it no longer undoes another device's change to the rest.

keypaste now keeps both devices' changes when they edited different fields of one item, and offers a sync tool's conflicted copy for review and merge in Recommendations. A vault file that disappears or can't be read can be saved back from what is open.

Agents now has **Connect an AI tool…**, with a setup prompt to copy, a specific app to connect or MCP to add by hand, keeps connections on their own tab and shows the folder each live session reports. Recommendations moved under Items, and the key file warning moved there from the banner.

Settings is now three sections, General, This vault and Browser, and changing what unlocks the vault opens behind Change…. What agents get moved to Agents.

A save KeePassXC makes while keypaste has the vault open no longer marks every item with browser-extension data as changed: the merge reports only what KeePassXC changed, and untouched items keep their dates and history. Every save now opens what it wrote before replacing the vault, so a bad write is refused, and keeps the file's permissions.

Every agent's request is now decided by the kind of value it asks for: passwords, custom fields, project variables, TOTP codes, notes and attachments are each Ask, Allow or Block for every agent in Agents › What agents get, Ask by default, and Allow takes effect only once you confirm it. Agents see each item's title, group, tags and URL, and its username unless you turn that off; a passkey is never released. A prompt offers Deny, Allow once and, where offered, Always allow; an agent's run stays off until you turn it on and each run is asked, and an agent can ask for one attachment by name with `request_attachment`, up to 5 MiB. The rules are kept on this computer in `~/.keypaste/agents/`, sealed with a key the vault holds, and a file changed outside keypaste is ignored until you set the rules again. Automatic and Automatic with commands, Can see, project rows, limits, `clients.toml`, ACAF v1.2 and `request_access_change` are gone, and agent settings a vault already holds are ignored and left in place.

A prompt now offers Always allow for an agent whose bridge has a label: it keeps that answer for that agent and that item's field, and the picker's Always allow keeps the item you picked for that name. An agent's page in Agents can set any kind of value differently for that agent, and lists each kept answer with Remove. The most specific answer decides: an item's field, then the agent's rule, then Settings; passkeys stay blocked. `keypaste clients` lists each agent's own rules and kept answers, and `--set <value>=ask|block|settings` and `--forget <key>` change them for less.

A request an agent makes while a prompt is already open now waits its turn instead of being refused as busy, so parallel calls and two tabs of one agent are each answered, in the order they came; each agent may have three waiting, and each prompt gets its full 45 seconds once it shows.

An agent can ask you to save a value it never sees, such as a new API key, with `request_save`: it names an item's field or a project's variable and why, you type, paste or generate the value in the app's prompt or at `keypaste approve` and save it, the item is created when there is none, a replace needs your confirmation, and the agent learns only whether it was saved.

Cards and identities have rules of their own: the protected fields of an item tagged `Credit Card` or `Identity`, as keypaste's Bitwarden and 1Password 1PUX imports tag them, and its LastPass import tags a card, are card values or identity values, each Ask, Allow or Block; an untagged card's fields stay protected custom fields.

Timed allowing is gone: no Allow for 1 hour, Allowances list, `keypaste grants`, `--max-ttl` or `ttl_seconds`. Restoring one of two same-named items from Trash brings it back under its own title.

When more than one item answers to an agent's request, such as two logins for one site, the app and `keypaste approve` now ask you to pick one instead of refusing it: each item shows its title, group, username and URL and the field asked for, its value masked, none is picked for you, and only the picked item's field is sent, whatever the rules allow. The audit log names the item a credential request reached by its ID as well as its path, and such an item's row and Agent access card show what was recorded for it alone.

Two items with one title in one group, such as two logins for one site, now each open in the desktop app, and copying, revealing, editing, renaming, moving, deleting, restoring, duplicating and sharing each acts on that item. Where the window has no Username column, each shows its username, or else its URL, after its title, and where neither differs its pane says so and offers Rename or move…. A terminal verb and a typed name that two items answer to stay refused, and a `kp://` reference is not offered for such an item.

The desktop app reads quieter. A card's or a form's heading is the size of a dialog's title, helper lines are no larger than their labels, and sidebar rows draw smaller icons. An empty list drops its column heads and says one next step, an empty log points to Agents, and Agents says what to do when it finds no AI tool. An agent's row shows its settings only where they differ from Every other agent's. Trash's note about the KeePass 4.1 format moved to the delete that first saves a file in it. Generate a new password, Recommendations' rows, a tag's Remove, Clear search, Search all items, Reload, Back, the log's Refresh and Show all, Forget recent vaults, replacing the terminal's link, a browser's pairing and the unlock screen's Create and Restore are now in the menus, and the same word is used on a button and its menu: URL, Restore this revision, Connect Cursor… and Disconnect…. Help names a platform only on that platform, and the log and the Connect check speak plainly.

The desktop app's type, spacing, corners and icons now follow its design's numbers: screen titles are at least 24 and machine text never falls below 12. Plain words are in the interface's face, Lock among them, and paths inside a sentence are in the mono face, as the vault's file name stays.

The desktop app's menus now hold most of its commands, with new Project and Agents menus, and field, attachment, key, token, share link and crash report rows have context menus; Windows and Linux get their own Window menu, and full screen says Enter or Exit. Form fields have a label above them, and what a form's field refuses appears under it as you type, or when you press the form's action for an empty field or mismatched passwords; slow key derivation in Import and Vault access shows a moving indicator, and more errors say what to do next. Connect's action now says what it does. New item's kind is a segmented control, and note bars no longer take the amber.

The desktop app says each fact once and gives its main job the room. An open item's custom field keeps Reveal and Copy on its row and moves replace, generate, rename, protection and remove into a ⋯ menu, also in the Item menu, and opening any menu hides a shown value. An item's empty rows are not drawn, and the pane's Copy now says Copy password. Items' rows say their kind by their icon alone, and History shows what changed with the rest in one line. Settings opens on settings: Recommendations is one line opening its own screen, grouped by problem. An Env cell names its item only where that differs from its column's usual one. Agents no longer shows a process and unlock ID, which are in Diagnostics, or a raw log, which is its History. Trash explains itself once.

keypaste's terms of use for its online services are now agreed to once, on the desktop app's one first-launch screen with a Terms of use link and one action, Continue, which includes sending crash reports; nothing is sent before it. There is no crash-report card on the unlock screen and no terms step in Share…, and Settings' Send crash reports switch turns reports off. If you already turned reports off, they stay off and you are not asked, unless you turn the switch back on under terms you have not agreed to, which shows that screen first. Revoking a live share link and deleting a waiting crash report now ask first, the confirmations in Trash and after a `.env` import answer Escape, a delete in a vault with no Trash says Delete for good, leaving a project with an unsaved directory or command asks first, a broken audit chain says what to do next, and the access-change and pairing prompts say how long they last.

The desktop app's window title now names the screen you are on, the pointing hand appears only on links, toasts sit under the title bar, clear of Items' search and New, and scroll bars follow the system's setting. A prompt without focus is drawn inactive and its allows can't be pressed until you come back to it, while Deny works at any time. A press on a prompt's button, a disarmed one included, no longer moves its window. Buttons say what they do, such as Connect Claude Code; a command with words that opens a form or a picker ends in an ellipsis, and one that only asks you to confirm does not. Learn more beside what an agent can see and a token's scope gives examples of what to write. The theme follows the system on macOS, on Windows and on any Linux desktop that reports light or dark, where a Light or Dark chosen earlier no longer counts; Settings keeps the choice only on a Linux desktop that reports neither. Items has a key for its icon, the activity log's Result reads whole from 840 to 1000 wide, an environment's "same as staging" wraps rather than being cut, and macOS asks to post notifications when you open Agents or Settings rather than beside a prompt.

Dates, times and table sorting in the desktop app now follow your language and region. The words are still English, no language has been added, and windows run left to right until a translation exists. A Linux machine with no ICU starts as before, in plain ISO dates and code point order.

The desktop app's Items and Trash lists sort from a menu in the list's header. The order lasts across runs, View › Reset list order undoes it, and it never touches the vault or the audit log.

In source, the desktop app can use the system's notifications; no person has seen one, and macOS posts them only from a signed build, which does not exist yet. A request that arrives while keypaste is in the background still opens its prompt, and also posts a notification, naming no item, vault or agent, whose Show the prompt brings the prompt forward with focus on Deny; a notification never answers a request and is gone once the request is. On macOS and Linux the notice that an agent found the app locked is to be an ordinary notification with Open keypaste; on Windows, and wherever the system cannot post one, it stays keypaste's own notice window. keypaste cannot see Focus or do-not-disturb, so the system may hold a notice with no window appearing.

In source, the desktop app takes files by drag and from the system; no real drag or Open With has been run. Drop a KeePass file, another app's export or a `.env` anywhere on an open vault for its import preview, or any other file to attach it to the open item; a frame and a caption say what a drop would do, and only when it would. The packages declare `.kdbx` as an Open With choice without taking the default from KeePassXC, though an AppImage's declaration reaches a file manager only through an integration tool, and a file opened that way, or passed to a second start, is only selected on the unlock screen.

Under 840 wide, the desktop app's sidebar now collapses to a rail of icons that keeps Items, Agents, Trash and Settings on screen, with each place's name as a tooltip and to a screen reader. Its first button opens the sidebar over the content, and View › Hide sidebar still hides everything, with a Show sidebar button left in the title bar. History and the Activity log move Where to a tooltip there, so each request's result reads whole.

Past the terms screen, the desktop app's first start now opens straight on the unlock screen. With no vault and no KeePassXC database, its first action is Create a vault, with a sentence on what a vault and its master password are, and someone with KeePassXC databases still sees them first. The app and the CLI's own sentences now say Trash, Group, Title, key file, top level and Disconnect, and flags such as `--keyfile` and `--client-label` keep working as they did.

The desktop app's reveal is now a button you press once, which a person who cannot hold a press, or who uses switch control or a screen reader, can use: it says Reveal or Hide, and a value hides when you press Hide, on leaving its item, when the window loses focus or is minimized, and on lock. An agent's settings open on Mode, Can see and May run commands as segmented controls, with Give values, patterns, project rows and limits behind More, open whenever any is set, and durations read "7 days" rather than "7d".

The desktop app's search now sits above the list it filters, reads "Search" and shows Find's own chord, and Find reaches it from any place. The file name stays in the title bar's status, a search that hides the selected item closes its pane, and a button at the start of the title bar shows a hidden sidebar.

The desktop app's interface now enlarges: View › Zoom in, Zoom out and Actual size (Cmd or Ctrl with +, − and 0) scale every window up to 200%, kept in `app.toml`, with the minimum window growing to match as far as the screen holds it and the interface scrolling inside where it does not; prompts show whole on any screen, and text in the access-change and terminal-edit prompts is no longer cut at the right edge.

The desktop app now reopens where you left it: its place and size, maximized or full screen, the line between the list and the preview, and the sidebar, kept in `app.toml` and brought back onto a screen if the one it was on has gone. The window goes down to 720 wide, where the sidebar collapses to a rail of icons and Items drops its Username and URL columns, and View › Hide sidebar hides the sidebar at any width.

The desktop app is easier to see: on the light palette focus, selection and warnings are drawn in a darker amber, most fields, checkboxes, radio buttons and switches keep WCAG's 3:1 edge on their ground, high-contrast light and dark palettes follow macOS's Increase Contrast and Windows' contrast themes, small buttons take a 20 by 20 target, and undoing a delete shows the item again in the pane.

The desktop app now works better with screen readers: every field and list row has a name, headings carry their level, buttons in a repeated row name what they act on, and unlock and form errors, toasts, the banner saying another program saved the vault and a prompt's opening with its time limit are each announced once. Fields labelled only by a placeholder now have a visible label, and the Agents row says live or refusing beside its dot.

The desktop app now says what is happening: a toast shows whether it reports a success, information or a warning, stays at least four seconds, waits while the pointer is on it and closes with ×, and later ones stack rather than replace it; a moving indicator and label sit beside each wait; errors end with what to do next; a password that alone does not open a vault says it may also need a key file or a YubiKey and opens More options; and empty lists offer Search all items, Clear search, Show all or New token.

The desktop app's Edit › Undo, ⌘Z or Ctrl+Z, now reverses the last delete, rename or move, or duplicate, until the next write to the vault, so a delete that goes to the recycle bin no longer asks first. Trash restores several selected rows at once. Every confirmation puts Cancel first and the action last, "Forget them all" and a browser pairing's Remove now confirm in place, and a terminal's `keypaste rm` on a vault with no recycle bin is approved with a danger button reading "Delete for good".

The desktop app keeps what you type: leaving a screen, choosing another item or pressing Escape on a form holding unsaved text now asks "Discard …?" with Cancel and Discard first, and a merge of another program's save leaves the form as typed; a lock still discards it. Forms answer Return with their confirm, never a danger one, and Escape with Cancel, the Share dialog gains a Cancel button, an error appears under its field as you type, and Create waits for a title.

The CLI and the desktop app are now built with .NET 10.0.14, which fixes an out-of-bounds write in the runtime's Brotli decoder (CVE-2026-111497); `v0.3.0` was built with an earlier, affected runtime.

Every row in the desktop app now has a context menu, opened by a right-click, a Control-click on macOS, the menu key or Shift+F10: an item's Copy username, Copy password, Open URL, Edit fields…, Rename or move…, Duplicate, Share… and Delete; a Trash row's Restore and Delete for good; a revision's Copy this revision's password and Restore this revision; a project's Open project; and an agent's Agent settings… and Disconnect agent. The same commands are in a new Item menu in the menu bar, and on Windows and Linux in the menu button, acting on the chosen row or, for an agent, the one the keyboard is in.

The desktop app generates a password where it goes: New item opens with one in its password field, ready to copy before you create the item, and Generate beside every password and protected field, in the forms and on an item, puts a new one there, with the old value kept in the item's history once you save. Generate password…, in File and Items' New menu, makes one on its own to copy, to start a new item with or to add to the chosen item as a field.

The desktop app has menus: on macOS a full menu bar, keypaste, File, Edit, View, Window and Help, with About keypaste, Settings… on ⌘, and a Dock menu, and on Windows and Linux the same menus from a button at the window's top left. The standard shortcuts work, among them ⌘N or Ctrl+N for a new item, ⌘F or Ctrl+F to search, ⌘W or Ctrl+W to close the window and ⌘Q or Ctrl+Q to quit, and outside a text field ⌘C or Ctrl+C copies the chosen item's password.

The desktop app's shortcuts now take Ctrl alone, or ⌘ alone on macOS, so typing a character with AltGr on Windows, such as "ł" on a Polish keyboard, no longer locks the vault, opens the file picker or changes place.

Every command's `--help` now has the layout of `keypaste --help`: what the command does, then its usage, commands, arguments and flags, each with a line saying what it is for. A mistyped command line names what is wrong and the `--help` to read.

When another program, such as KeePassXC or a sync tool, saves the vault the desktop app holds open, the app now merges that save with its own copy within five seconds, or at once when it is saving an edit of yours, instead of refusing agents until you reload: items are matched by identity and kept as whole versions, the older of two changes to one item goes into its History, an item deleted in one copy after the other changed it is kept with the change, in Trash, and the file the merge replaces is kept in `<vault>.backups`. The title bar says the vault is merging, and then that it was updated, or a notice names your changes it saved and the items both changed, never a value, until you dismiss it; agents are served from the merged copy in the same session and asked again. Reload is now offered only for a file the app will not merge, such as one that holds another vault.

The app's Settings has a Browser fill card listing each browser's pairing with when it was last used, with Remove; a pairing is made only after you confirm it in a window that names the extension's build and the pairing's name, or at `keypaste approve`'s terminal. Only a hash of the extension's key is kept, and each pairing, refusal and removal is recorded. Nothing installs keypaste for a browser yet, and nothing is filled yet.

A revoked scoped token now stays revoked when KeePassXC merges in a copy of the vault that still holds it: revoking keeps the token's record in `.keypaste/tokens`, with no verifier and marked revoked, until the token would have expired, and only then removes it.

The app's Import KeePass database is now Import from another app, in Items' New menu, on an empty vault's Items screen and, on macOS, under File, and it also takes the exports `keypaste import` reads: Bitwarden's `.json`, 1Password's `.1pux` and `.csv`, LastPass's `.csv` and KeePassXC's `.csv`. For an export, its dialog shows where each item will land and lists everything that will not, with why; an item whose name your vault already has is kept beside it as `GitHub (2)`, or skipped if you choose, and nothing in your vault is replaced. Import copies everything or nothing, then says what it copied and tells you to delete the export, which holds your passwords unencrypted and which keypaste leaves where it is. An encrypted Bitwarden export is refused, saying how to export one keypaste reads.

The desktop app now sends crash reports once you continue past its first-launch screen, which says so and links keypaste's terms of use. Settings has a switch that turns them off, and Settings › Advanced › Diagnostics lists the reports waiting to be sent, each exactly as it would be sent, with Delete. A report holds the version, your system, which screen was open and where in keypaste's code the failure happened, never anything from your vault, a message, a path or anything that identifies you; only keypaste's packages send them, and the CLI, `keypaste approve` and the bridge send none. An error the app did not expect on its screen thread now locks the vault, clears a copied secret and quits, rather than leaving the copy on the clipboard.

`keypaste import <file>` now also copies 1Password's 1PUX export into your vault, read in memory: each vault becomes a group under one named after the file, and each item lands with its username, password, web addresses, notes, tags and TOTP, which lands in KeePassXC's `otp` field, its earlier passwords in history and its category as a tag, a favorite tagged `Favorite` and an archived item `Archived`. Its other fields land as custom fields named as KeePassXC's own import names them, protected where 1Password conceals them, and documents and attached files of up to 5 MiB as attachments. Items in Recently Deleted are left behind, and what lands nowhere, such as a second TOTP, a vault's icon or a file over 5 MiB, is named with why; 1Password leaves passkeys out of a 1PUX export. An archive that lists more than 10,000 files, would unpack to more than 512 MiB or holds a path that leaves it is refused before anything is unpacked.

`keypaste import <file>` now also copies KeePassXC's CSV export into your vault, under a group named after the file, each item in its KeePassXC group below the root, with its username, password, URL, notes and TOTP, which lands in KeePassXC's `otp` field, and when it was created and last changed. The items KeePassXC exports from its recycle bin are left behind, as a KeePass file's import leaves them, and named as not imported, as is an icon other than the key. The CSV leaves out custom fields, attachments, history, tags and expiry, which importing the `.kdbx` itself keeps.

`keypaste import <file>` now also copies 1Password's CSV export into your vault: 1Password 8's, of its Login and Password items, or an earlier version's common fields exported with column labels. Each item lands under a group named after the file with its username, password, web address, notes and TOTP, which lands in KeePassXC's `otp` field, and its tags; a favorite gets the tag `Favorite` and an archived item `Archived`, as KeePassXC's 1Password import gives them, and an earlier version's item type becomes a tag. 1Password's CSV leaves out vaults, folders, other item types, custom fields and attachments.

`keypaste import <file>` now copies LastPass's CSV export, from LastPass's vault or `lpass export`, into your vault, all of it or nothing, under a group named after the file and each item in its LastPass folder: a site with its web address, notes and TOTP, which lands in KeePassXC's `otp` field, a secure note as its notes, and a typed note, such as a card, a server or an SSH key, with each value a protected field and its type a tag. A favorite gets the tag `Favorite`, as KeePassXC's importers give one. `--dry-run` shows where each item lands and names everything that does not, with why, and `--skip-existing` skips an item your vault already has by name. LastPass's export carries no attachments.

`keypaste import` now copies in Bitwarden's `.json` export, of your own vault or an organization's, under a group named after the file, each item in its folder or first collection: a login's username, password, web addresses, TOTP and passkey, in the fields KeePassXC reads them from, and the details of cards, identities, SSH keys, bank accounts, driver's licenses and passports as fields, protected where Bitwarden hides them, with earlier passwords in history, favorites tagged `Favorite` and archived items `Archived`. `--dry-run` shows where each item would land, and both say what is not copied and why, such as a second passkey on one item, linked fields and the attachments the export leaves out; `--skip-existing` leaves out each item your vault already has by name. An encrypted or password-protected export is refused, saying how to export one keypaste reads.

The app's Import KeePass database dialog now opens a file that also needs a YubiKey: Use a YubiKey asks slot 2 unless you choose slot 1, the dialog says Touch your YubiKey while the key waits, with a Cancel, and names a missing key, an empty slot and a touch that never came. Keeping the file in place hands its slot to the unlock screen. `keypaste import` still cannot ask a hardware key.

On Windows, the app now unlocks a vault again with Windows Hello after you lock it, it locks when idle or minimized, or you close it into the tray, as KeePassXC 2.8 does. After each unlock with the master password, Windows Hello asks to keep it, and the unlock screen then offers Unlock with Windows Hello above the master password, which stays. `keypaste lock`, opening another vault, a changed password or keyfile and quitting still need the master password, nothing is written to disk, and a vault that needs a YubiKey asks for its touch again.

On Windows, an agent asking just after another while the app was open, locked and busy could be told that no keypaste app was open; the app now keeps its pipe ready for the next agent. A bridge whose connection to the app ends before it has checked who made the pipe now tells its agent that no app was found, rather than failing the request.

An item in the app now lists its attachments by name and size, with Add attachment, which attaches a file of up to 5 MiB under the file's name, and Replace, Remove and Save on each one. Save writes a copy, unencrypted, only to a new file you choose and never over one, and the app never opens or runs an attachment. When the vault's history size limit means history cannot keep the item as it was, the item says what is gone.

`keypaste attachment` lists an item's attachments by name and size, attaches a file of up to 5 MiB, replaces or removes one, keeping what it held in the item's history, and saves one to a new file you name; KeePassXC reads every change, and the attachments you do not touch stay byte for byte. While the app or `keypaste approve` holds the vault, adding, replacing and removing are refused.

A value holding a `{S:…}` whose name holds braces, such as `{S:a{PASSWORD}b}`, is now refused and named, as `{REF:…}` is: KeePassXC reads it as one field named `a{PASSWORD}b`, and keypaste releases no field so named, where it had filled in the `{PASSWORD}` inside the name.

The idle warning now gives a screen reader its first line, "Locking in 30 seconds.", once per warning, as an earlier entry said it did; Avalonia had named it by its ticking text, a new name each second.

A value with a KeePass placeholder or escape inside braces that name no placeholder, such as `{x{PASSWORD}y}` or `{\{PASSWORD\}}`, is now refused and named, as `{REF:…}` is, because KeePassXC 2.7.11 fills in that inside and 2.8 does not.

On Linux, the first run now also offers the databases KeePassXC 2.8 last opened, which it keeps in `~/.local/state/keepassxc` rather than `~/.cache/keepassxc`.

`keypaste doctor` now says which Argon2 derives your vault keys: the `argon2.dll` or `libargon2.1.dylib` beside `keypaste` on Windows and macOS, or the system's libargon2 on Linux. When the file is missing or does not work, or Linux has none, it says that unlocking and saving take longer and what to do.

A screen reader now names each revision in an item's History by when it was current and its title, rather than by an internal type name.

`keypaste approve`'s credential prompt now names the agent with its bridge's `--client-label` in brackets, as its run prompt and the app's prompt do, so you can tell which configured connection is asking.

`keypaste mcp` now withdraws a request still waiting for your answer when its client closes the bridge's input, as when the client cancels it, so the prompt comes down rather than staying up until it times out; it also stops waiting for the app or `keypaste approve` after 70 seconds, 125 for a credential request, and it never sends a credential request a second time after losing the reply, so you are not asked twice about one you already answered.

A request for more access or a terminal's edit that Reload took off the screen no longer holds the next one back for a minute, as one nobody answered does: it can be asked again at once, as after a lock.

A change to an agent's settings is now saved only in the unlock it was asked in, never in the vault unlocked after a lock, and a lock or Reload just as its confirmation is about to appear keeps the window from appearing.

Locking the app with Lock, `Ctrl/Cmd+L`, the tray or menu bar or `keypaste lock`, or quitting it with a vault open, no longer leaves its window unresponsive while keypaste finishes answering agents. A change a terminal asked the app to save that is still waiting behind another save when the vault locks is now refused as locked and writes nothing, rather than holding up the lock.

The unlock screen's line naming the program that holds a vault, such as `keypaste approve`, now goes within a few seconds of that program letting the vault go, without anything typed or pressed.

The notice that an agent asked for a vault while the app was locked now opens at the top-right of the screen, where it doesn't cover the unlock form.
The tag box on an item and in New item now suggests the vault's project tags as you type, such as `env:billing:prod`, leaving out the ones the item already has. Choosing one only fills the box, and on an item Add tag still says what a project tag reaches before it writes anything.

An item's preview in the app now shows its expiry, set in KeePassXC, beside Created, and reads Expired in red once it has passed, so you see why a run refuses it before you start one.

A value wrapped whole in `\{` and `\}`, KeePassXC's escape for text shaped like a placeholder, now leaves keypaste as KeePassXC 2.7.11 gives it: `\{PASSWORD\}` becomes `{PASSWORD}` with nothing filled in, where keypaste passed the backslashes on or, for one such as `\{S:API_KEY\}`, refused the value.
Settings › Recommendations now checks the vault on a background thread after each unlock and save, rather than on the window's own, and updates its list and the count beside Settings when the check finishes.

After Import .env on the Projects screen, the app now offers to delete the file, as `keypaste env pull` does, saying that deleting does not overwrite the disk blocks it used and, for a file inside a git repository, does not remove it from the repository's history. The file stays unless you press Delete, and a file that changed after keypaste read it is kept.

When no agent has received an item or is asking for it, the item's Agent access card now names the connected agents that can see it, such as "claude-code can see it · nothing released", rather than None active.
Saving Settings in the app, choosing a vault with `keypaste use`, and saving a project's directory and command now keep what a newer version of keypaste wrote into `app.toml` and `projects.json`, rather than dropping every key, section or project mapping this version does not read.

keypaste now opens and saves a vault encrypted with Twofish, as KeePassXC can make one, keeping Twofish when it saves; before, such a vault did not open at all. keypaste still makes new vaults with AES-256 and never changes a vault's cipher. The Twofish code is BouncyCastle's, vendored and pinned as [third_party/KeePassLib/bouncycastle-twofish/UPSTREAM.md](third_party/KeePassLib/bouncycastle-twofish/UPSTREAM.md) records.
Unlocking a vault and saving it in the app are faster on Windows and macOS, by about 2.3 times on the test runners: the app now derives the vault's key with the Argon2 reference library, which it carries as `argon2.dll` or `libargon2.1.dylib` beside its binary, rather than with slower .NET code. `keypaste` carries the same file and derives with it too; keep the file beside `keypaste` when you move it out of the archive, since without it the key is the same and takes longer. Linux uses the system's libargon2 as before.

Tagging an item into a project, in the app or with `keypaste env tag`, now names each of its variables that holds a KeePass placeholder such as `{PASSWORD}`, with the placeholder, before anything is written, because that variable carries the item's own field to whoever gets it.

In the app's History, the caption under Restore this now says a restore drops the attachments, custom fields and custom data added since that revision. When the revision's project tags differ from the item's, Restore this first says which environments the item leaves and joins, as adding a project tag does, and restores only when you confirm.

`keypaste env export --dotenv` now refuses an environment holding an expired item, naming it and writing nothing, as `keypaste run` does.

The run command the Projects screen copies now carries `--session`, so pasting it in a terminal asks the app for the variables rather than for the master password, and nothing starts while the app is locked.
Trash in the app now has Empty Trash, which erases everything in the vault's recycle bin, with its history, once you confirm a second time; the confirmation says how many items go, and the button is greyed out while Trash is empty. The `keypaste` CLI has no command for it.

When restoring an item from Trash finds another item with its name, the app now offers Restore as `<title> (restored)`, or `(restored 2)` and onwards when that is taken too, which puts the item back with its history under that title. Nothing changes until you choose it, and the other item keeps its name.

The import dialog's password field now takes `Ctrl/Cmd+V` too, as the master-password fields do: one trailing line break is dropped and anything a keyboard can't type is refused with a message.
When `keypaste approve` or a command such as `keypaste get` cannot open a vault the app last opened with a YubiKey, it now says that such a vault opens only in the desktop app, and that `keypaste run --session` and edits such as `keypaste set` reach it there while the app holds it, rather than only that the master password is wrong.

Search now also finds an item by any part of one of its own tags, so `prod` finds an item tagged `env:billing:prod`, in the app's search, which names the tag beside the item, and in `keypaste search`, which names the tag it matched on the item's line and in `--json`.

`keypaste field mv <item> <name> <new-name>` renames a custom field, keeping its value and its protection, and the old name stays in the item's history. It refuses a name the item already has in any case, a standard name, KeePassXC's own attributes and the fields a TOTP is read from, and is refused while the app or `keypaste approve` holds the vault, naming the holder.

In the app, Rename on a custom field's row does the same. For a field a project reads as a variable, or one the item's own `{S:…}` names, it first lists the environments that stop giving the variable, the `kp://` references and the fields the rename leaves naming nothing, and renames only when you press Rename again.

Duplicate in an item's ⋯ menu makes a copy beside it, titled `<title> (copy)`, with its fields and attachments but none of its history, and selects it. The copy leaves out the item's project tags, because a project takes one item for each variable, and the app says which tags it left out.

Items' list now shows each item's username and web address beside its title, as KeePassXC's table does. A password, a note or a custom field's value is never a column.

An item in a project now shows an Environments card in its preview, listing each environment its tags put it in and saying approval required where no agent gets the item without your answer.

History in the app now compares a revision's custom fields, each marked protected or not, and its tags with the item's own, and never shows a field's value.

When another program saves the vault while a change of yours is unsaved, the notice now names the items that change touched, never a value, so you know what Reload discards.
You can now paste a master password with `Ctrl/Cmd+V` on the unlock screen, the create and restore forms and in Settings' password change, so a password kept in another manager needs no retyping. One trailing line break is dropped and anything a keyboard can't type is refused with a message, as in the other secret fields. keypaste doesn't clear a master password you copied, so copy something else afterwards.

When another program such as KeePassXC or a sync tool saves the open vault, the app now says so with Reload almost at once rather than up to five seconds later, by watching the vault's folder; where the folder can't be watched it still checks every five seconds.

When an agent's request finds the app's audit log won't open, the Agents screen now says that keypaste refuses every agent request until it does, with the reason, and the tooltip on the sidebar's Agents row says Refusing agents. Fixing the log file clears both at the next request; unlocking alone still creates no log.

While the app refuses every agent request because its audit log won't open, the dot on the sidebar's Agents row is now red instead of green.

Reload in the app now also withdraws every agent request still waiting for your answer, as locking does, so pressing Allow on a prompt from before the reload releases nothing from what the reload read in, and the agent can ask again.

The prompts for an agent's run and for `keypaste run --session` now show the environment on a row of its own beneath the heading, with its whole name, so a long one is never cut short.

On an agent's settings panel, a choice made from the keyboard keeps the keyboard on its chip once the panel shows the change, or on the first chip of its group when that choice is no longer offered, so Tab and Space carry on from where you were.

A toast in the app no longer blocks what it covers: a click where it is drawn reaches the button under it. The clipboard's toast still takes a press on its Clear now.

The app's idle warning now counts down: "Locking in 30 seconds." drops by one each second until the lock, any key, click or pointer move still takes it away, and the name it gives a screen reader is its first line, set once per warning rather than every second.
Settings › Recommendations now calls a password weak when it is one of the 10,000 most common passwords, or made of them, however long it is, checked against a list built into keypaste with no network request. Each password it lists has Open item, which shows that item selected in Items, even after you renamed it. Custom fields are still not rated, since they mostly hold API keys a password-strength estimate misjudges.

`keypaste get <item> totp` gives an item's current TOTP code, on the clipboard with the usual clearing countdown or printed with `--reveal`, and never its seed; `keypaste show` lists `totp` for such an item without a value and says how to get the code. A TOTP code you hold on screen in the app now changes to the next code when its period ends, rather than showing the old one until you let go.

keypaste now reads the TOTP of an item KeePassXC set up in its older way, a `TOTP Seed` with `TOTP Settings` such as `30;6` or `30;S` for Steam, and of one holding KeeOTP's `key=…` form, in the order KeePassXC reads them, and still writes none of them. An `otp` link is now read exactly as KeePassXC reads it, so a parameter such as `Digits` in another case is ignored as KeePassXC ignores it; where KeePassXC would compute a code from a link keypaste cannot read as written, such as Steam without `digits=5`, keypaste says which field to correct rather than showing a different code.

Each value on the app's Projects screen now has a Reveal button beside Copy, and a new scoped token has one beside it, so holding Space or Enter on the button shows the value until you let go, as the Items pane's Reveal already did.
Settings › Advanced is now a screen of its own. One Advanced row on Settings opens it, and it leads to the activity log, share links, scoped tokens and diagnostics; Back on each of those returns to Advanced, and Back on Advanced to Settings.
The app can now make a keyfile for you: Create a key file on the create form, and Create keyfile… in Settings when changing a vault's keyfile, write a new KeePass XML keyfile where you choose, never over a file already there, and remind you to keep a copy somewhere other than this computer, saying so too when you saved it in the vault's folder. KeePassXC opens a vault protected by it. The `keypaste` CLI still makes no keyfile.

The app's create form can now protect a new vault with a YubiKey as well as its master password: Add a YubiKey chooses the slot, Create vault asks the key once, and a key that is missing, has no such slot or is not touched in time is named with no vault written ([Creating a vault](docs/desktop.md#creating-a-vault)).

On macOS, keypaste's menu bar icon is now a monochrome image that follows the menu bar's light or dark look, and the Dock icon shows only while the window is open: closing the window into the menu bar takes it away, and Open keypaste, or a Dock click while it shows, brings the window back. Open keypaste at login now reads as off while macOS lists keypaste's login agent as disabled, as `launchctl print-disabled` shows, and turning it on in Settings enables the agent again.

Uninstalling keypaste on Windows now also removes Open keypaste at login, so Windows no longer tries to start an app that is gone; upgrading to a newer version keeps it on.

With no recent vault, the app's first screen now also lists the databases a portable KeePassXC opened, while that KeePassXC is running: keypaste finds it through the running program's own folder and reads its `config\keepassxc_local.ini`, never searching your disks and never writing the file.

An item with a TOTP now shows its code in the app, masked until you show it, with the seconds until the next code beside it, and Copy puts the code on the clipboard with the usual clearing countdown. An agent can ask for an item's current code with `request_credential` and `field` `totp`, which `list_entry_names` offers for items that have one, and the log records a `totp` release. No agent, `kp://` reference or share is ever given the seed.

`keypaste` on its own in a terminal now shows where things stand: its version, the vault it uses and what chose it, whether the keypaste app or `keypaste approve` holds it unlocked, which AI tools are connected, and one next step, such as `keypaste setup` or opening the app. It asks for no password, starts nothing and changes nothing. In a script or a pipe, `keypaste` alone still prints the help on stderr and exits 1.
`keypaste setup --link` prints a link for Cursor and one for VS Code that has the tool add keypaste itself, holding the same command and flags `setup` would write to its file, and changes nothing. `keypaste setup` also prints a tool's link when it cannot write that tool's file, and the app's Connect pane for Cursor and VS Code shows the link beside its plan, with Open in Cursor or Open in VS Code and Copy link. A link names the paths `setup` would write, your vault's among them, but never a value.

`keypaste agent` is now `keypaste approve`, and `keypaste mcp policy` is now `keypaste clients`, each with the same options; `keypaste mcp serve` and `keypaste mcp setup` are gone in favour of `keypaste approve` and `keypaste setup`, and `keypaste get --show` in favour of `--reveal`. An old spelling runs nothing: it exits 1 with one line naming its replacement, so a script that uses one needs updating. `keypaste mcp` is now only the bridge your AI tools start. A change made through `keypaste clients` is recorded in the log under that name, and earlier lines keep `keypaste mcp policy`.

`keypaste doctor` checks, reading only, that the copies of keypaste are one version, the chosen vault is a KeePass database it can read, each AI tool's registration starts keypaste and survives an upgrade, the app or `keypaste approve` answers for the vault, keypaste's settings files read cleanly and `keypaste` is on PATH, and gives a fix for each problem. It opens no vault, asks for no password, changes nothing and starts no AI tool: it runs only the `keypaste` each tool names, with `--version` and `mcp --help`, and the one on PATH with `--version`. It exits 7 when something needs fixing, and `--json` gives one object per finding.
A new guide, [Running agents safely](docs/safe-agents.md), says how to set Claude Code, Codex and Cursor on macOS, Linux and Windows so the commands their agent runs cannot write `~/.keypaste`, the tool's own MCP configuration, the vault or the `keypaste` the tool starts, while the bridge keeps the access it needs, and what each tool's documentation leaves unsaid and keypaste still cannot stop.
Settings › Recommendations now also lists an item whose password is weak or used on another item, and an item whose expiry date has passed, checked on this machine when you unlock and after each save, with no network request. Each row names the item and the problem, never the password, and Dismiss remembers your choice on this machine; an item you excluded from KeePassXC's reports is not listed.

When an agent asks while the desktop app is open but locked, the app now shows one notice naming the vault, without taking the keyboard: Close dismisses it, and Open keypaste, which answers after a second, puts that vault on the unlock screen. The request is still refused, and the agent is told the app is open but locked and to ask you to unlock it. The app listens for the vault on its unlock screen and for the chosen vault, including one chosen with `keypaste use` while it is locked, and shows one notice per lock. An approver name starting `keypaste-locked-` is now refused.

A value can now carry its own item's fields through KeePass placeholders: `{TITLE}`, `{USERNAME}`, `{PASSWORD}`, `{URL}`, `{NOTES}` and `{S:<field>}`, in any case, fill in from that item wherever the value leaves keypaste, so `DATABASE_URL=postgres://{USERNAME}:{PASSWORD}@db` needs no copy of the password. That covers a credential an agent receives, `keypaste run` in every form and the MCP `run` tool, tokens, `kp://` lines, `get`, `share`, `env export --dotenv`, and the app's copy buttons and its opening of a web address; `show --reveal`, the app's reveal and its edit forms still show the value as stored. `{S:<field>}` reads only a field that can leave by name. A value is refused whole, naming the placeholder and never a value, when it holds any other placeholder such as `{REF:…}` or `{TOTP}`, names a field keypaste never releases or one the item lacks, leads back to itself or nests more than 10 deep; an agent asking for such a value is told so, and that field cools down for a minute. The MCP `run` tool also scrubs each filled-in part from a command's output, and a terminal edit's prompt names any placeholder its value plants.

`keypaste search <text>` finds the items whose title, group, username or URL holds the text and lists each by path, saying when it matched in the username or URL but never printing either; passwords, notes and custom fields are not searched. `keypaste show <item>` lists an item's tags and fields, each custom field with its protection, and masks every value, the username and URL included, until you add `--reveal`. Both take `--json`.

The app, `keypaste`'s help and messages, the terminal's approval prompts and what agents are told now say item, environment, what an agent can see, KeePass database, agent and AI tool where they said entry, profile, exposure, KDBX and client, say while the app or the vault is unlocked where they said session, and no longer mention stdio. A credential prompt's rows read `agent` and `item`, and `keypaste log`'s table heads its columns the same way while its rows keep the words the log records. The app's prompt for an agent's run names the environment before the directory, so a long directory no longer hides it. Commands, flags, file names, MCP tool and argument names, `--json` keys and audit records keep their spellings.

The app's Agents screen now lists the AI tools found on this computer, looked for each time it opens: a tool whose settings hold keypaste says Connected, and any other has one Connect, which shows exactly what it will change and changes it only when you press Run it. Every agent that asked in the last 30 days or has settings has its own row, with its settings under Settings on that row, and Every other agent comes last; a connected tool's Connect again and Disconnect are there too. Connect no longer asks for a label or what the agent can see, which its settings now decide; `keypaste setup --label` and `--expose` keep both. A request waiting for you is listed without its reason, and Show the prompt brings its window forward with Deny focused and its Allow buttons held back for a second; it is still answered only in that window. The sidebar counts a settings change waiting for your confirmation.

The run command the app copies now quotes a project's name for the platform's shells, and on Windows a project whose name holds `$`, a backtick, `!`, `%` or a double quote gets no command to copy, the screen saying why. `keypaste run` also takes its project as `--project <name>`, which accepts a name starting with `-`, and `run --session` and `--token` now carry a set of up to 8 MiB, its History line naming up to about a thousand items; once such a line passes 16 KiB, an earlier keypaste reports the log's chain as broken and refuses to add to it until a newer one writes the next line. `keypaste run --token` refuses a set whose items one History line cannot name before releasing anything, says so, and History records the refusal.

Each agent now has settings, on its card in the app's Agents screen and through `keypaste clients`. `policy.toml` is no longer read, and `keypaste policy` and `keypaste agent --policy` are gone. `keypaste setup` and Connect now register every bridge with `run` offered and every item in reach, and each agent's settings narrow that: a new agent still sees every project's variables, gets values you allow and runs nothing, and an `--expose` on a bridge only narrows what its settings allow.

`keypaste log` and the app's History now hold one line for every agent request the app or `keypaste approve` answers. The holder writes it in its own log before replying, so a request is recorded even when a tool's configuration points the bridge's `--audit-log` elsewhere, when a program talks to the holder directly, when an agent gives up while you are asked, and when a `run --session` or token request is refused before it is considered. The bridge records only a call that nothing answered or that it refused itself. `keypaste approve` now refuses to start, before asking for the master password, when it cannot open its log. While the app cannot open its log, it refuses every agent request without asking you.

`keypaste setup` and the app's Connect now also connect Gemini CLI and Devin through their own commands, and connect VS Code, Cursor and, on macOS and Windows, Claude Desktop by changing only keypaste's entry in the tool's configuration file, where Cursor and Claude Desktop used to get a block to paste. Before its first change to such a file keypaste keeps the original beside it as `<file>.keypaste-backup`, and it leaves alone a file it cannot read safely. One question, or `--yes`, covers a whole `setup` run, and without a terminal nothing changes unless you pass `--yes`. Removing first reads each tool's configuration and reports a tool without keypaste as not connected, and `setup` exits 3 when it finds no tool and 6 when every tool it found refused. A tool's command is found only on `PATH`, never in the folder you run `setup` from, and on Windows a tool installed with pnpm or yarn is refused. Under a `KEYPASTE_HOME` other than `~/.keypaste`, each registration also names the vault, audit log and approver. From an AppImage, tools start keypaste through `~/.local/bin/keypaste`, which setup creates when it is missing and a newer image re-points when it starts.

`keypaste lock` no longer reports that the app or `keypaste approve` holding the vault did not lock when it had: the holder now answers once it has locked, and that answer is the confirmation.

A new terminal now runs the `keypaste` a desktop install carries. The Windows MSI adds its folder to your user PATH and removes it on uninstall. On Linux and macOS, Settings › keypaste in a terminal links it at `~/.local/bin/keypaste` or `/usr/local/bin/keypaste`, where macOS asks for an administrator's password, and on Linux each start of a newer app moves the link to it. A file keypaste did not write there is replaced only after you confirm, and kept beside it as `keypaste.keypaste-backup`. Started with `cli`, the Linux AppImage runs the CLI it carries.

An agent request that arrives while its client is still introducing itself is now prompted for and logged under the name the client gave, not as "an unnamed client".

A save that fails partway, as on a full disk, is now reported and leaves the vault as it was; before, keypaste could report it saved and replace the vault with a truncated file. A save is now on disk before it replaces the vault. After you refuse a run, an agent asking again with one variable more or fewer, or asking for one of its fields alone, is refused for the minute too, as is a run reaching a field you just refused.

A crash while the app saves project mappings or dismissed recommendations no longer leaves a torn file, and a vault `keypaste import` adds while the unlock screen is open is no longer dropped from Recent.

`keypaste add` and `set` now refuse the entry titles the app refuses, `env pull` refuses a file over its size limit before reading it. A remembered vault path `recent.toml` or `app.toml` cannot hold is now left out instead of making the whole file unreadable, and the app refuses to export a profile with no variables, as the CLI does.

When you refuse a request, the same field, or the same secrets for a run, is now refused for a minute whichever agent or connection asks, so an agent cannot reconnect to ask you again. Each `keypaste run --session` release, and each refusal of a valid request, now appears in `keypaste log`, and a run is refused if its line cannot be written.

On macOS and Linux a save now replaces the vault in one step, so a crash or power loss while saving can no longer leave nothing at the vault's path. keypaste also notices another program's save that lands while a vault is being opened or just after keypaste saves it, instead of quietly writing over it on its next save.

Upgrade the bridge and `keypaste approve` together: they must be the same version. Approval prompts answer `d`, `o` or `h` instead of `y` or `n`. `env export` now writes `kp://` references by default and values only with `--dotenv`. `rm` moves entries to the vault's recycle bin, which saves the vault as KDBX 4.1; KeePass 2.48 and KeePassXC 2.7 or later open it. The desktop entries below ship with the first public desktop release, which is published together with this version ([RELEASE](docs/RELEASE.md)). Each entry that names a step links its record, which holds the full account.

An MCP bridge started without `--expose` now reaches the project variables of entries tagged into a project, wherever they sit, and not an untagged entry under `env/`; `--expose` and policy rules take `tag:env:<project>` and `tag:env:<project>:<environment>`, which reach only those variables, never a password. `list_entry_names` names each entry's fields and project tags, and a bridge configured for the old default needs `--expose 'env/**'` to keep it.

Settings › Recommendations now also lists a project tag another app dropped while saving an edit, such as a phone app that does not keep tags taking an entry out of `env:billing:prod`, and not one you removed on its own. Restore tag names what the tag puts back before writing it, and Dismiss remembers your choice on this machine.

The MCP bridge is now part of the `keypaste` binary: `keypaste mcp` starts it, `keypaste mcp help`, `-h` and `--help` print its one help, and `keypaste-mcp` is gone from the package. MCP client configurations that named `keypaste-mcp` need updating to `keypaste` with `["mcp"]` as arguments. `keypaste setup` registers the `keypaste` that runs it, so its `--server-path` is gone.

The desktop's Env profiles screen is now Projects, titled by its project and speaking of environments: each environment lists the entries tagged into it, Add entry tags another and Remove takes the tag off, each after naming the fields that join or leave, and every value shows the entry it lives on and the other environments that entry serves. Replacing or removing a key names every environment that reads its entry, and a tag that puts its entry in no project, such as `env:billing:Prod`, is listed.

keypaste no longer reads the `env/<project>` layout of 0.3, one entry per variable: such an entry stays an ordinary entry you can open, copy and request by its path, and only an `env:<project>` or `env:<project>:<environment>` tag puts an entry's fields in a project. A group named `prod` no longer makes its entries ask every time; an `env:<project>:prod` tag does. `keypaste import` copies an `env` group like any other, and `keypaste log verify` reports a line from before the hash chain as one keypaste did not write.

`keypaste env set`, `env pull` and the app's Env profiles now keep a new key as a protected field, on the entry you name with `--entry`, or else on the project's entry `env/<project>/.env` (`.env.<profile>` for another profile), created tagged on first use; a key already in the vault is updated where it is, and `env rm` leaves a field's value in its entry's history. A new key is named with capitals, digits and `_`, as a project's variable fields are. `env tag`, `env untag` and the entry pane's tag chips now say which environment and fields a project tag reaches and ask first, and without a terminal `env tag` and `env untag` need `--yes`.

When another program saves the vault the desktop has open, such as KeePassXC or a sync from your phone, the app now says so within five seconds, and Reload loads the file without asking for your password again. Agents are refused until you reload, then stay connected and are asked again. An edit the app could not save because of the other save is named in the notice and discarded by Reload.

An agent can now ask for one custom field of an entry it may see, such as `OPENAI_API_KEY`: the prompt names the field. The same field can be named in `kp:///<group>/<title>#OPENAI_API_KEY` for `keypaste run --env-file` and the `run` tool, in `policy.toml`'s `fields` and in `keypaste share --field`. Only a field named like an environment variable leaves; any other, such as `Recovery codes` or `otp`, is refused before anyone is asked or anything is read.

keypaste has a new brand: an icon "k." and a wordmark "keypaste." in Hepta Slab with an amber dot, amber on ink, Instrument Sans and Fragment Mono. The desktop app is rebuilt on it, with restyled screens, a new lock screen and restyled prompt windows, and keypaste.com and the README use it too.

Closing the desktop app's window on Windows or macOS now locks it and leaves it in the tray or menu bar, whose icon offers Open, Lock and Quit; on Linux that is a choice in Settings › Startup. Settings › Startup can also open keypaste at login, locked, and with no window while it stays in the tray.

Opening keypaste while it is already running, from the Start menu, a shortcut or a launcher, now shows the running app's window instead of starting a second copy with its own tray icon, and a start at login while it runs does nothing. One app runs for each user and `KEYPASTE_HOME`.

When KeePassXC merges a vault with another copy, it no longer drops a value keypaste saved in the same second as the save before it. Each save of an entry now takes a later second than the version it replaced, so a burst of saves can be stamped a few seconds ahead of the clock.

Agents and the CLI now use the vault you chose when nothing names one: the app chooses the first vault you create or unlock and says so, Settings › Agents and the CLI changes it, and `keypaste use <path>` does the same from a terminal. `--vault` and `KEYPASTE_VAULT` still win, `keypaste setup` and the app's Connect no longer write `--vault` for the chosen vault, and an existing client entry keeps the vault it names. With a vault chosen and none named, `keypaste import <file>` copies into it; `--in-place` keeps the file where it is.

A project's variables are now the env-named fields of entries tagged `env:<project>` or `env:<project>:<environment>`: `keypaste run` in every form, `env ls`, `env export`, `env diff` and the app's Env profiles use them, and each run prompt names the entry every value comes from. A set is refused whole, naming the entries, when a key is on two entries, two keys differ only in case, an entry has expired, a custom field is named like a standard one such as `PASSWORD`, or a value holds a KeePass placeholder keypaste does not fill in. A set holding any entry tagged into a protected environment is asked about every time with Allow once only, needs a token that allows prod, and cannot go into a token bundle.

`keypaste access` and `import` are now refused while the desktop app or `keypaste approve` holds the vault, before asking for a password, as `token` and `share` already were. The message names what holds it and says to make the change there or run `keypaste lock`. `add`, `set`, `rm`, `rotate`, `field rm`, `env set`, `env rm`, `env pull`, `env tag` and `env untag` instead send their change to whatever holds the vault, which asks you, in the app's prompt window or at `keypaste approve`'s terminal, and saves it once you allow it. They ask for no master password, and the prompt names the item and what changes, never a value. Piped, they read only their values: a script that pipes the master password first is refused with nothing sent.

A secret the desktop copies now also asks macOS pasteboard managers such as Maccy, and KDE's Klipper, not to keep it, as it already asked Windows' Clipboard History; a copied run command is left for them to keep.

Scoped tokens and Diagnostics moved to Settings › Advanced, beside the activity log and share links. A client's policy is now chosen from its card's ⋯ menu on Agents, and History shows its records without Verify chain, which is on the activity log.

The wordmark and the icon are a lighter cut: the wordmark in Hepta Slab at weight 500 and the icon at 580, each with a square dot sized from its letters, in the app, its icons, keypaste.com and the README.

New item now starts from a template, Login, API key, Database, Server or Secure note, takes tags and notes; an API key is kept as a protected field named as a project reads it, and a database's or server's host as a plain `Host` field. The item is written whole, with no history item.

An item's URL is now a link that opens in your browser when it is a web address, with its own Copy; any other scheme, such as `javascript:` or `file:`, is shown as text and never opened. The item's `kp://` reference and KDBX identifier moved into its ⋯ menu, and the Agent access card shows only for items agents can see.

The first time you open the desktop, it lists the databases KeePassXC last opened on this machine, the one it had in front first, beside Open another file… and Create a new vault…, and choosing one takes you to its unlock. keypaste reads KeePassXC's list of recent databases and never writes KeePassXC's files. The lock screen no longer talks about agents, and Unlock with a YubiKey too is under More options unless the vault last opened with a key.

Screen readers now announce the desktop's icon-and-text buttons by their labels, the three Copy buttons by what they copy, and item rows by their titles, instead of by control type names.

A SIGTERM that reaches `keypaste run` while it is starting your command, such as `docker stop` or `timeout` right after launch, now reaches the command, or stops it from starting with 128 plus the signal's number and a line saying so. keypaste used to die of it and could leave the command running without it, most often on macOS.

The desktop follows your system's light or dark setting unless Settings chooses one. Item titles are set in Instrument Sans, status text is darker and readable on the light palette, and every screen in both palettes keeps amber for its one main action or live signal. The icon and wordmark replace the monogram in the app, its icons, keypaste.com and the README, and `keypaste --help` opens with what keypaste is.

Amber now marks one thing on a screen, its main action or something live such as a waiting request: selected rows and icons, links, countdown bars and an entry's "in use" dot are drawn in the ordinary colours.

The desktop has four places: Items, with each project's row beneath it, Agents, Trash and Settings, on `Ctrl/Cmd+1` to `4`. History moved under Agents, and the whole activity log and your share links under Settings › Advanced; Share… is in an item's ⋯ menu, New project, Import .env and Import .kdbx in Items' "+" (and Import under File on macOS), and the titlebar's search is the only one and says where it searches. The MCP server card is gone: the Agents row shows a count and a dot.

The desktop now looks for keys left in entry notes, such as `STRIPE_SECRET_KEY=…` or a GitHub token on a line of its own, when you unlock and after each save. Settings › Recommendations lists each by entry and key, never the value, with a quiet count on Settings; Move to a field makes each value a protected field and takes its line out of the notes in one revision, and Dismiss remembers your choice on this machine.

The desktop's entry pane now shows an entry's custom fields by name, each value masked until you hold it, plain ones too, and copied with the same clear as a password. Add field, Replace, the shield and Remove add a field (protected unless you switch it off), change a value, switch protection and remove one, each as one revision; KeePassXC's own attributes such as `otp` can be held and copied but not changed. Tags are chips you can add and remove, and a project tag shows its environment and whether it is protected.

An entry's own KeePass tag now puts it in a project: `env:<project>` in its dev environment, `env:<project>:<environment>` in another. `keypaste env tag` and `env untag` write and remove the tag, naming the fields that join or leave, and `env ls` lists each project's environments, protected ones marked, and the entries tagged into each. A tag naming a protected environment, such as `env:billing:prod`, makes every agent request for that entry ask and offer Allow once only. Tagged fields do not reach `run` yet.

`keypaste set <entry> --field <name>` sets a custom field on an existing entry, protected unless `--plain`, and several `--field` make one revision. `get --field` copies or prints one, `field ls` names an entry's fields and their protection without a value, and `field rm` removes one, which stays in history. KeePassXC's own attributes such as `otp` are read and never written.

A project holds profiles: `env/<project>` is dev and `env/<project>/<profile>` any other. `-p` picks one in `env` and `run`, `env diff` compares key names across profiles without printing a value, and profiles named `prod` or `production` are protected. `kp://<project>/<profile>/<KEY>` and `kp:///<group>/<title>#<field>` name a value without holding it.

`keypaste env export` now writes a `.env.keypaste` of `kp://` references and no values, safe to commit; `--dotenv` still writes plaintext. `keypaste run --env-file .env.keypaste` resolves every reference or starts nothing.

`keypaste token create` makes a scoped, inject-only token for CI, such as `read:acme-api/staging/*`, printed once and expiring after 30 days by default. `keypaste run --token` injects what its scope covers through the process holding the vault, which audits it, and `token bundle` seals the sets into a file for `run --bundle`. A protected profile needs `--allow-prod` and still asks you live. The Agents screen creates, lists and revokes the same tokens.

`keypaste share` encrypts one field, or an entry's username, password and URL together (`--field login`), on this machine and uploads only ciphertext. The link holds the key, opens 1 to 10 times, expires after 5 minutes to 7 days, can require a passphrase and can be revoked; `share ls` lists your links. Links open at share.keypaste.com, and the service behind them is at api.keypaste.com.

`keypaste import <file.kdbx>` copies another KeePass file into the vault with its fields, attachments and history, leaving its recycle bin behind and never writing the file. `--dry-run` shows the plan and `--in-place` keeps editing the file itself. The desktop has the same as its Import .kdbx dialog.

`keypaste mcp --allow-run` offers agents a `run` tool. After you approve the exact command, directory, variable names and reason, it runs the command with the values in its environment and returns its output with each value replaced; a command the agent can edit can still reveal a value (T-35). Nothing adds `--allow-run` for you.

The desktop app unlocks a vault that also needs a YubiKey, as KeePassXC protects one with HMAC-SHA1 challenge-response, and Settings adds or removes the key after saying what a lost one costs. It shows Touch your YubiKey while the key waits, on unlocking and on every save. It has not yet been tried with a physical key, and the CLI cannot open such a vault (T-37).

`keypaste rotate <entry>` and the entry pane's Rotate replace a password with a generated one, keeping the old value in history and never showing the new one.

`keypaste lock` locks the desktop app or `keypaste approve` holding the vault.

The CLI shows what needs you in amber, what is done in green and what was refused in red, and groups its help into secrets, agents and vault commands. `--json` gives machine-readable output from `ls`, `env ls`, `log`, `token ls`, `share ls` and `clients`. `set` joins `add`. Audit lines now name the vault, the entries used and a run's command.

The desktop's Secrets screen no longer overlaps with an entry open: the search box, New, Rename or move and Delete run across the list and the entry's pane, and the dividers sit between the panes instead of over them. The main window can no longer be made narrower than 960 px, the least width at which the screen fits.

Closing the desktop's main window now ends the session even while an agent's request waits in its prompt window: the request is refused as `vault-locked` and the prompt closes. Before, the prompt kept the app running with the vault unlocked, and approving on it still released the value.

`keypaste run --session <project> -- <command>` now takes the project's variables from the desktop app or `keypaste approve` holding the vault unlocked, and asks for no password. The app shows the project, the variable names, the command and the directory in a prompt window, and `keypaste approve` shows them in its terminal. The command starts only on Allow once or Allow this command for 15 minutes (`o` or `h` in `keypaste approve`). Deny, a lock, the timeout or nothing holding the vault ends the run with a reason and starts nothing.

The desktop's Env profiles screen can now import a `.env` into a project, listing each variable as new, replacing a stored value or unchanged and writing only when you press Import.

`keypaste run` now refuses a project whose set holds an expired entry, as it already refused names that cannot be exported, and names every entry it refuses and why without printing a value. An untitled entry, which used to be skipped, now refuses the set too, and a duplicated name is listed with the others rather than reported alone. An entry in the recycle bin is still left out. The desktop's session can resolve a set the same way, reading the vault as saved and releasing nothing once it locks, ready for launching projects from the app.

The Agents screen can now connect Claude Code or Codex to the vault the desktop has unlocked. It shows the exact commands, with the vault, the label and the exposure, and runs them only when you press Run it. For Cursor and Claude Desktop it shows the block to paste. Check the connection asks once through the bridge the client will start, in the app's own prompt, and Remove takes keypaste out of the client again. The internal desktop packages now include the bridge, and `keypaste setup --dry-run` prints the same commands the app shows, quoting any argument with a space in it.

The Agents screen now lists the request waiting in the desktop's prompt. Below it is this session's audit history, which says when the log is unreadable or edited instead of looking empty.

The desktop now asks about an agent's credential request in its own prompt window, showing the client, its label, the entry, the field and the agent's reason, and releases only when you press Allow once, which works once the window has focus. Deny, closing it, the timeout, locking and the client giving up each refuse. At the app and at `keypaste approve`, a request whose client cancels or whose `keypaste mcp` goes away is now withdrawn at once. The app does not read `policy.toml`.

The desktop and `keypaste approve` now apply every limit on an agent's request themselves: entry and reason length, the field, a lifetime of 1 to 3600 seconds and the exposure. A process that talks to them without the bridge is refused the same way, and an out-of-range lifetime is refused rather than shortened. Agents using the bridge see no difference.

The Agents screen now says what agents meet as the app's session reports it, naming this app's process and session while it serves the vault. When `keypaste approve` already holds the vault, the unlock screen names it as the owner and leaves it running. A desktop app that crashed leaves nothing answering agents; relaunched, it starts locked and serves again once unlocked.

Agents now get the vault as it is saved. A password changed in the desktop is the next value an agent receives, and editing, moving, renaming or deleting an entry, or changing the vault's access, makes the next request for it ask again instead of reusing an earlier approval. When another program saves the vault file, the desktop and `keypaste approve` refuse every agent request as `vault-changed` until you lock and unlock, or restart the agent, and they never write over that save.

Locking is now one step for agents. Every desktop lock, and quitting, denies a request still waiting at the app as `vault-locked` in the audit log; so does stopping `keypaste approve` with Ctrl+C, SIGTERM or by closing its terminal. An agent's requests never keep the app unlocked, and one that arrives after the machine slept past the timeout locks the app and is refused. Values already delivered are not recalled.

The desktop now owns the vault it unlocks. A `keypaste mcp` configured for that vault reaches the app, which answers `list_entry_names` and refuses every credential request until approving in the app exists, and each audit line names the unlocked session that answered. `keypaste approve` on a vault the app holds, or a second app on it, is refused naming the holder before any password is asked for. The bridge now needs `--vault`, and the bridge and the approver must both be this version.

FEATURES now lists which vault workflows work on a vault KeePassXC made, through the CLI and the desktop, what KeePassXC still reads afterwards and what is refused without touching the file. Restoring a history revision makes the entry that revision whole, attachments and custom fields included, as KeePassXC does.

`Ctrl/Cmd+O` on the desktop's unlock screen opens the vault picker, as Browse does.

The desktop entry pane reveals the current password while it is held, and a history revision now has Copy with the same twenty-second clear as every other secret. Masked fields are announced by their purpose to screen readers.

The desktop opens, creates and restores vaults that need a keyfile, and remembers where each vault's keyfile is, as KeePassXC does. Settings changes the master password and adds, replaces or removes a keyfile after asking for the current password. It says that existing backups still open with the old credentials, and the app stays unlocked afterwards.

`keypaste access` changes a vault's master password and attaches, replaces or removes an existing KeePass XML, 32-byte or 64-character hex keyfile. It never creates a keyfile and never removes a password, opens the new bytes with the new credentials before and after replacing the file, and keeps the replaced file as a backup; that copy and every earlier one still open with the old credentials, so delete them if those were exposed. The native-compiled CLI no longer reads an XML keyfile as the hash of the whole file.

Every command that opens a vault takes `--keyfile <path>` or `KEYPASTE_KEYFILE`, opening all four KeePass keyfile forms and a vault a keyfile alone protects. A vault keyed to an arbitrary file is named on stderr each time it opens, because editing that file loses the vault. A missing, empty or unreadable keyfile is refused before the password prompt. `keypaste setup` takes no keyfile, nothing records which keyfile a vault uses, and the desktop cannot open a keyfile vault yet.

The desktop app renames and moves an entry in one write that keeps its identity and history; a refusal writes nothing and says why. The forms state when a rename changes which policy rule or agent exposure applies, and what renaming a project costs `keypaste run`. Search also covers usernames and URLs and never reads a password, a note or a protected field.

Core renames and moves groups and entries, keeping identity, history and data keypaste does not model; renaming the group `env/billing` renames the project. `env` at the root and the recycle bin are reserved names. An organized vault stays KDBX 4.0, and restoring a revision no longer renames the entry back.

The desktop's locked unlock screen restores a backup, opened with the master password it was made under, over a vault that is healthy, damaged or missing, keeping the file it replaces. A restored vault opens with the backup's password. Settings exports an exact encrypted copy to a new file.

A save over an existing vault first copies it into `<vault>.backups` beside it, keeping five, once per unlock and at most every fifteen minutes. A save whose copy cannot be written does not happen, and nothing turns that off. Each copy opens with the master password it was made under and is another offline guessing target; five copies beside the file do not survive losing the disk.

The desktop's Trash screen restores one recycled entry, or erases one behind its own confirmation, and Delete offers an immediate Restore.

`keypaste rm` and the desktop's Delete move an entry to the vault's KDBX recycle bin with its fields and history, unless the vault's recycle bin is switched off; a recycled entry is hidden from listing, `keypaste run` and agents. A vault that has recycled anything is written as KDBX 4.1, which KeePassXC 2.7 and KeePass 2.48 and later read.

Passphrases: `--generate --words N` on `add` and `env set`, the desktop's Generate boxes, and `keypaste generate --words N`, which prints one to stdout and stores nothing. Words come from EFF's long list, pinned by SHA-256; six words, about 78 bits, is the minimum. The separator defaults to `.` and a hyphen is refused, because four list words contain one.

The desktop shows an entry's history and restores a revision; the replaced value stays in history, so a restore can be undone by another.

The desktop stores an existing secret typed or pasted into a masked field. Paste drops one trailing line break and refuses anything a keyboard could not type.

The entry pane shows usernames, URLs and notes with their punctuation and line breaks intact, while still replacing bidi overrides, zero-width characters and other text that can misrepresent itself.

The desktop creates vaults under the same rules as `keypaste init`, whose prompts, messages and exit codes are unchanged.

The release workflow publishes the desktop packages beside the CLI at the same version prefix, with their own manifest and attestation, and refuses a package the release definition does not record as signed, except the Linux AppImage, which publishes unsigned on its build attestation. The macOS disk image it publishes is the notarized, stapled copy of the one the app workflow built for the tag.

## 0.3.0

Upgrade from `v0.2.0` to receive the save and approval-bridge repairs below. Two of them preserve data that `v0.2.0` can lose or refuse to write. Old archives remain available and immutable.

Saves re-read the vault between retries and refuse to overwrite a change made by another program while waiting. The earlier behavior, present since `0.1.0`, could replace that change with an older copy without retaining it in history. Reload the vault after a refusal.

On Windows 11 24H2 and Windows Server 2025, temporary files now use a private process directory. Shared 8.3 temporary-name aliases previously allowed unrelated Keypaste or KeePass saves to exhaust the retry budget, after which the save reported failure without committing. Older Windows builds were unaffected.

The bridge now tries the approver connection before reporting that `keypaste agent` is absent. Previously, worker-pool contention could exhaust the deadline before the first attempt, so a listing on a loaded machine could be told to start an approver that was already running. The connection budget is unchanged.

Saving a vault file that does not exist yet no longer waits behind other saves, and a save sleeping between retries no longer holds the in-process lock that orders them. Only an attempt that can transact takes it. A save that queued behind another save committing in the same process is now refused as changed on disk rather than overwriting it.

Windows saves now retry transient rename collisions. A failed save's stranded `vault.kdbx.tmp` is removed only when it can be opened exclusively.

Releases now publish a manifest and a Sigstore build attestation covering every asset. `gh attestation verify` with the published bundle confirms, without a GitHub account, that an asset was built by this repository's release workflow for its tag; SECURITY.md has the procedure. Attestation authenticates origin; the binaries remain unsigned and builds are not reproducible.

Fixed a race in the KeePassLib KDF registry that could throw or corrupt the engine list when several vaults were created concurrently on first use. KeePassInterop now forces registry initialization from its type initializer. Not reachable from the CLI, agent or desktop, which each open their first vault on a single thread.

In the desktop source, which this release does not publish, restoring the window no longer postpones the idle lock when the pointer has not moved, and input arriving after the idle deadline locks the vault instead of extending it. On Windows a restore delivers a pointer move at the resting cursor, which previously counted as somebody being there.

## 0.5.0-rc.1

Unadvertised candidate built from the source listed under Unreleased. It exists to install the internal, unsigned Windows MSI and Linux AppImage on fresh runners and check that a new terminal runs the `keypaste` they carry. The desktop packages stay workflow artifacts and are not published.

## 0.3.1-rc.2

Unadvertised candidate whose CLI/MCP behavior matches `0.3.0`. It exists to install the internal, unsigned Windows MSI and Linux AppImage on fresh runners and exercise the installed app, and it is the first tag through the Windows signing steps, which sign nothing while signing is not enabled. The desktop packages stay workflow artifacts and are not published.

## 0.3.1-rc.1

Unadvertised candidate whose CLI/MCP behavior matches `0.3.0`. It exists to run the desktop packaging tag path, which now also builds an internal, unsigned Linux AppImage kept as a workflow artifact and not published.

## 0.2.1-rc.3

Unadvertised candidate whose CLI/MCP behavior matches `0.3.0` and `0.2.1-rc.2`. It exists to run the desktop packaging tag path, which now builds an internal, unsigned per-user Windows MSI kept as a workflow artifact and not published.

## 0.2.1-rc.2

Unadvertised candidate whose CLI/MCP behavior matches `0.3.0`. It is the first release published with a manifest and build attestation, and exists to verify them against public bytes before an advertised release relies on them. The `v0.2.1-rc.1` tag published nothing: its release guard stopped before any build.

## 0.2.0

Upgrade from `v0.1.0` to receive the data-preservation and approval repairs below. Old archives remain available and immutable.

This release uses the source verified by `v0.2.0-rc.1`. The unadvertised candidate was downloaded anonymously, checked against recorded asset hashes, and installed on each advertised target to exercise vault creation and environment injection.

MCP requests arriving immediately after initialization now wait for the pending identity handshake. This fixes a macOS race that refused clients which had already sent initialization. Clients that never initialize remain refused.

Download pages now state OS floors and their evidence: glibc 2.35, macOS 13 and Windows 10 1809. Linux x64 is checked on Debian 12 with an Alpine rejection control. The macOS and Windows values are cited .NET 10 floors without a Keypaste installation on those minimum versions; Linux ARM64 has no equivalent container check.

An approved field too large for one response now returns an explicit delivery refusal and audit result while retaining the connection and other grants. The secret is never truncated. Repeated requests use the recorded outcome without prompting again; large values require manual copying.

Large entry listings now fit the response budget and disclose when names were omitted. They expose the same authorized subtree, offer no paging operation, and preserve cached approvals. Concurrent requests on one connection are refused immediately with `BUSY` while an approval is pending, including listing requests. Busy responses describe the possible human wait without identifying the blocking request, and each refusal is audited.

Approval expiry now uses both wall and monotonic clocks, preventing rollback or suspension from extending access. Denial cooldowns also resist clock changes. Previously, moving the wall clock could revive an expired grant or shorten a refusal's cooldown.

Ambiguous entry paths now fail across CLI reads, desktop copy and edits. Group and title identify an entry separately, so slash-containing titles cannot redirect a read or write. `env rm` and `env set` receive the same protection. Duplicate identities are refused without rewriting the vault; listings retain duplicates, and removals with no match return exit 3. `add` permits a distinct identity that creates a path collision, reports that ambiguity and refuses further additions through an already ambiguous path.

`env pull` preserves a source changed during prompting or replaced before deletion. It records path and content, then moves and verifies the imported file during removal. Missing sources no longer report successful deletion. `env export` refuses to overwrite its source vault or any other KeePass vault, including with `--force`; checks resolve symbolic links, junctions and ancestor links.

Approval reasons retain ordinary path separators while hostile markup remains sanitized. Audit records use the resolved entry path instead of opaque handles.

`keypaste setup` configures Claude Code and Codex through their `mcp add` commands and prints configuration for Cursor and Claude Desktop. `--dry-run` previews commands, `--remove` removes only Keypaste, and repeated setup updates the configuration idempotently.

The pre-publication review added regressions for hostile-name rendering, scrubbed approval text and exception-path auditing. Sanitization now covers CLI listings, import refusals and desktop display while preserving exact values for addressing, editing and copying. The prompt marks scrubbed entries or reasons. Vault failures are audited, and an accept failure ends the approver instead of leaving its vault unlocked.

Desktop source changes include accessibility checks for the master-password mask, which exposes only placeholder and length. Paste and a screen-reader name remain missing. Clipboard writes pending at lock, quit or Clear now are cleared when they complete; quitting waits for them, and an unreadable clipboard no longer prevents scheduled clearing. Non-secret run commands remain on the clipboard.

Minimize-lock now uses the normal lock path and responds to setting changes immediately. It was observed on Windows; macOS and Linux still require manual observation. Focus loss and macOS Cmd+H are separate events. Startup now applies stored idle and theme settings before rendering, honors custom timeout values, and preserves unreadable settings files while retaining safe defaults.

First-party binaries now report the Keypaste publisher and copyright explicitly. The bundled KeePassLib carries its upstream attribution. Published `v0.1.0` metadata remains unchanged.

## 0.2.0-rc.1

Unadvertised candidate using the same source as `0.2.0`. Its published URL exercised tag-only behavior, including desktop prerelease versions, release matrices and publication. Its changes are listed under `0.2.0`.

## 0.1.0

The first advertised release uses the same behavior as `0.1.0-rc.1`. The pipeline completed, a public asset was downloaded and checked manually, and install pages moved to this version. The candidate remains at its unadvertised URL.

This version provides a local KDBX4 vault, environment injection without an environment file, and an MCP bridge for human-approved access to one field for a stated lifetime. Calls enter a local hash-chained audit log. Vault and bridge use requires no account or hosted service.

Binaries are unsigned and un-notarized; checksums do not authenticate their publisher. Approval uses the terminal, and the desktop is source-only. Linux requires glibc 2.35; musl is unsupported by these binaries. Intel Macs and Windows ARM64 use source builds. [THREATS.md](THREATS.md) T-21 describes download trust.

## 0.1.0-rc.1

The first published tag exercised the release pipeline at an unadvertised URL.

NativeAOT binaries cover `linux-x64`, `linux-arm64`, `osx-arm64` and `win-x64` without requiring a .NET runtime. The recorded binaries were about 10 MB each and started in a little under half the framework-dependent build's time. Intel macOS has no published target; [runner availability](https://docs.github.com/en/actions/reference/runners/github-hosted-runners) does not replace the project's missing build and verification work.

Release checks run against the binaries being uploaded, covering real-process approval and refusal, MCP pipes, audit tampering, injection, demo transcripts and KeePassXC compatibility on all four targets.

Linux binaries require glibc 2.35 or newer. Linux x64 is checked on Debian 12; ARM64 has no equivalent container check. Alpine and other musl distributions are unsupported. Vault format, approval behavior and audit format were unchanged.
