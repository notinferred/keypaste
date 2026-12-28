# Changelog

What changed in each keypaste release, newest first. Downloads are at `https://dl.keypaste.com/v<version>/`, with checksums and source. [RELEASE](docs/RELEASE.md) lists supported platforms and how to verify a download, and [SECURITY](SECURITY.md#supported-versions) lists which versions are supported and the known defects of older ones.

Each version groups its changes the same way: **Security**, **New**, **Improved**, **Changed**, **Removed** and **Fixed**. Changed and Removed hold what may need you to do something, such as update a script.

## 1.1.0

Released 2026-12-28. You can now set agent access by project, environment or item. This release fixes two problems that could expose one-time code setup keys and login notes.

- **Update keypaste on every computer that uses a vault before you upgrade that vault.** Restart your AI tools.
- If you shared a custom One-time code field or let a tool read it in 1.0.1 or 1.0.2, set the code up again at its site.
- **Check your notes.** Notes that used to show dots can now appear in full and in search.
- Crash reports and website icons are on by default. Offline mode stops keypaste's own internet requests.
- Share links made in the app now open without a passphrase unless you add one.
- Scripts that use `keypaste run`, the terminal hook or sealed folder files need to change.

### Security

- **One-time codes.** In 1.0.1 and 1.0.2 a custom One-time code field could give out its setup key. It now gives the current code by default, whatever the field's name. If you shared the field or a tool could read it, set the code up again at its site. [Security](SECURITY.md#supported-versions) lists the affected versions.
- **Logins saved from the browser.** In 1.0.2 a website could receive a login's notes on a later fill. keypaste now refuses references and placeholders in usernames and passwords sent by the browser, including updates and drafts. Enter these in keypaste itself. A fill follows a reference only by item ID.
- **What leaves the vault.** Field types now apply to agent requests and commands, references, auto-type, sharing, project exports, `get` and `show --reveal`. An agent needs a separate rule to read a private key, passkey or one-time code's setup key. An unknown type counts as Secret. A project [`.env` you ask keypaste to keep](docs/env-file.md) can contain a private key.
- **Changes on another computer.** If another app, device or merge changes a field's type to give agents more, the earlier restriction stays until you confirm the new type on this computer. Security lists guessed fields that your rules let agents read without asking.
- **Attachments and fields.** Always allow now covers only the attachment or field you chose, even when their names overlap. An earlier block still covers both. Activity and the agent's page tell them apart.
- **Sharing one field.** A link made in the app could include more than the field you chose. It now includes only that field. Where a field name also means a group of fields to `keypaste share`, the command asks you to choose in the app.
- **Terminal edits.** With the vault open in the app, a terminal edit asks once. The card tells you what exists and what would change. The terminal learns that only if you allow it. If the item changes identity while you decide, the edit stops.
- **Read-only vaults.** On macOS and Linux a save could replace a file marked read-only. keypaste now respects the file, folder and disk restrictions, including Finder's Locked setting. It skips use counts. To remove a pairing or a rule that requires a save, lock the vault to stop access and make the file writable before changing it.
- **At lock.** keypaste clears the locked vault's item details even when another vault stays open or the window is busy or hidden. It replaces the window's last picture so it doesn't show up again in a preview. Closing an edit, item history or code setup clears the form.
- **Sleep and screen lock.** Open vaults lock on both by default. Settings › Locking and privacy has a switch for each. The system must report the event. Some Linux desktops don't report a screen lock.
- **Revealed values.** A value hides again after a minute by default. The same timer masks secrets in an idle edit. Settings › Locking and privacy lets you choose from 15 seconds to five minutes. You can also set how long a protected copy stays on the clipboard, from 10 seconds to a minute. The default is still 15 seconds.
- **Screen capture on Windows.** On Windows 10 version 2004 or later, Settings › Locking and privacy can ask Windows to exclude keypaste from supported screenshots, recordings and screen sharing. It starts off. The app warns if Windows refuses. Other capture methods can still show revealed values.
- **AI tools.** Opening Agents, Connect or Suggestions finds installed tools without starting them. Setup, Repair and Disconnect can still start the tool you choose.
- **Copying from search.** While suggestions are open, the copy shortcuts use only the highlighted result. If none is highlighted, nothing is copied.

### New

- **[Offline mode](docs/network.md#offline-mode).** Turn it on in Settings › General to stop update checks, crash reports, icon requests, sharing and sign-in in the app and command. It stops requests already under way. Agents and browsers can still reach keypaste on this computer. Turning it off restores your other settings.
- **Website icons.** For sites on screen the app asks icons.notinferred.com for the registered domain alone. It saves icons encrypted for each vault. The library counts requests per website per day without recording who asked. Offline mode stops the requests.
- **[Rules for each place](docs/policy.md).** Choose what agents can see, use, read, add and change. Set Without asking, Asks or Never for a vault, development or production keys, a project, environment, folder or item. The more specific place wins. For the same place the stricter answer wins. You can change the answer for one agent.
- **Connecting a tool.** A named tool needs a connection in each vault. Setup in the app connects it in the vault in view. After `keypaste setup`, choose Connect in Agents for the first vault too. Previously used tools keep their connections. If your other tools get more, Connect shows what they get. The new tool asks each time unless you choose Same as your other tools.
- **Saving access settings.** Two changes made together both stay. After an interrupted save, the next unlock finishes it or keeps the earlier settings. If keypaste ignores a changed rules file, it leaves the file alone and tells you why.
- **Moving a vault.** After a move, rename or copy, keypaste keeps what your rules block. Confirm a move to keep what you allowed too. For a copy, agents ask again.
- **Several values together.** Choose how many an agent can ask for at once, from one to six. Four is still the default. Several always ask on one card that names each. You allow all or none.
- **Answer later.** After 45 seconds you can find an unanswered agent request in Agents under Waiting for you. You can reopen it for an hour from the first request. Locking ends the wait. An approved save or change takes effect at once. The agent asks again to collect a value or start a command. With [`wait: false`](docs/mcp.md#when-the-agent-doesnt-wait) it can keep working meanwhile.
- **One question instead of two.** After setup, Claude Code, Codex, Gemini CLI and Devin can leave approval of `find` and `ask` to keypaste. Review the change in `keypaste setup` or use `--ask-once`. Change it in Agents or undo it with `setup --remove`. Where keypaste already allows access without asking, neither tool will ask.
- **Claude Desktop.** On macOS and Windows the [desktop extension](docs/mcp-setup.md#claude-desktops-extension) connects Claude Desktop to your installed keypaste. Setup warns if you have both an extension and a separate entry.
- **[Field types](docs/desktop.md#field-types).** Private key, Certificate, Passkey, File and Reference join the existing types. Only attachments are files. keypaste suggests a type for a field that has none. Review the guess in the app. You can check a one-time code before saving its setup key.
- **[References](docs/references.md).** Type `@` in a value to choose another item's field. The row names its source. keypaste follows up to ten links, including KeePass references. The stricter rules along the way apply. A request and its log name both fields. A value built from fields of the same item also respects their types.
- **[Projects](docs/desktop.md#projects).** Keys run down the table and environments across it. On a narrow screen switch between environments. Type, generate or link values in the cells. Save applies the changes together, with Undo. The table marks missing, expired, repeated and conflicting values and shows which item supplies a linked value.
- **[A normal `.env`](docs/env-file.md).** Choose a folder and environment and keypaste can keep the file up to date as you save. You can switch environments, take in edits made outside keypaste or put the vault's values back. This starts off. Turning it on puts unencrypted values on disk where programs with access to the folder can read them.
- **File variables.** An attachment named like a variable can give an agent's command a path to its contents while the command runs. keypaste serves it from memory. Linux uses an in-memory file. macOS and Windows use a pipe, which some programs can't read.
- **Values from files.** `keypaste set` and `keypaste project set` take [`--value-file`](docs/cli/README.md#a-value-from-a-file) for text up to 32 KiB, including several lines. The source file stays on disk. `keypaste project import --from-item <item>` reads a `.env` from notes or an attachment. `--link` can reuse a field that holds the value.
- **Suggestions.** At the foot of the sidebar, Suggestions offers quick unlock, browser fill, AI tools and imports. It also points out keys left in notes. Dismiss a suggestion with ×. The extension suggestion can return on the next start.
- **About and Location.** Settings › About shows the build commit, terms, privacy notice and licences offline. Settings › This vault › Location shows the file in Finder or opens its folder on Windows and Linux.
- **[More computers](docs/install.md).** The app and command now come for Intel Macs and Windows 11 on Arm. You can [check the Windows installer's signature](docs/help/install-keypaste.md#check-the-windows-installer) on Arm as well as x64. Linux adds an arm64 AppImage, `.deb` and `.rpm`. Both Linux desktop builds need glibc 2.39 or later. Check the unsigned AppImage's checksum and build attestation. The command alone also comes for x64 Alpine Linux with musl.

**Browser extension 1.1.0** is available for Chrome, Edge and Firefox. Use it with keypaste 1.1.0.

- **Filling a login.** The field icon, fill shortcut or **Fill login** in the browser menu can fill the only match without showing the list. Click in the field to see the list first.
- **Saving.** A new login can save automatically after a successful sign-in or sign-up, with a notice and Undo. You can turn this off. Updates always ask. Paired browsers on this computer share one list of sites where you chose **Never save on this site**. Manage it in Settings › Browser.
- **Email and codes.** A sign-up can keep both username and email. An email-only box can use the login's email. The list in a code field leaves out logins known to have no code. The code icon can disappear when there's no code for the site. [Browser fill](docs/browser-fill.md) explains what the page can learn.
- **Passwords and logins.** Choose a password's length and characters or try a passphrase. Only what you apply or copy enters generator history. If the page doesn't take a fill, you can open the login in keypaste.
- **Opening and unlocking.** Open keypaste can start the app before pairing. After you press Unlock, the extension helps keep typing out of the page while keypaste comes forward. On Windows the unlock card can take the keyboard directly. Enter your master password only in keypaste.

### Improved

- **The window.** Switch vaults, projects and folders in the sidebar. The list and open item sit beside it. As the window narrows, the sidebar folds into icons and the open pane gets more room. The title bar holds Search, New, Lock and the vault file's status. It shows when another program's save came in and when the file can't be read or changed.
- **Opening a vault.** The first screen offers vaults found on this computer, Open, Create and Restore a backup. Opening a vault from outside keypaste takes you to it, asking before discarding a form. Quick unlock and key file choices appear where you unlock. You can cancel while a save waits for a YubiKey.
- **Unlocking for a request.** A card comes up near the menu bar icon on a Mac or at the top right. The main window stays where it is. It handles the unlock itself if you're working there or need to choose a key file or use a YubiKey. A paired browser can ask for Touch ID or Windows Hello at once. An agent waits for you to choose.
- **[Approval cards](docs/approvals.md).** Agents, terminal edits and browser requests share one line of up to twelve requests, three per source including the one on screen. The menu bar or tray icon shows the count. Each card gets 45 seconds from when it first appears. An agent's card you've started answering stays while you finish. Expired terminal and browser cards say nothing was given.
- **Keep typing where I am.** An approval card leaves the keyboard in the app you're using. Answer with a click once the card has been still for a second, or use the Search from any app shortcut. Settings › General › Window changes this. The unlock card accepts a password only after a second without typing.
- **Always allow.** The second step shows who gets what and for how long. Until lock is the default. A strip at the foot of the window lets you review and end that access. Always allow can cover a command or a new key the agent supplies. Replacing a value still needs a fresh answer. A notice tells you if an approval or save couldn't be kept.
- **When you say no.** Denying a missing key ends that request. The agent can ask again after a minute. When an agent cancels a request, its card closes.
- **[Finding items](docs/mcp.md).** An exact field name comes first. Text and site searches return up to five items with reasons and a count of further matches. A project search returns up to 25. An item's identifier survives a move or rename and tells identical titles apart. An agent with an old `k1_` identifier needs to search again.
- **Agent setup.** Agents shows the tool's state, working folder, settings and recent activity. Connect and `keypaste setup` quote commands for the terminal. Disconnect shows the command or settings it will remove before you confirm. A message identifies which copy to update or restart when the versions disagree.
- **Search and lists.** The search field shows the item count and shortcut. Its menu offers recent searches, last used items and saved searches. Search also finds projects, field names, attachment names and visible values. Results say why they matched. Choosing a folder or All items clears the search and filters.
- **The item list.** Press Return on a selected item to copy its password. Accounts on the same website have separate rows. Usernames help tell matching titles apart.
- **Editing an item.** Edit in place. A field that can't be saved says why beside it. Right-click a field or use its ⋯ menu for actions such as Copy name, Edit and Type…. Add a note and Add tag open their rows when needed. A value eight lines or longer shows six lines with Show all. Selecting all or copying the field takes the whole value.
- **Private keys and certificates.** A private key shows its kind and fingerprint. Replace it from the clipboard or a file. Certificates show the subject, issuer, expiry and names. You can replace a certificate or save a copy without a private key. Settings › General sets the expiry warning, 30 days by default.
- **Dates, checkboxes and codes.** Dates follow your regional format. Click a checkbox to change it. A one-time code shows its remaining time beside Copy. Click the row to copy the current code.
- **New items.** Choose another kind from the icon without losing what you typed. Extra values become custom fields. A pasted database connection string stays whole as a Secret alongside the fields keypaste can read from it. Paste several `.env` lines into Add field to review them together.
- **Generator.** Change length or characters beside the preview. More offers passphrases, strength and Avoid look-alikes. Passphrase strength takes account of the words used. The generator remembers your last settings on this computer, with an item's own settings taking precedence. Copy takes the whole generated value even when you selected only part.
- **History.** Open History in the item's ⋯ menu. The current version comes first. Each earlier version names the fields that changed. Choose one to see the old values and restore it. History and Undo depend on the [vault's limits](docs/desktop.md#restore-an-earlier-version). A save can tell you when the previous version didn't fit.
- **Working with several items.** Duplicate, Move to… and Move to Trash act on the selection. Move to… lets you search folders. One Undo reverses a group change. Trash lets you read the fields and check where an item came from before restoring it or deleting it for good.
- **Shortcuts.** Duplicate with `Cmd+D` or `Ctrl+D`. On a Mac, `Option+Cmd+G` opens the generator. Delete on a field, or Backspace on a Mac, asks before removing it. Undo is available when history kept the field.
- **Project changes.** Rename projects and environments in place. Removing an environment shows what will go. Items still used elsewhere stay. An unrecognised project tag has a link to its item. When two items give a key different values, Allow once picks one for that run. Always allow keeps the choice on the agent's page.
- **Import and export.** The import preview counts items by kind and asks how to handle duplicate names. A KeePass import shows where each group goes. An export lists everything needed to open the copy. Changing unlock methods also tells you what still opens the old backups.
- **Security.** Findings are grouped by kind and open individually. Each names its item and offers the relevant action. Shared links shows opens and remaining views. Activity log has one sentence per event, filters and Check history. It follows renamed items, projects and environments while the vault is open.
- **Browser settings.** Paired browsers show when you last used them. Allowed sign-in frames lists the frames you approved, with Stop allowing for each.
- **Sharing.** The sheet names the field or item before you share. A received link shows who sent it once opened. If a link needs a newer keypaste, the app tells you to update before spending a view when it can tell from the link itself.
- **Large saves.** The window stays responsive during a save. Requests can wait up to 45 seconds while keypaste takes in another program's changes. A notice names items the merge couldn't simply combine or explains why it stopped.
- **Settings and notices.** Text size in Settings › General changes the same zoom as the View menu. Longer sheets scroll with their buttons in reach. Copy notices show the countdown and Clear now. Undo and Restore show their shortcut. A refused update says why and leaves Check for updates available.
- **On a Mac.** Settings › General can link the `keypaste` command for your terminal. It also offers a line to copy into your own shell settings. Notification permission waits until there's a notification to show and no request on screen. A request card itself needs no notification permission.
- **Command line.** `keypaste set <item> --attach <file>` can create the item. `project import` names the line it couldn't read and points out variable references it kept as written. Errors separate what happened from what to do next. A key file warning names the command to change it.

### Changed

- **[Open at login](docs/help/install-keypaste.md#open-at-login).** The installed app turns this on by default, including on upgrade. When you log in, the usual window opens locked without taking the keyboard.
- **Turning off Open at login.** Switch it off in Settings › General or your system settings and it stays off through updates. If you turned it off in keypaste 1.0.2, you may need to do so once more.
- **[System requirements](docs/install.md).** Both the app and command require macOS 15 or later on a Mac. On x64 they need the x86-64-v2 instruction set. Building from source needs the .NET 11 SDK pinned in `global.json`.
- **Update together.** The app, command and agent bridge now exchange field types. They can't work with copies from 1.0.2 or earlier. Update each installed copy and restart connected AI tools.
- **One-time vault upgrade.** The app asks before upgrading a vault an earlier keypaste used. Not now leaves it locked and unchanged. The upgrade keeps a backup for four weeks. Show backup takes you to it. Vaults used only by other KeePass apps, imports and changes brought in by a reload or merge are converted without asking. A vault in a newer format asks you to update keypaste.
- **Scripts can upgrade a vault.** A command that opens the vault itself, even `keypaste get`, can upgrade it. It asks in a terminal. Without a terminal, including in CI, it warns and goes ahead. A read-only vault upgrades in memory. A command that needs to save to a read-only vault exits 2. You can still revoke a share link.
- **Notes are visible.** An item's notes and Note fields can now show in the item, history, Trash and search, even if 1.0.2 masked them. Review notes containing passwords or keys. Choose Type… › Starts hidden to hide a note on screen. This doesn't change who can read it. Copying a whole note starts the clipboard countdown.
- **[Agent defaults](docs/policy.md#until-you-set-anything).** Using or reading values now asks by default, including usernames, websites and plain text. Private keys, passkeys and code setup keys start at Never. A project key marked not secret can be read without asking unless a stricter setting applies. Each read is logged.
- **Earlier rules.** On each computer, Block becomes Never at least as widely. Earlier permissions to act without asking don't carry over. Check the upgrade notice and review Agents. Earlier files are kept in `~/.keypaste/agents/old/`. A newer rules format stops requests until you update.
- **[Five tools](docs/mcp.md#the-tools-of-10).** Agents use `find`, `run`, `ask`, `save` and `change`. A retired tool name returns directions and does nothing. An AI tool that had approved the old names may ask again.
- **Commands for agents.** Every named agent is offered `run`. The old `--allow-run` flag has no effect. An explicit block on a tool's commands stays. Commands you never turned on now ask. An unnamed tool can't run commands. For an entire environment, the card and reply name values omitted from the command. An explicitly requested private key is refused. You can approve a command that uses an expired key. The reply names it.
- **`keypaste agents`.** View and edit access in the app. `ls`, `set` and `forget` no longer act. `rm <agent>` disconnects the agent from every vault on this computer, including locked ones. Never rules stay. `start-over` needs approval in the app. It keeps the last three old settings files for that vault.
- **[Project variables](docs/cli/project.md).** A variable normally becomes its own item under `env/<project>/<KEY>`. Existing references keep working. Variables that need one another's fields stay together. An empty former `.env` item goes to Trash, or out of the stage if Trash is off. Review changes from older computers in Projects. keypaste doesn't apply them automatically.
- **Finding variables.** All items omits items keypaste created for project variables. Open the project or search for them. Favorites, tags, saved searches and Security still include them. A login linked to a project stays in All items.
- **Variable types.** Project values start hidden. Mark as not secret applies to a key across its environments. `project set --type` sets a type. A command gets dates as `yyyy-MM-dd`, checkboxes as `true` or `false` and one-time codes as current codes. Use a whole reference for another item's field. `project set` refuses a mixture of text and a field from another item.
- **Custom fields.** Hidden and Multi-line are now Secret and Note. New custom fields start as Secret unless keypaste recognises a non-secret field. In `keypaste set --field`, `--type <type>` replaces `--plain` for new fields. Change the type of an existing field in the app.
- **JSON output.** `show --json` reports each field's `name`, `type` and `release` in place of the old protection flag. Attachments also have `size`. In `get --json`, `field` is now an object. `share open --reveal --json` also uses `type` and `release` in place of `protected`.
- **Item references.** Copy reference adds the item's ID. Versions through 1.0.2 can't read these references. In a hand-written `kp://` item reference, encode a question mark in the title as `%3F` because `?` now starts the ID.
- **[Share links](docs/share-links.md).** In the app anyone with a new link can open it until it expires or runs out of views unless you add a passphrase. Choose Generate one for six words or Type your own… for at least 20 characters. Send it separately. `keypaste share` still makes one by default. Links now carry field types. Versions 1.0.1 and 1.0.2 can still open them.
- **Crash reports.** The desktop app sends reports by default, including after an update. A previous choice to turn them off stays off. Settings › About › Diagnostics lets you view a report and turn off Send crash reports. Sending no longer waits for agreement to the terms.
- **Updates.** Where the app updates itself, automatic checks and downloads stay on by default. Choose Update now to install. To install at quit once an update has been available to this computer for 48 hours, turn on Settings › About › Install updates automatically.
- **Settings that can't be read.** keypaste leaves `app.toml` alone. If it can't read the file at startup, it sends nothing. If the file becomes unreadable later, you can still turn on Offline mode or turn off crash reports and update checks. The app says when a change couldn't be saved.
- **Touch ID and Windows Hello.** Turn these on again for each vault on each computer, in Suggestions or Settings › This vault › Unlock methods. After you enter the master password, the vault waits for the system prompt to end before answering requests.
- **`keypaste unlock-methods`.** This replaces `keypaste access`. The old name works through 1.x with a notice. Change scripts before 2.0.
- **[Activity log](docs/audit-log.md).** New lines include `actor`. A change to an agent's rules names it in `args.agent` instead of `client.label`. `keypaste log` calls the column who. Its JSON adds `actor`, `actor_recorded` and `agent`. Older lines remain untouched.
- **New and Recent.** `Ctrl+N` or `Cmd+N` opens New with Login selected. The password starts empty. File › New item by kind has the full list. Choose the vault before adding the item. The list opens in Recent order, with requested items first, then recently used items, then unused items by name.
- **Saved searches.** Smart groups are now saved searches in the search menu. Save this search opens the conditions and name for review. The list groups by folder or has no groups. Sort by Recent, Name, Kind or Changed.
- **Deleting a folder.** The folder and its subfolders go for good. Their items go to Trash where enabled. Undo restores the folders and items together. Restoring an item later puts it in No folder if the folder is gone.
- **Closing the window.** The first close asks whether to keep running in the menu bar or tray. Vaults can stay unlocked there. Without a tray on Linux, closing quits.
- **[Uninstall](docs/help/uninstall-keypaste.md).** Help › Uninstall keypaste… and an interactive `keypaste uninstall` can now remove keypaste itself and sign this computer out. Settings, agent rules and the activity log go to Trash unless you keep them. Vaults, key files and backups stay. Use `--keep-settings` or `--keep-log` to keep either part. `--yes` leaves the installation and settings folder in place for separate removal. The command exits 9 if only AI tool entries need attention.

### Removed

- **`keypaste run` and the terminal hook.** Scripts calling `keypaste run`, `keypaste hook`, `keypaste stage` or `keypaste project use` will fail. Remove the `keypaste hook init` line from your shell's startup file (`~/.zshrc`, `~/.bashrc`, `~/.config/fish/config.fish` or PowerShell's `$PROFILE`). The agent tool `run` remains.
- **Sealed folder files.** keypaste no longer reads or writes `.env.keypaste` or converts a `.env` to references. Existing files stay on disk. Give each `keypaste project` command except `ls` the project name. To write a plain-text file once, use `keypaste project export <project> --reveal`. To keep one up to date, choose [On this computer](docs/desktop.md#on-this-computer) in the project.
- **Project shortcuts.** Use the project table to create a project. Copy reference is in an item's ⋯ menu. Projects no longer copy a list of references or a run command. Use `keypaste project diff` to see which values match across environments.
- **Earlier import choices.** Use Import, drop a file or paste into the project table. An import can undo changes to values but no longer stores the original `.env` in the vault. Originals kept by 1.0.1 and 1.0.2 expire after seven days. In the app, items from another manager's export go into `imports`. `keypaste import --into` still accepts another folder.
- **Account deletion in the app and command.** To request deletion, email [contact@keypaste.com](mailto:contact@keypaste.com) from the account's address. `keypaste account delete` gives those directions and exits 1. Confirming deletion signs out all computers and stops the account's share links opening. [Security](SECURITY.md#publisher-statement) explains when records are removed.
- **Lock when minimized and Minimize to tray.** Minimizing leaves open vaults unlocked, even if you previously chose to lock them. Press `Cmd+L` or `Ctrl+L` to lock. On Windows and Linux minimizing leaves the window in the taskbar.
- **Light and high-contrast appearances.** The app now uses one dark appearance. It no longer switches to a high-contrast palette. Settings › General › Accessibility still offers Text size.
- **First-run tour and setup steps.** Opening or creating a vault takes you straight to the vault. Set up quick unlock, the terminal and AI tools from Settings, Suggestions or Agents.
- **Sharing options.** Share the whole item or one field. Choosing several fields and naming a recipient are gone. Revoke a link in Security › Shared links. Save an item you receive as a new item in the vault named on the sheet.
- **Agent settings by category.** Settings for places replace the category, username and host switches. In the app, connect one tool at a time. A tool set up without a name needs a named setup before you can give it its own settings.
- **Use once and other save choices.** A missing key you enter for an agent is saved at the place shown. The card no longer offers values under other names. Move or link the value in the app afterwards. Generate on the card makes a password. Use the generator for a passphrase. A card for a value the agent supplies shows its destination and source without displaying the value.
- **Item and generator controls.** Add tags or set a database user's Access after saving. Remove a tag in Edit. To save a search for a tag, search for it with `tag:` and choose Save this search. The generator's extra symbol, exclusion and minimum-count options remain available in `keypaste generate`.

### Fixed

- **Windows updates.** The Windows installer replaces every app file, even when its version number stays the same.
- **Saving and restoring.** keypaste checks that the whole file is in place before reporting success. If another program moves or deletes it, keypaste writes it again with the same permissions, up to twice.
- **A missing vault.** If the file is still missing, keypaste says so and points to any [backups](docs/desktop.md#backups). If a password change fails, keypaste tells you which password to try for each copy.
- **Creating a vault.** If another file appears where you're saving a new vault, keypaste tells you and leaves that file alone.
- **Saving on Linux.** The file now shows when you saved it, so backup and sync tools that use that time can see the change.
- **Unlocking on a full disk.** If the disk holding keypaste's folder is full, keypaste says so and asks you to free some space.
- **Saving over another change.** A save or restore checks the vault file again just before replacing it. If another program put a different file there, keypaste leaves it alone. If it can't read the file, it retries for about two seconds and keeps your changes.
- **Backups.** A recent backup that can't be read or is visibly incomplete no longer stops a fresh backup being made. Cleanup keeps the newest copy that passes those checks.
- **Conflicted copies.** Merging a sync service's copy now accounts for moves, folders, Trash, restores and saved searches. A permanent deletion in one copy could silently discard an edit in the other. The review now names what goes and what stays. A deleted item may come back in Trash.
- **Saved searches from another copy.** A merge keeps searches beyond the limit of 100. Edit or delete them as usual. Adding one waits until there are fewer than 100. Saving preserves newer settings this version can't read. If a merge would lose searches, the copy stays for a newer version.
- **Restore and Undo.** Restoring a revision made by another KeePass app keeps settings and field types the revision omitted. After a merge, Undo for a browser update restores the password that update replaced or says it couldn't.
- **Locking during a save.** A lock stops access immediately. A save already under way has up to ten seconds to finish. A queued change to the same vault is left unsaved. The next unlock tells you what didn't save. Locking another vault leaves your open edit alone.
- **Keeping edits.** Quitting asks before discarding unsaved forms. A failed save brings back what you typed. A failed change from an agent, browser or terminal no longer makes your own save disappear from the open vault. Undoing another change leaves your edit open.
- **Saving text.** Notes with Windows line breaks, values made only of spaces and fields with line breaks from other programs no longer stop later saves. A character the file can't store is identified at the field. Import says where it left one out. Existing titles from another app need to meet the naming rules only when renamed.
- **Long values.** A long address or other single-line value could stop at 512 characters on screen. You can now read and copy the whole value. Pasting several lines into a single-line field gives a warning and leaves the field alone.
- **Long paths on Windows.** Creating, saving, upgrading and restoring a vault work with paths longer than 260 characters, including paths to backups and network folders.
- **Imports.** An import goes to the vault named in the sheet. Import .env… asks which project to use. Changing files refreshes the review even for the same environment. Comments after quoted values are reported.
- **Folders.** Renaming a folder keeps the open item and your edits. Deleting the folder asks before discarding an edit. A folder containing the vault's Trash can't be deleted.
- **Duplicate names.** Two items with the same name no longer stop a request for a missing key or leave a project half renamed. Editing a value that can't be identified still needs you to rename one item.
- **A password piped to `keypaste set`.** A script creating an item with `--username`, `--url` or `--notes` must supply `--password` or `--generate`. This prevents an input meant to unlock the vault becoming the item's password. Check items made by earlier scripts and change any password used in the wrong place.
- **Several lines of input.** `set` and `project set` refuse extra piped lines instead of silently saving the first. A prompt for a value or new master password refuses a multi-line paste it recognises. A slow paste can still be mistaken for one line. Check keys or certificates you piped in earlier versions. Use `--value-file` for several lines. A value or new master password in invalid UTF-8 is refused.
- **Locking from the terminal.** When `keypaste lock` can't reach the app it reports that the vault may still be open and exits 2. Lock it in the app. On Windows an elevated terminal can now lock a normally started app. A normal terminal still can't lock an elevated app.
- **Finding an open app.** Commands distinguish an unreachable app from a closed one. Requests can reach a busy Linux app more reliably. On macOS and Linux a request after a forced quit can wait for the app to reopen and unlock.
- **Clipboard clearing.** The app, `keypaste get` and `keypaste share` check with the system without reading the clipboard. They leave a later copy alone, including a file or image. If the system can't tell, they clear. A failed clear is retried. `get` reports failure and exits 2 if the copy may still be there.
- **Windows clipboard.** If another program keeps the clipboard busy, the app warns and retries even after locking. Quitting waits up to five seconds. A second quit waits with it. A failed cut leaves the text in place.
- **Share links.** If a link is made after you close the sheet, the clipboard stays as it was. You can revoke the link in Shared links. The list reports how many links couldn't be checked. Field names keep their underscores.
- **Browser requests.** A slow reply during unlock no longer ends the request too early. The next part of a sign-in can use a code kept in a custom One-time code field. On a Mac, a login opened from the browser appears over it and waits for a click before typing.
- **Requests during unlock.** Cancelled requests leave the list without a second timeout. A failed reply also clears its row. When the activity log is busy, the app retries the entry for a refused, expired or cancelled request while it remains open.
- **Updates and removal.** `keypaste update` names the package manager's update command even when you're up to date. Uninstall identifies an AI tool it couldn't remove keypaste from and tells you which settings file needs attention. On an Intel Mac with Homebrew, removing keypaste no longer asks for an administrator password it doesn't need.
- **Opening and searching.** Large groups of items sharing one password take less time to check. A browser or agent's change appears in the open list without replacing an edit in progress. Selecting several items disables copy actions that need a single item.
- **Keyboard and screen readers.** A sheet or prompt keeps typing out of the window behind it. Cancelling a discard keeps the caret and selection. Password boxes show when they have the keyboard. On Linux a screen reader finds newly added rows and stops reporting removed ones.
- **Window and notifications.** The window fits smaller screens on first open. On Linux, notifications reconnect after the desktop's notification service restarts.

## 1.1.0-rc.3

Test build of 1.1.0, not offered for general use.

## 1.1.0-rc.2

Test build of 1.1.0 that was never published.

## 1.1.0-rc.1

Test build of 1.1.0 that was never published.

## 1.0.2

### Security

- **Hardware keys:** The desktop app's YubiKey support is built with System.Formats.Cbor 10.0.16, which fixes CVE-2026-128145.
- **Browser extension:** In the next store version, a click on keypaste's key icon fills the rest of a sign-in without the list only once the icon has been in view, unchanged, for a moment; any other click opens the list. A pick in the list, by click or Enter, counts only once the list has been in view for a moment. A page can no longer change the colours or text of the list or the save bar. In Chrome, Edge and other Chromium browsers, a pick or a click also needs nothing drawn over the list or the icon. Firefox can't tell that, so there a page can still cover them in some ways.

### New

- **Package managers:** Install and update keypaste with Homebrew (`brew install --cask notinferred/keypaste/keypaste` for the app, `brew install notinferred/keypaste/keypaste` for the command alone), Scoop (the `keypaste` bucket's `keypaste-app` and `keypaste`), or keypaste's own signed apt and dnf repository. Each updates keypaste with your other packages, and `keypaste update` names its command. [keypaste.com's download page](https://keypaste.com/download/) gives each one's steps.
- **Uninstall keypaste:** Help › Uninstall keypaste… and `keypaste uninstall` remove what keypaste added to your computer: keypaste in each AI tool, browser fill, Open at login, the `keypaste` command's link, on Windows keypaste's Windows Hello key, on Linux the handler for `keypaste:` links and the AppImage's entry in the applications menu, and on a Mac the Touch ID keys keypaste left in the keychain if it quit unexpectedly. Your vaults and `~/.keypaste` stay. `keypaste uninstall` ends by naming the command that removes keypaste the way you installed it, such as `sudo apt purge keypaste`. With Homebrew's app, choose Help › Uninstall keypaste… before `brew uninstall --cask keypaste`. `scoop uninstall` runs `keypaste uninstall` first, and stops with keypaste still installed when it doesn't finish, so you can remove what's left and run it again. [Uninstall keypaste](docs/help/uninstall-keypaste.md) gives the steps for each way of installing.
- **Minimize to tray:** On Windows and Linux, Settings › General › Minimize to tray puts the window in the tray instead of the taskbar when you minimize it. It is off by default, and works while Keep in tray is on. While an agent's prompt or a request in Waiting to unlock waits for you, minimizing leaves the window in the taskbar.
- **The AppImage in your applications menu:** Opened from the AppImage, keypaste adds itself to your desktop's applications menu with its icon, and to Open With for `.kdbx` files. Each time you open the AppImage, the entry points at it, so after you move the file, opening it once puts keypaste back in the menu. keypaste installed with apt or dnf is listed by its package and adds nothing.

### Improved

- **Uninstalling on Windows:** Settings › Apps › keypaste › Uninstall now also takes keypaste out of each AI tool. If that can't finish, the uninstall goes on, and what's left stays until you remove it by hand. It also deletes keypaste's Windows Hello key, as Help › Uninstall keypaste… and `keypaste uninstall` do, and removes the empty `keypaste` folder in `%LOCALAPPDATA%`. When keypaste is open, uninstalling it, and installing another version over it, first asks it to quit, as signing out of Windows does: it locks your vaults and quits, never in the middle of a save. Before, an uninstall with keypaste open left keypaste in your AI tools. `scoop uninstall keypaste-app` asks it the same way; `scoop update` still needs keypaste quit first.
- **Installing on Windows:** keypaste opens once the installer finishes a first install. Settings › Apps › keypaste links to keypaste's help and download pages.
- **Waiting to unlock:** When an agent, `keypaste run` or your browser asks for a locked vault, the request waits up to 45 seconds on its unlock screen, which comes forward without taking the keyboard. Press Unlock and it goes on; if nobody unlocks, it is refused and told to ask again. The shell hook adds its row without holding your prompt.
- **Starting keypaste when it's closed:** When an agent, `keypaste run` in a terminal or your browser's unlock asks for a vault and keypaste isn't running, keypaste opens at its unlock screen without taking the keyboard, and the request waits there. Only the app installed with that `keypaste` opens. A `keypaste` installed on its own starts nothing. After you uninstall keypaste, nothing starts it until you open it yourself.
- **Several prompts:** Each says which it is, such as "1 of 3". The next opens where you left the last.
- **Browser extension:** The next store version shows what each field offers: the k. for a login, a timer for a one-time code and a wand for a new password. Its list names what a pick fills, such as Fill one-time code, and each login says what goes in.
- **Installing on a Mac:** The disk image opens with keypaste beside Applications, an arrow between them and the line "Drag keypaste to Applications to install".
- **Updating on a Mac your account can't change:** When your account can't change keypaste where it's installed, such as a standard account with keypaste in Applications, keypaste says that updating needs an administrator before anything downloads, and no longer offers Update now. `keypaste update` says the same.
- **Scoop's keypaste app:** It opens `keypaste:` links and is offered in Open with for `.kdbx` files, as the installer's is, and `scoop uninstall keypaste-app` removes both.
- **keypaste in Terminal on a Mac:** The app installed from the disk image offers Use keypaste in Terminal after each unlock while a terminal can't find the `keypaste` command, until you use or dismiss it. It links the command as Settings does, after an administrator password. Settings no longer offers a link where Homebrew already links the app's own `keypaste`.

### Changed

- **`keypaste run` with keypaste locked or closed:** It now waits for you to unlock the vault in keypaste, instead of asking for the master password in the terminal. With keypaste closed, it opens keypaste first. If keypaste doesn't open, the run is refused; `--no-session` asks in the terminal. `--no-session`, piped input and a `keypaste` installed on its own still ask in the terminal.
- **keypaste in Settings › Apps on Windows:** It is now named keypaste alone in every version, with the version in its own column, so a script that looked for keypaste by its name and version needs the name alone.
- **Unlocking for a browser:** The browser's request is now a row in Waiting to unlock, and expires after 45 seconds instead of two minutes. To refuse it, cancel Touch ID or Windows Hello, or close the window.

### Removed

- **Locked notice:** The notification and Windows' small window are gone. The agent's request waits on the unlock screen instead.

### Fixed

- **The menu bar and tray icon:** keypaste 1.0.0 and 1.0.1 never showed their icon in the macOS menu bar or the Windows and Linux tray, so on Windows closing the window left keypaste running with no way back to it. The icon shows again, with Open, Search…, Lock and Quit in its menu.

- **Open at login on a Mac:** After the keypaste app was moved, Open at login started nothing and Settings showed it as off. Open at login is now keypaste's own entry in System Settings › General › Login Items, which follows the app when it moves; an earlier Open at login moves there the next time you open keypaste. If macOS asks, allow keypaste there; Settings says when it is waiting.

- **Agents on Windows:** An agent making several calls at once could be told no approver was running while keypaste was open. keypaste now accepts each of a bridge's parallel connections at once.

- **Installing on Windows over a test build:** Installing a release over its own test build, such as 1.0.2 over 1.0.2-rc.1, by hand or from the app, added a second keypaste to Settings › Apps for the same folder. It now replaces the test build.

- **The window's buttons on Windows:** Minimize, maximize and close sat in a box shorter than keypaste's title bar, clear of its top edge, so in a maximized window a click in the screen's top-right corner missed close. They now fill the title bar's height and meet the window's top and right edges, at every zoom.

## 1.0.2-rc.5

Test build of 1.0.2, not offered for general use.

## 1.0.2-rc.4

Test build of 1.0.2 that was never published.

## 1.0.2-rc.3

Test build of 1.0.2 that was never published.

## 1.0.2-rc.2

Test build of 1.0.2 that was never published.

## 1.0.2-rc.1

Test build of 1.0.2 that was never published.

## 1.0.1

Released 2026-12-08. Fixes a security issue with HOTP seeds, adds one search across the app, and gives each job a single command, screen and name.

### Security

- **HOTP seeds:** Agents can no longer read KeePass 2's HOTP secrets (`HmacOtp-*` fields), which 1.0.0 treated as ordinary custom fields. If an agent may have read one, reset that token at its issuer.
- **Share links:** New links are sealed with a six-word passphrase by default, and someone who intercepts a link can no longer test passphrases without using up a view. Scripts that send only the link need `--no-passphrase` or must send the passphrase too.
- **Audit log:** Each save anchors the log in the vault, and each line is signed, so editing or cutting the log before the last save is detected at unlock and by `keypaste log verify --checkpoints`.
- **Project files:** A folder's `.env.keypaste` is now sealed to its project, and a folder must be allowed once on each computer, so a changed or copied file is never used unseen.
- **Vault paths:** A vault or key file path that is a web address or `data:` URI is refused.
- **keypaste's own records:** Only the `.keypaste` group keypaste writes is read as its records. A group with a look-alike name is left alone.

### New

- **Search:** One search in the title bar for the whole app. It shows recent searches and top items, matches each word on its own, and understands terms such as `tag:`, `folder:` and `changed:7d`. A search can be saved as a smart group. `keypaste ls` uses the same search.
- **Folders and smart groups:** The sidebar shows a vault's folders and smart groups. Items can be moved between folders by menu or by dragging.
- **Agents can ask for a missing value:** With `request_value`, you type the value into keypaste's own prompt, never into the conversation. You can use it once or save it to the vault.
- **Agents can hand over a value:** `request_save` can save a value the agent already holds, such as a key it just created. It always asks you, and the item notes that a model has seen the value.
- **Browser extension:** The next store version fills one-time codes, suggests new passwords that meet the site's rules, offers to save or update logins, and handles sign-ins split across pages.
- **Password generator:** It can meet a site's rules (`--rules`, `--site`) and choose each kind of character separately. Each generated password is kept in a history inside the vault. In the app, the generator opens beside the field it fills.
- **Field types:** Each field has a type, such as Hidden, Web address, Date or One-time code, and fields can be reordered.
- **Database items:** A database item builds its `DATABASE_URL` from its own fields, and other users on the same server are listed together.
- **Project references:** Projects, stages and variables have IDs, so a `kp://` reference keeps working after a rename. **Copy reference** copies one.
- **One file for every stage:** A `.env.keypaste` can leave out the stage and take it from `--stage`, `keypaste stage` or `dev`.
- **Undo import:** Converting a `.env` to references can be undone for 7 days.
- **Choosing between two values:** When two items in a stage hold the same variable, keypaste asks which one to use and remembers your choice.
- **Security choices that sync:** An item can be left out of Security's checks or hidden from browser fill. Both are stored in the vault, so other computers and KeePassXC follow them.
- **First-run tour:** A short tour the first time you create or open a vault.
- **Mac password unlock:** When Touch ID can't read a finger, such as with the lid closed, quick unlock asks for your Mac password.
- **CLI output for scripts:** `--json` works on every command.
- **CLI with the app open:** `share`, `share open --add`, `set --attach` and `rm --attachment` work while the app has the vault open. The app asks you first.
- **Docs:** [What keypaste sends](docs/network.md), [What keypaste keeps in a KeePass file](docs/kdbx.md) and [Security features](docs/security-features.md).

### Improved

- **Fields:** Fields are drawn the same way everywhere, and a value no longer moves when you reveal, copy or edit it. Hidden values always show 12 dots.
- **Copying:** Each field has a copy icon, and clicking a value selects its text rather than copying it. A copied value counts as a use in KeePass's own last-used fields.
- **Saving:** Saving no longer freezes the window, and a change that arrives during a save is no longer lost.
- **Window layout:** A toolbar over the list and item, list sections by date, and grouping by folder, kind or website. The unlock screen is redrawn.
- **Notices:** All notices appear at the bottom of the window, without covering content.
- **Item kinds:** Each item has one kind that the app, search and agents all agree on. Fields follow the kind's layout, and importers from Bitwarden, 1Password and LastPass use the same field names.
- **Browser fill setup:** The app sets up browser fill by itself when it finds the extension, and turning a browser off keeps it off.
- **Prompts:** A prompt opens with nothing focused, so a stray keystroke can't answer it. The lasting answer sits apart from Allow once.
- **Moved file:** Locate… also updates the AI tools that pointed at the vault's old location.
- **Other KeePass apps:** KeePassDX's extra website fields and Strongbox's "exclude from AutoFill" are respected, and keypaste's records are marked so other apps leave them alone.
- **Exit codes:** A command you or your rules refused exits 8. [CLI commands](docs/cli/README.md#exit-codes) lists every exit code.

### Changed

- **Projects:** `keypaste env` is now `keypaste project`, and Environments in the app is now Projects. `-p`/`--profile` is now `-s`/`--stage`. The old flags still work through 1.x.
- **Item commands:** `add` is now `set`, `search` is now `ls`, and `rotate` is now `set --generate`. The `field` and `attachment` commands are now part of `show`, `set`, `get` and `rm`.
- **Agent commands:** `keypaste clients` is now `keypaste agents`, `setup --client` is now `--tool`, and `log --client` is now `--agent`.
- **Flags:** `--yes` answers every question, and `--reveal` is the only flag that shows a value. It replaces `project export --dotenv` and `share --print`, and `--yes` replaces `--force`.
- **Folder links:** `projects.json` is replaced by sealed `.env.keypaste` files. The app moves existing folders over at the first unlock and lists what it moved. With only the CLI, run `keypaste project use` in each folder.
- **Runs without a terminal:** A script or CI job must name the stage with `--stage`.
- **Always allow:** It now lasts until the vault locks by default. Agents › Every agent can make it permanent again.
- **Agent settings:** Settings › Agents is now Agents › Every agent, which adds a "May run commands" choice for all agents.
- **Weak password dismissals:** These are now stored on the item as "Leave out of checks", so every computer sees them.
- **Vault format:** Most vaults keypaste has saved are now saved as KDBX 4.1, which KeePassXC 2.7 and KeePass 2.48 or later read.
- **Hidden keys:** keypaste's hidden keys in a vault now start with `keypaste.`. Update every device, because 1.0.0 doesn't know the new names.
- **`keypaste show --json`:** Now prints one object instead of an array.
- **Shell hook:** Terminals opened before the update need restarting.

### Removed

- **`keypaste approve`:** The app is now the only thing that answers agents. `keypaste agent` and `keypaste mcp serve` are removed with it. Connected AI tools keep working.
- **Scoped tokens and bundles:** `keypaste token`, `run --token` and `run --bundle` are removed. [Run in CI](docs/run-in-ci.md) shows what to do instead.
- **Quick search window:** Replaced by the title bar's search and its shortcut.
- **"Verified" mark on prompts:** It never decided anything. The prompt names the agent as it names itself.
- **`setup --label` and `--expose`:** Agents are named after their tool, and access is set in the app's Agents.
- **`field mv`:** Rename fields in the app.
- A removed command runs nothing and names its replacement.

### Fixed

- Screens no longer fail when another program's save merges in, or when the vault locks while a screen is reading it.
- Renaming a lower-case field on a project's item no longer silently removes the variable from its stages.
- An item's history lists revisions in the order they were saved, even after an edit from a device whose clock was wrong.
- The backup kept when upgrading a KDBX 3 file is no longer rotated away early.
- A one-time code pasted where the setup key belongs is refused.
- On Windows, starting keypaste while it is busy shows its window.
- `share revoke` accepts IDs that start with `--` after a `--`.

## 1.0.1-rc.3

Test build of 1.0.1, not offered for general use.

## 1.0.1-rc.2

Test build of 1.0.1 that never ran.

## 1.0.1-rc.1

Test build of 1.0.1, not offered for general use.

## 1.0.0

Released 2026-12-01. The first release of the desktop app for macOS, Windows and Linux, together with the CLI and MCP bridge. Upgrading from 0.3.0 changes some commands. See Changed and Removed.

### Security

- **Signed releases:** macOS apps and the CLI are signed and notarized, and Windows programs and the installer are signed. The Linux AppImage is not signed, and Linux builds are verified by checksum and build attestation ([how to verify](SECURITY.md#verifying-a-release)).
- **.NET runtime:** Built with .NET 10.0.14, which fixes CVE-2026-111497.
- **Memory:** Core dumps are off on Linux and macOS, and secrets stay out of swap where the system allows.
- **Audit log:** The log is signed with a key kept in the vault, and `keypaste log verify --checkpoints` checks it.
- **Protected stages:** Values in a protected stage, such as `prod`, are asked about every time.

### New

- **Desktop app:** Items, Agents, Security and Settings in one window, with several vaults open at once, folders, favorites, Trash with undo, and light and dark themes.
- **Unlock:** Touch ID, Windows Hello, YubiKey and key files.
- **Agents:** A prompt for every request, per-kind rules (Ask, Allow or Block), per-agent settings, and Activity showing every request. Agents can search with `find_access`, propose new values with `request_save`, and ask to change or remove items with `request_item_change`.
- **Connect an AI tool:** `keypaste setup` and the app's Connect set up Claude Code, Codex, Cursor, VS Code, Claude Desktop, Gemini CLI and Devin, and choose which vaults each can reach.
- **Projects (Environments):** A project's variables by stage, `.env` import, `keypaste run` through the app without typing a password, and a shell hook that loads a folder's variables.
- **Browser fill:** keypaste's own browser extension fills logins in Chrome, Edge, Brave, Firefox and LibreWolf after pairing once.
- **Share links:** End-to-end encrypted links that open in keypaste, with a limit on views and an expiry. Making links needs a free keypaste account. Opening them doesn't.
- **Import:** From KeePass files, Bitwarden, 1Password, LastPass and KeePassXC.
- **One-time codes:** Add, show and copy TOTP codes. Agents can get the current code, never the seed.
- **Attachments:** Add, replace and save files of up to 5 MiB, in the app and the CLI.
- **Security:** Lists weak, reused and expired passwords, keys left in notes, and project tags another app dropped.
- **Updates:** The app checks for updates and installs one only after checking its signature and checksum.
- **CLI:** `keypaste` on its own shows where things stand, `keypaste doctor` checks the setup, `keypaste search`, `show` and `get --field` read any field, and `--json` covers listings.

### Improved

- **Saving and syncing:** Another program's save of the open vault is merged within seconds, both devices' edits to one item are kept, and sync tools' conflicted copies are offered for merging.
- **Backups:** Kept daily for a week and weekly for four weeks, besides the last five. A save that would lose an undeleted item is refused.
- **Speed:** Unlocking and saving are about 2.3 times faster on Windows and macOS.
- **KeePass compatibility:** Twofish vaults, older KeePassXC one-time code formats and KeePass placeholders such as `{USERNAME}`.
- **Accessibility:** Screen reader labels, high-contrast themes, zoom up to 200% and full keyboard use.

### Changed

- **Bridge:** `keypaste-mcp` is now `keypaste mcp`. Update AI tool configurations, or run `keypaste setup` again.
- **Commands:** `keypaste agent` is now `keypaste approve`, `keypaste mcp policy` is now `keypaste clients`, and `get --show` is now `--reveal`.
- **Projects:** A project is now defined by `env:<project>` tags on items, not by the `env/<project>` folder layout of 0.3.
- **`env export`:** Writes `kp://` references by default. Use `--dotenv` for plain values.
- **Agent rules:** These are set per kind of value in the app, and `policy.toml` is no longer read.
- **`rm`:** Moves items to the vault's recycle bin, which saves the vault as KDBX 4.1.
- **Same version:** The bridge and the app, or `keypaste approve`, must run the same version.

### Removed

- **Timed allowing:** Allow for 1 hour, `keypaste grants` and `--max-ttl` are removed.
- **KeePassXC-Browser:** keypaste no longer answers it. Use keypaste's own extension.

### Fixed

- Many fixes to saving, merging, locking and agent prompts. For example, a save that fails partway no longer leaves a truncated vault.

## 0.5.0-rc.1

Test build of the source that became 1.0.0, used to test the Windows and Linux installers. Not offered for general use.

## 0.3.1-rc.2

Test build used to try the Windows and Linux installers. Not offered for general use.

## 0.3.1-rc.1

Test build used to try desktop packaging. Not offered for general use.

## 0.3.0

Released 2026-09-16.

### Security

- **Build attestation:** Releases publish a manifest and a build attestation for every file.

### Fixed

- A save no longer overwrites a change another program made while keypaste was waiting to save.
- On recent Windows versions, saves no longer fail when another KeePass program saves at the same time.
- Agents on a busy machine are no longer told to start a `keypaste agent` that is already running.

## 0.2.1-rc.3

Test build used to try desktop packaging. Not offered for general use.

## 0.2.1-rc.2

Test build used to check the first release manifest and build attestation. Not offered for general use.

## 0.2.0

Released 2026-09-10.

### New

- **`keypaste setup`:** Connects Claude Code and Codex, and prints configuration for Cursor and Claude Desktop.

### Fixed

- `env export` can no longer write over a vault, and `env pull` no longer deletes an edit it didn't import.
- Ambiguous item paths are refused, so a read or edit can't reach the wrong item.
- Changing the clock can no longer revive an expired approval.
- Large values and large vault listings no longer cost the agent its other approvals.

## 0.2.0-rc.1

Test build of 0.2.0. Not offered for general use.

## 0.1.0

Released 2026-07-28. The first release: a local KeePass vault, programs run with their secrets without a `.env` file, and an MCP bridge that gives agents one value at a time once you approve. Binaries were unsigned.

## 0.1.0-rc.1

Test build of 0.1.0. Not offered for general use.
