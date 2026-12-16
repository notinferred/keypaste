# The desktop app

The desktop app opens the same `.kdbx` vaults as the CLI and KeePassXC. While a vault is unlocked, the app also answers your AI agents for it: an agent asks through `keypaste mcp`, the app shows you the request, and nothing is released unless you allow it or an agent setting you confirmed allows it.

The app arrived with keypaste 1.0.0. Download it from [keypaste.com/download](https://keypaste.com/download/), or [build it from source](#build-it-from-source). [FEATURES](FEATURES.md) lists what each version has.

## Install

The packages are a Windows MSI, a Linux AppImage, `.deb` and `.rpm`, and a macOS DMG holding `keypaste.app`; Homebrew and Scoop install the same files ([install](install.md)). They include the .NET runtime. [RELEASE](RELEASE.md) owns what is packaged, signed, published and installation-verified.

The AppImage adds keypaste to your desktop's applications menu, and to Open With for `.kdbx` files, each time it starts: the entry the .deb and .rpm install, with its icons, under `~/.local/share` (`$XDG_DATA_HOME`), naming the AppImage that started. It leaves an entry you wrote at `applications/com.keypaste.app.desktop` alone. A copy installed with apt or dnf is listed by its package and adds nothing.

| Platform | What it needs |
|---|---|
| Windows | Nothing more |
| macOS | Nothing more |
| Linux | `libx11-6 libice6 libsm6 libfontconfig1`, and an X11 or XWayland session: the app has no Wayland backend of its own, so a Wayland desktop without XWayland cannot start it. The AppImage also needs FUSE: `/dev/fuse` and a setuid-root `fusermount3`, which `fuse3` provides; its runtime carries libfuse 3, so `libfuse2` is not needed |
| YubiKey on Linux | `libpcsclite1`, and access to the key's `/dev/hidraw*` device, which Yubico's udev rules grant |

The macOS `keypaste.app` is signed with keypaste's Developer ID and notarized, and the DMG carries its stapled ticket, so macOS opens a downloaded copy once you confirm it. The MSI and the programs in it are signed with keypaste's Authenticode identity. The AppImage is unsigned; check it against its checksum and attestation ([SECURITY](../SECURITY.md#verifying-a-release)).

keypaste checks dl.keypaste.com when it opens and once a day while Check for updates automatically is on, and Check now asks at once. A check that finds a new version downloads it and refuses it unless its SHA-256 matches the release's published checksum and, on macOS, it is notarized and signed by the same Developer ID team as the running app, or on Windows signed by the same publisher; until it installs, the installed app is as it was. Then a notice at the window's foot, among the other notices, says "keypaste <version> is ready." with What's new, which opens the release's CHANGELOG section, Disable automatic updates and Update now, which reads the feed once more and quits and opens the new version at once; a release withdrawn since is not installed, and a newer one is readied instead. Otherwise it installs when you quit keypaste yourself, from the menu, the quit shortcut or the tray, once 48 hours have passed since this computer found it and if a check in the last 25 hours still offered it, and keypaste stays closed; a logout or a shutdown never installs it. On Windows the installer runs in the moments after keypaste quits, and opening keypaste again during them may defer the update. That happens only while Settings › About › Install updates automatically is on, which it is not by default and which is available only while Check for updates automatically is on; off, only Update now installs, and Disable automatic updates turns it off; the notice's × hides it until keypaste next opens. A check that refuses the download says so in the notice and in Settings › About; a download that could not reach dl.keypaste.com says so in Settings. Either way the next check tries again. The first start on the new version says "Updated to <version>." once. Update to … in the app menu does what Update now does. Any vault open locks as on any quit, and nothing needs a vault. You can also install a newer MSI, or replace the AppImage or `keypaste.app` yourself. A copy that can't update itself says why in Settings › About and offers the fix: run from the disk image, from the temporary copy macOS makes of a downloaded app or from another disk such as a USB drive, it offers Move to Applications, which copies keypaste there after the checks an update passes, quits, opens the copy and ejects the disk image, if it ran from one; unpacked from an archive on Windows or Linux, it offers Get the installer, which opens keypaste.com's downloads; installed by a package manager that updates it, it names that manager's command, and its own updater stays off. A source build updates the way it was built. `keypaste update` says the same in a terminal ([keypaste update](cli/update.md)). Upgrading or uninstalling never touches your vault or `~/.keypaste`.

## Get started

### First start

On a computer that has opened no vault, keypaste starts with first run, one step at a time in a column over the window's backdrop: a welcome with Get started and Open a KeePass file, then [the tour](#the-tour), then one line linking keypaste's terms of use, then [creating a vault](#creating-a-vault). Open a KeePass file lists the databases KeePassXC last opened first, each with the folder its file is in, with Choose another file…; where KeePassXC has none it opens the file panel at once. Back returns a step. Nothing asks you to agree to the terms until you first use one of its [online services](#terms-of-use).

On a Mac's app installed from the disk image, while a terminal finds no `keypaste`, the step after the vault is made or opened is Use keypaste from the terminal: one switch, off until you turn it on, which links the command as [Settings does](#use-keypaste-in-a-terminal), and the line to add to your own shell's file, with Copy, for an account without an administrator password. keypaste never edits that file. Where Homebrew links the app's own `keypaste`, the step doesn't show.

<a id="creating-a-vault"></a>

### Create a vault

First run's Get started, or Create a vault… in Open another vault… on the lock, opens Create a vault: its name, which names its file, where it is saved, `Personal.kdbx` in your documents on first run, with Change…, and a master password typed twice, masked one dot per character, with its strength under it. Nothing can recover that password. Continue then asks How you unlock: the master password always works, and switches add the rest.

- **Touch ID or Windows Hello.** On by default where the computer offers it; it asks you to confirm once the vault is made. A later unlock with the password keeps it again.
- **Key file.** Choose… attaches one you have and Create… makes a new one. The vault then needs both the password and the key file. Keep a copy of the key file away from the vault.
- **Hardware key.** Makes the vault also need a programmed YubiKey slot, 2 unless you choose 1.

Create vault writes the file; nothing is written until every check passes.

### Open and unlock a vault

The lock is one column over the window's backdrop: the lock, the vault's name and Locked, why it locked, then Use Touch ID or Use Windows Hello where it can reopen the vault, and the master password, masked one dot per character, which Return unlocks. Unlock shows under it where neither leads, or once a key file or YubiKey is chosen. Open another vault… at the window's foot lists the other vaults this computer opened, then Open a vault… and Create a vault…; drag a `.kdbx` onto the window to open it too. Restore a backup… sits beside it where the vault has backups. A refused unlock marks what it was given, the password field with a red line under it, shaking unless your system reduces motion, and the key file or YubiKey, and says so in one line under the field. Unlocking fades into the window.

- **A vault that moved.** A vault whose file is gone is listed as missing in Open another vault…. Choosing it offers Locate…, which lists the file you pick in its place, with its key file, and, once the vault opens there, points each AI tool connected to the old place at the new one, naming afterwards each it changed and any it couldn't with the `keypaste setup` command to run, and Remove from list, which forgets it as [closing a vault](#use-several-vaults) does.
- **Key file.** Choose it with Use key file… under the password; it then shows as its own row, with × to stop using it.
- **YubiKey.** Choose YubiKey… (slot 2 by default), programmed for HMAC-SHA1 challenge-response, and touch the key when asked. Every save asks again. The CLI reaches such a vault only through the app while the app has it open. No physical YubiKey has been tested.
- **Windows Hello and Touch ID.** After an idle lock or a lock you made, Use Windows Hello or on a Mac Use Touch ID, above the password field, reopens the vault; on a Mac that can't read a fingerprint now, such as with its lid closed, the button is Unlock with your Mac password and asks for the Mac's login password instead. Return does the same while nothing is typed and no key file or YubiKey is chosen. Quitting, `keypaste lock` and a changed password or key file need the master password, and on a Mac so may an added or removed fingerprint. Bringing keypaste forward yourself, from the Dock, the menu bar or tray icon, the [search shortcut](#search-from-any-app), your browser's Unlock… or the notification that an agent asked for a locked vault, asks Windows Hello or Touch ID at once where they can reopen it, unless another vault is unlocked. If you cancel it, the button stays; once you start typing the password, keypaste no longer asks it at once. An agent's request alone never asks.
- **From your browser.** When every vault is locked, a request from your paired browser, such as filling a login, brings keypaste forward on that vault's unlock, drawn as a small card that says which browser asks to do what on which site, such as Chrome asks keypaste to fill your login on github.com, with Not now beside Unlock to refuse it, and asks Windows Hello or Touch ID at once. Once you unlock, keypaste finishes that request and hides again; the request waits two minutes, and one is held at a time. Unlock… in keypaste's list on a page brings keypaste forward on that vault's unlock. Once that vault opens, keypaste hides again so the browser is in front, and the key icon lists its logins: on a Mac as Hide keypaste does, and on Windows and Linux into the tray, as closing the window does. With Keep in tray off on Windows or Linux, or an agent's request waiting, the window stays in front. A vault you unlock after bringing keypaste forward yourself keeps it in front.

One vault is open in one app at a time, and only the app answers agents: `keypaste approve`, which answered them in a terminal, was removed in 1.0.1.

### The tour

The tour is first run's second step: four ideas, an item, agents asking first, a project and locking, each over a drawing of the part it is about, the agents' step over a card as one opens. Next and Back page through it, Return goes on, and Skip or Escape ends it on any step. Help › Take the tour shows it again over the window, where Done on the last step ends it; it never shows on its own.

### Use several vaults

The sidebar's heading names the vault in view; pressing it opens the vault menu, which lists each open vault, the one in view ticked, with its item count or that it is locked, then Create vault… and Open KeePass file…. Choosing a vault shows its items, or its unlock form while it is locked. Add vault… in the File menu does the same, and the heading's context menu locks or closes the vault in view and makes a folder or a saved search in it. Each vault has its own connection and settings for agents.

Search covers every unlocked vault. Settings, Agents and Security act on the vault you pick at their top, and so does Security's Shared links. An item's Share… shares from the item's own vault, and closes if that vault locks. A vault's heading menu locks or closes just that vault; Lock locks them all. Closing a vault forgets it: the recent list no longer offers it, keypaste no longer lists it after an unlock, and if it was the vault chosen for agents and the terminal, the vault you opened most recently that is still there is chosen instead. Its file stays where it is.

When an agent, `keypaste run` in a terminal or your browser asks for a locked vault, the request waits up to 45 seconds in Waiting to unlock. Each row shows who asked, what, and the time left. The shell hook adds its row without holding your prompt.

If keypaste isn't running, the request opens it first:

- Only the keypaste installed with that `keypaste` command opens. A command installed on its own opens nothing.
- keypaste opens at the unlock screen of the vault asked for, its window hidden, and puts up the unlock card described below. The request waits there as a row.
- Your browser's unlock click opens it too, awake, as you clicked there.
- It opens at most once every 30 seconds for each kind of request and vault. If it doesn't open, the request is refused.

- The first request after a lock puts up the unlock card, in the corner of the screen where keypaste's icon is: top right under the menu bar on a Mac and the top bar on Linux, bottom right above the tray on Windows. keypaste's window stays where it is. The card lists the requests with their time left and takes the master password; it takes no key for its first second, so typing you had under way goes nowhere. Return unlocks, and Touch ID or Windows Hello asks only when you press its button. A vault that needs a YubiKey, or a key file other than the one keypaste remembers, shows Open keypaste on the card, which opens the window at that vault's unlock, ready for the password. Esc closes the card, and the requests keep waiting on the unlock screen. If the last request runs out of time, the card says "Expired, nothing was given" until you dismiss it. A closed card comes back at most once every 30 seconds. No notification is posted.
- On the unlock screen itself, Unlock comes first and the password field, Touch ID and Windows Hello sleep until you press it; the requests waiting are listed under it, with "Unlocking answers none of these." Unlock then asks Touch ID or Windows Hello at once, with keypaste in front.
- A request from your browser wakes them at once, since you clicked there.
- After the unlock, each request goes on as usual and asks you where it would.
- With another vault unlocked, the card comes up the same way for the locked vault, and keypaste doesn't switch what you see. The locked vault's own form lists its rows and sleeps the same way.

### Use keypaste in a terminal

A project's copied run command and the other `keypaste` commands in this guide need `keypaste` on the terminal's `PATH`. The MSI puts it there on Windows. On macOS and Linux, Settings › General › keypaste in a terminal links it: on macOS as `/usr/local/bin/keypaste`, after an administrator password, and on Linux as `~/.local/bin/keypaste`. Until it is linked, copying a run command offers Link the keypaste command… there. A Mac's app installed from the disk image also offers it once, as [first run](#first-start)'s last step. Where Homebrew's cask linked the app's own `keypaste`, Settings says so and offers no link.

On a Mac, move keypaste.app to Applications and open it from there before you link the command or turn on Open at login. A copy run from the mounted disk image, or from the temporary copy macOS makes of a downloaded app, can't be linked or opened at login, because it is gone once you eject or quit it. On a Mac, Open at login is keypaste's own entry in System Settings › General › Login Items, which follows keypaste.app when you move it. If macOS asks for your yes there, Settings says so and the switch stays on until you allow keypaste. Open at login that an earlier keypaste turned on moves there the next time you open keypaste; one you turned off in System Settings stays off, and one for another copy of keypaste that is still on this Mac is left to that copy.

<a id="what-the-screens-show"></a>
<a id="layout"></a>

## Find and use items

The window has three panes over the window's backdrop: the sidebar, 244 pixels wide; the list, 320; and the open item, which takes the rest. The title bar, 44 pixels tall, holds the search at its centre, 360 wide, and New and Lock: at its right on a Mac, beside the traffic lights' opposite end, and at its left on Windows and Linux, where the ≡ menu sits just before the window's own controls and opens the app's menus. Under 1280 pixels wide the item's pane gives up room first, down to 520; under 1100 the sidebar folds to a 56-pixel rail of the same places as icons, its counts hidden and Agents' mark kept, where pointing at an icon names it and the rail's Folders opens a menu of the folders; under 860 the list and the item take turns, an opened item taking the list's place with a back arrow. View › Hide sidebar folds the sidebar to the rail at any width, and Show sidebar opens it again where the window has room.

Every notice shows in one place, at the foot of the window over the panes beside the sidebar: what a change did with its Undo or Restore, a refusal with Dismiss, another program's save with Reload, and the toasts that come and go above them. While one shows, the content ends above it, so nothing you read or press lies under it, and nothing on the screen moves down. A save runs while the window keeps answering, and the title bar says saving until the file is written.

Settings opens in the three panes: its six sections, General, This vault, Locking and privacy, Browser, Account and About, in the list, and the open section in the item pane as boxed tables. General holds the window, Accessibility, whose Text size is the interface's zoom as View › Zoom in and Zoom out set it, the terminal and agents' default vault, and reminders; This vault its unlock methods, where its file is, its backups and Export; Locking and privacy when keypaste locks and how long the activity log is kept; About this copy's version and updates, and Diagnostics….

The sidebar lists the vault in view's places: All items, Favorites, Shared with me once you have added an item from a share link, Projects and the vault's projects under it, Folders and its folders under it, and Trash; Security, Agents and Settings sit at its foot. Favorites and Shared with me list every open vault's items. Favorites lists every item tagged `favorite`, in any case, so items another app or an earlier import tagged `Favorite` are there too. The list's All kinds menu, under its title, narrows the list to Logins, API keys, Notes, Databases, Servers, Cards or Other, which lists the identities, SSH keys and Wi-Fi networks no other kind holds; the kind holds as you move between places until you choose All kinds again.

A vault's folders are the groups its file holds, one level deep, each with how many items it holds itself. A nested group, as KeePassXC makes them, shows as one folder named by its path, such as `Work / AWS`, and keypaste never moves groups around in the file. Choosing a folder lists its items, and New item while a folder is chosen saves the item in it. New folder…, in the File menu, a vault's context menu or Move to folder, makes a folder at the vault's top level. A folder's context menu renames it, which renames that group alone and, as a move does, says when connected agents then see more or less of its items, or deletes it: keypaste first says what goes with it, its items and any folder inside it, and they go to Trash, where each can be restored. A vault without a Trash deletes only an empty folder. The `env` group of projects and keypaste's own groups are never folders; projects stay under Projects.

Move to…, in the item's ⋯ menu, opens a popover under ⋯ whose query, holding the keyboard, narrows the vault's folders and No folder, for the vault's top level, by name; Return moves to the first, and New folder… at its foot makes one and moves the items into it. Move to folder in the item's context menu lists the same as a submenu. Command-click on a Mac, or Ctrl-click, and Shift-click choose several items, and Move to folder moves them all; dragging them onto a folder in the sidebar does the same, the folder framed and a caption saying, for example, Move 3 items to Work. A moved item leaves a list that no longer holds it at once, and a toast says where it went, such as "Moved to Work.", with Show, which opens that folder with the item selected, and Undo, which moves each item back, or none if one of them can no longer go back; Edit › Undo does the same until the next change. Agents see items by their group paths, so when a move changes which connected agents can see an item, the caption and the toast say so, such as "Claude Code can then see them." or "Cursor can then see only their project values." A folder can't take a name keypaste keeps for itself, such as `.keypaste`, `env` or the Trash's, in any letter case.

A saved search lists the items meeting every one of its conditions, with how many: Tag is, Kind is, Folder is, which takes in the folders inside it, Title contains, Username contains, Website contains, Has field, Has a one-time code, Has an attachment, Changed within a number of days, Expires within a number of days, which includes items already expired, and Search finds. The search's menu lists the vault's saved searches while the search is empty and offers Save this search while one is in effect; New saved search… in the vault heading's context menu opens the editor, which counts the items matching as you change the conditions. A saved search's context menu edits or deletes it; deleting it changes no item. Make a saved search, in a tag's context menu in an item, makes one for that tag in one click, or shows the one already there. Saved searches are kept in the vault file, in its root group's custom data, so they go wherever the vault goes; KeePassXC keeps them and ignores them. When two computers change the vault, their saved searches merge one by one: one added on each is kept, one deleted on one stays deleted unless the other changed it, and where both changed the same one, the later change wins and the merge's notice says so. Each lists its own vault's items.

The list shows how many items it holds beside its title, and the order in force at its right, such as Date modified, whose menu groups the list by Date, Folder, Kind, Website or None, and sorts it. The list runs in sections, Today, This week and Older. Pressing a section's heading folds it away. Two or more accounts on one website fold into one row, with the site, how many accounts and their usernames; pressing it lists each account under it. In the search, with its dropdown closed over results, `Down`, `Up` and `Return` choose in the order the list draws. Choosing an item a fold hides opens what holds it while it stays chosen, and clearing the search folds it again as you left it. An item whose password Security found weak, reused or expiring carries a dot, and pointing at it says Needs review.

Grouping by folder names each section as the sidebar names the folder, a nested group by its path, such as `Work / AWS`, and a project's own group by its name and "(project)", so a folder named like a project keeps its own section. Projects stay under Projects, never folders. It only arranges the list: no item moves, and the file is untouched for KeePassXC.

### Search

The search sits in the middle of the title bar, 360 pixels wide, with no box; `Ctrl/Cmd+F` or `Ctrl/Cmd+K` reaches it from anywhere in the window, and the field's tooltip names the keys. At rest it shows its icon, how many items the vault holds, such as "Search 341 items", and the shortcut. Holding the keyboard, and while a search shows, it draws a thin accent line under it; focus reached by `Tab` also draws the accent ring round it, a click, `Ctrl/Cmd+F` and the search shortcut do not. While there is something to clear it says Esc clears, and `Escape` from anywhere in the window clears a search in effect and shows the whole list again, once whatever was using `Escape`, such as an edit or a menu, has taken it. It finds each word you type separately in titles, folders, usernames, websites and tags, so `github prod` finds GitHub in a Prod folder; a match at the start of a word ranks above one inside a word, and a title above a website, a username, a folder or a tag. The search holds the whole search as text, and terms in it narrow it, each one more: `title:`, `user:` and `site:` ask for text inside the title, the username or the website; `tag:` for a whole tag; `kind:` for a kind, such as `kind:login` or `kind:apikey`; `folder:` for a folder and the folders inside it; `changed:` and `expires:` for a number of days, such as `changed:7d`, and `changed:today` for a change since midnight; `field:` for a field by name; and `has:otp` and `has:attachment` for a one-time code or an attachment. A value with a space is quoted, as in `folder:"Work / AWS"`, and a word before a colon that is none of these, such as `foo:bar`, is searched as typed. Passwords, notes and protected fields are never searched, and no suggestion or row shows a secret value.

- The scope, at its left end only while there is a choice, chooses where it looks: This folder, which takes in the folders inside it and is offered only while a folder or saved search is in view, This vault, which is the default, or All vaults, offered only while more than one vault is unlocked. A scope no longer offered falls back to This vault, and with This vault the only one the scope is not shown. Its menu marks the one chosen with a check and closes the dropdown while it is open. A screen reader hears the scope with the field, such as "Search, This vault". The filter button sits inside its right end while it holds the keyboard; while the search shown holds a term the filter button takes the accent. × sits at its end while a search is in effect.
- The filter button opens a form in the dropdown's place, under the field, and shows pressed while it is open: Search in, then Title, Username, Website, Tag and Keywords to type into, Changed (Any, Today since midnight, Past 7 days, Past 30 days or Past year) and a One-time code switch, and Add more options for Kind, Folder, Has field, Has attachment and Expires within. Opening it fills it from the terms in the search, and Search, or `Return`, writes it back into the search as text, such as `tag:work title:git`, and runs it; a term the form has no row for stays as it was. Save search does the same and keeps it as a saved search at once, named from the search. There is no Clear: × in the search clears it. A click outside the form closes it, and `Escape` closes it and puts you back in the search.
- The dropdown is a menu of its own under the search, as wide as it: rows of one line are 32 pixels tall and rows of two lines 48. Focused and empty, it lists the vault's saved searches under Saved searches, then your last three searches, each with × to forget it, then up to three top items, each with a key that copies its password, whose tooltip names `Return`, `Shift+Ctrl/Cmd+C` and `Ctrl/Cmd+T`, the keys that copy its password, username and one-time code: those you copied from last, then favorites. An item neither used nor a favorite is never a top item, so with none of either, no saved search and no recent search the dropdown is empty. Recent searches are kept in memory for the vault in view, only a search that found something, and are never written to a file; any lock forgets them.
- As you type, the dropdown lists at most ten suggestions in one list ranked by fit, each once: items, by how well the whole search matched them and then the ones you copied from last, and folders, saved searches, tags and websites whose names hold the word you are typing, ranked as an item's title is and before an item they tie with; the last row is the search itself. Each row's icon says what it is, and what matched is bold. An item's second line says why it matched, such as `maya@acme.dev · tag work`, or `maya@acme.dev · in Work` when only its folder did, as a result's row does too; a folder's, tag's or website's is the term it stands for and how many items it holds, such as `tag:work · 3 items`. A word typed after `folder:`, `tag:` or `site:` suggests only folders, tags or websites. Nothing is chosen until `Down` or `Up`, so `Return` searches what you typed; on a chosen row it opens the item, folder or saved search, writes a tag's or website's term into the search in place of the word you were typing and runs it, or runs the search; `Ctrl/Cmd+Return` copies the chosen item's password.
- A screen reader hears the suggestion `Return` would choose or copy, and how many items a search found.
- A search fills the list with Results, its three best matches under Top results and the rest under All results in the list's order, the start of each word's match marked in yellow, each row's folder, and its vault when several are listed, in an outlined badge, it chooses the first. With the dropdown closed, `Down`, `Up` and `Return` choose among the results. × shows once a search has run; `Escape` puts back what the list shows, then clears the search, then leaves the field. A click anywhere outside the search and its dropdown also leaves the field, and still does what it clicks.
- Save this search, the search's last row while a search is in effect, keeps the whole search and its scope's folder as a saved search of the vault in view, named for what it asks, which updates as items change: each term becomes a condition of its own, such as Tag is or Title contains, and the words one Search finds. Recent searches keep the search as it was written, terms and all.

<a id="search-from-any-app"></a>

### Search from any app

`⌃⌘K` on a Mac, or `Alt+Shift+K` on Windows and Linux, brings keypaste forward from whatever app you are in, with the search holding the keyboard and its dropdown open on top items, the first chosen; with no top item yet, type part of a title. Search… in the menu bar or tray icon's menu, and in the Dock menu on a Mac, does the same. It replaces the quick search window.

- `Return` copies the chosen item's password, which clears after 15 seconds as any [copy](#copy-and-reveal) does, and keypaste then steps back so the app you were in is in front: on a Mac it hides, as Hide keypaste does; elsewhere a window that was hidden is hidden again and one that was open is sent behind the app you were in, never minimized, so Lock when minimized never locks it. `Shift+Ctrl/Cmd+C` copies the username and `Ctrl/Cmd+T` the one-time code the same way.
- `Escape` steps back without copying; clicking elsewhere and any lock end it without stepping back.
- With every vault locked it shows the unlock screen, which asks Windows Hello or Touch ID at once where they can reopen a vault. The search follows only that unlock, if it opens within two minutes and nothing locks meanwhile; a cancel, or a later unlock, opens keypaste without it.
- With an agent's request waiting, it brings that request's prompt forward instead, with Deny holding the keyboard and the allows waiting a second, as always.
- Settings › General › Search from any app chooses other keys, or Off. If another app already uses the keys, the row says so and they do nothing in keypaste until you choose others.
- It needs no permission, not even Accessibility on a Mac: the system hands keypaste only that one chord, never another key. On Linux it needs an X11 session; Wayland lets no app take a key from the others, so the row says there is none.

### Copy and reveal

Select an item, then point at a field's row: a copy icon shows at its end, and for a hidden value an eye before it. Tab reaches them too, and they show while the keyboard is in the row. The copy icon copies the value; `Ctrl/Cmd+C` copies the password, `Shift+Ctrl/Cmd+C` the username and `Ctrl/Cmd+T` the one-time code, as the Item menu and the item's context menu do. Each icon is named by what it does and the field's label, such as Copy Password, never by the value.

The eye shows a password, one-time code or hidden field, and its name, tooltip and icon change to Hide. A shown value stays until you press Hide, leave the item, the window stops being in front, is minimized or closed, a menu opens, or keypaste locks. One value shows at a time: showing another hides the first. A shown value is drawn, never text, so screen readers and the accessibility tree never carry it.

The copy icon turns to a check for about a second, and nothing else on the screen moves. Every copy, from an icon, a menu or a shortcut, also shows the clipboard's toast with its countdown and Clear now.

A copied secret clears after 15 seconds, and sooner on lock or quit. Each copy asks clipboard managers not to keep it. Nothing clears it if the app is killed, and keypaste cannot make a clipboard manager honour the request ([THREATS](../THREATS.md) T-19).

Each copy of an item's value, from the item, its fields, a selection of its text, a password in its history, a project's variables, Copy as .env (a use of each item it copies from) or the search, counts as a use of the item: keypaste sets its KeePass last access time and adds one to its usage count, which other KeePass apps read too, without changing when it was modified or adding a history version. An agent's release, a browser fill and `keypaste get` aren't counted. Only a copy after the item's last change makes it used, so search lists by your last copy, then by the count. Uses are saved with the next save, or once when the vault locks, keypaste quits, the vault reloads or another unlock replaces it, never once per copy. A lock with uses waiting locks at once, refusing requests and hiding values, then saves them before letting go of the vault. Uses are dropped, never asked about, when another program saved the vault in between, it needs a YubiKey's touch, it is in an older format or holds data the save would leave out, or its file has moved. Unlocking or quitting waits at most 10 seconds for that save; an unlock that goes on without it says those uses weren't kept ([THREATS](../THREATS.md) T-72).

<a id="new-item-and-the-generator"></a>

### Add an item

New, in the title bar, opens a menu headed with the vault it adds to: Login, API key, Card, Note and Identity, then the two other kinds you made last in that vault, then More templates… (`Shift+Ctrl/Cmd+N`), which opens the full grid in the same sheet, then Project…, Folder…, Import… and Generate password…. `Ctrl/Cmd+N` opens a new item of the kind the list is narrowed to, such as an API key under API keys, and a login anywhere else. The grid shows the common kinds as large tiles in its first row and the rest in two even rows below; the arrow keys move between tiles and a tile opens its form. A new item opens in place in the item pane, as an item being edited: its kind's tile, which switches the kind and carries over what you filled in, saying so in one line under the title; the title, ready to type, with Cancel and Save beside it; then a row for each field, with no box, and a grey example, such as `user` and `https://example.com`, Generate at the password's end, and Add field…. Escape discards it. A field you add takes a name, a [field type](#field-types) and a value. Save waits for a title, and Return saves except in the notes. Save in, beside Cancel, picks the vault when more than one is open.

- A template only presets fields; Add field… adds any field. Clicking the item's icon switches its kind: a field the new kind also has keeps its value, any other becomes a custom field of its type, a hidden one still hidden, and a line under the title names what was kept.
- An API key is kept as a Secret field named like a variable, such as `OPENAI_API_KEY`.
- A card or identity is tagged `Credit Card` or `Identity`, as 1Password's import writes it. The tag is kept but never shown as a chip, since the item's kind already says it.
- A Wi-Fi network's password is typed, since its router already has one; an identity has an Address row.
- A server has Host, with `server.example.com` as its example, and Port.
- A database has Engine, Host, Port, Database, User, Password, SSL mode, `DATABASE_URL` and Access. Pasting a connection string into its first row fills Engine, Host, Port, Database, User, Password and SSL mode, and the string itself is kept whole, as a Secret field named Connection string, beside them; one keypaste can't read is kept as pasted too. `DATABASE_URL` is built from the item's own fields, such as `postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}`; the form says what from, such as "Built from Host, Port, User and Password", so `keypaste run`, the shell hook and Copy as .env give the filled-in URL and it never goes stale; any other options a pasted string set, such as `authSource=admin&replicaSet=rs0`, stay at its end as written. Remove its row if you don't want it. The URL takes the user and password as written, not percent-encoded, so a database's generated password uses letters and digits only, and an item whose user or password holds a character such as `@`, `:` or `/` says under its rows that the URL won't work. Keep one Database item per database user; Access says what that user is for.
- Any item with a username, a password and a website fills in your browser. keypaste's list on a page names the matching logins of every vault unlocked in keypaste at that moment.
- When a page changed a password and several of your saved logins match its site, keypaste's own window, centred on the screen, asks Update which login?, listing each by title, username, last change and folder, with Update, Cancel and Save as new login. The page can neither draw over it nor read it.
- New login… in keypaste's list on a page opens a login in the site's vault, titled with the page's site, such as `github.com`, with the page's address as its website and the username that vault uses most, which typing replaces. The title and website come from the address your browser shows for the tab, never from the page. Save and Cancel hide keypaste again, as the browser's Unlock… does.

The generator opens as a popover under the Generate button of any password or hidden field: in New item, an item being edited, a project's variables, and New › Generate password… in the title bar. Its value shows in the clear at the top as it opens and for each new value, until you press Hide or a hiding rule hides it (the window losing focus, minimizing, closing or locking); after that a new value shows only by its eye. New value, the eye and Copy sit beside it, and a meter under it rates that value itself with KeePass's estimate, the one Security's findings use: Weak under 64 bits, Good, and Strong from 100. Password or Passphrase switches the kind. A password has a length, by slider or by number from 8 to 256, and upper case, lower case, digits and symbols as separate switches; Advanced, folded until you open it and open while anything in it is set, holds the symbols to draw from, characters to leave out, such as `0O1lI`, and at least so many digits and symbols. A passphrase has its number of EFF words, its separator, Capitalise and Add a number. Settings no password can meet say why under them and turn Use off. Use, or Return, puts the value in the field and Cancel, Escape or a click outside leaves the field as it was; either way the keyboard goes back to the field's Generate. On its own, from New, the popover offers Copy and Close.

Each value you use or copy is kept at once, and once, in the generator history of the vault in view, the 100 newest, hidden from lists, search, agents and browsers, so a password you used before saving is never lost; if keypaste can't keep it, the popover says so and the value is neither copied nor used. Keeping the password remembers the settings on the item when its password is the one the popover made and you didn't type over it, and its generator starts from them next time; a project variable's value is kept on the item that holds it, which remembers its settings the same way. An item's Details lists its Generated passwords, newest first and masked, with the eye, copy and Use, which edits the password in place with that value, for you to keep; a value made for one of its hidden fields is listed under the field's name, without Use. File › Generator history… lists every value kept, with its item and time, to reveal, copy or delete, and Clear history deletes them all after asking. Backups and synced copies keep a deleted value until they roll over, and another KeePass app shows the history as entries in `.keypaste/generated`.

### Edit an item

The item's header holds its tile, its title and, under it, its kind and vault, then the star and ⋯ at the right; Share is in ⋯. Details, closed at the pane's foot, holds what is not one of the item's fields: which agents received it, the projects it is in, where browsers fill it, and its history.

A click on a field, its name or its value, edits that field in place: a line runs under its value, with no box, and the rest of the item stays as it shows. Return, or clicking anywhere else, keeps the edit and saves it at once, as one revision in the item's history; Escape puts back what the item holds and writes nothing. A field that holds the keyboard edits with `Ctrl/Cmd+E` or Return pressed twice, the first Return copying its value; its buttons show their keys: Reveal `Ctrl/Cmd+R`, Copy ↵ and Edit `Ctrl/Cmd+E`. Edit fields… in the Item menu edits the title. If a keep can't be written, the line under the value turns red, one line under the row says why, and the field keeps what you typed. The notes take lines in a box of a fixed height, so Return starts a new line there and nothing under them moves; click away to keep them.

- **Title.** A click on the title edits it in the header. Agents' rules and a bridge's `--expose` match titles, so a new title can take an item out of an agent's view or bring it in; a line under the title says so.
- **The item's kind.** The pane shows the rows the item's kind uses, in its order, even while empty, plus any standard field the item already holds: a card has no website row, and a database's Host and Port sit above its user.
- **Plain values.** A field shown in the clear, such as Host or Email, starts with its value, so you change it without typing it again.
- **Passwords and hidden values.** A hidden value being edited shows its value, drawn with a caret you move with the arrows, Home, End or a click, so you can change one character. It has no selection, so nothing can be cut or copied out of it, and no undo, so no earlier value is kept; Escape puts the stored value back. While you edit, the window losing focus, a menu opening or minimizing hides the value, one dot per character, and leaves the edit open until you come back. A lock drops the edit and what you typed, and after the unlock one line names the field whose edit was not saved. Nothing you type is written anywhere until you keep it. At rest every hidden value shows 12 dots, whatever its length.
- **Saves and backups.** Each field you keep is its own save. The app keeps one backup copy of the vault from before its first save after each unlock, unless one was kept in the last 15 minutes, so editing field after field never pushes your earlier backups out.
- **Expires.** A database user, or any item that already expires, has an Expires date, KeePass's own expiry, which KeePassXC shows too: the item expires as that day ends, and the × clears it.
- **Database servers.** Changing a database user's Host or Port offers to move the other users on the same server with it, in the same save.
- **Custom fields.** Add field, after the last field, starts an empty row in place, its name ready to type; it starts hidden until it has a name. A field being edited shows its [type](#field-types) as a chip, and its ⋯ holds Generate, Move up, Move down and Remove. Renaming a field a project reads as a variable, or adding or removing a project tag, lists what it changes before the keep writes it; Return again writes it.
- **Delete a field.** The Delete key (Backspace on a Mac) on a field that holds the keyboard, and not being edited, asks "Delete <field>?" first. Once deleted, the notice offers Undo, and the field stays in the item's history.
- **One-time code.** Paste a site's setup key or `otpauth://` link, and the item shows the live code.
- **Tags.** A click on the tags edits them in place. A project tag such as `env:billing:prod` shows as its project and stage. The tag box offers every tag the vault's items carry.
- **Rotate.** Replaces the password with a generated one and keeps the old one in history. It changes the vault only, not the credential at its provider.

#### Field types

Each field has a type, which decides how it shows and what agents get from it. While an item is edited, a field's type shows as a chip that opens the type menu, grouped as Can be shown (Text, Web address, Email, Date, Checkbox), Asked (Secret, Note, File, Certificate) and Special (One-time code, Private key, Passkey, Reference), with an eye-off mark on those that start hidden. The types that can be shown show in the clear, a date as you write dates and a checkbox as Yes or No that a click toggles; `Ctrl/Cmd`-click on a web address opens it, and an email address has Write. Secret, Note, Certificate and Private key are masked until shown and protected in the file; a Note has Open, which shows its lines to read. A one-time code shows its current code, large, with its time left, and agents get only that code; setting one up shows the code its key gives now, so you can enter it on the site before saving. A Private key shows its kind and fingerprint, never the key, with no Copy or Reveal. A Certificate shows the name it is for and its subject, issuer, expiry and names, its expiry in the warning colour within the days Settings › General › Warn before a certificate expires sets, 30 by default, and Save a copy writes its certificates, never a private key pasted with them. A Passkey shows its site and account. A Reference shows its source as "Item › Field" with Go to field; typing `@` in a value lists other items' fields to link to. A one-time code, a Private key, a Passkey and a Reference carry one line saying what agents get from them.

A new field's type is guessed from its name and value and marked guessed until you choose one; a new field starts Secret unless it is one of the fields keypaste's templates write for values that are not secret. A field with no type, such as one KeePassXC or an import added, gets the type keypaste guesses when the vault unlocks, safe-first, so an imported vault never shows a secret it keeps in a plain field. Type and rules…, in a field's menu, shows its type, whether it starts hidden, what agents get from it and which rule decides, and changes its type. A type that gives agents more, such as a Private key made Text, is confirmed first in a sheet that names what it allows, there and at Save alike. When another app or computer gives a field a type that would let agents get more, its row says agents still get it as the earlier type, with a button to confirm the new one.

The types and the fields' order are kept in the item as keypaste's own data, which KeePassXC keeps and ignores; every value stays an ordinary KeePass field, so KeePassXC and other KeePass apps read and change it as before. A plain type holds only while the field keeps the value keypaste last wrote: a field another app changed, deleted and re-added, or brought back by restoring a revision that app made without keypaste's data, as KeePassXC 2.7.12 on a Mac makes them, shows masked again until you set its type.

### Delete and undo

Delete moves an item to the vault's Trash, which KeePassXC reads as its Recycle Bin. Restore puts it back. Delete forever and Empty Trash each ask first in a sheet naming up to three of the items that go, with Cancel holding the keyboard. A vault that has used Trash, holds keypaste's own records or has an item left out of Security's checks is saved as KDBX 4.1, which KeePassXC 2.7 and KeePass 2.48 and later read.

Edit › Undo (`Ctrl/Cmd+Z`) reverses the last delete, a field's included, or duplicate, until the next write. An edit is undone through its history.

### Restore an earlier version

Show history, in the item's Details or the Item menu, shows the item's history in the item pane in place of its fields, with Back to fields in its header: its earlier revisions by when each was saved and what it holds that the item doesn't now, each with Restore while it is pointed at or chosen, which keeps the version it replaces too. Choosing one shows a card of those fields, each its label at the left and the old value at the row's end; an old password shows by its eye, and its copy icon or Copy copies it, clearing the clipboard as every copy does. Restore this revision, under the card, makes it current. As in KeePass, the item becomes that revision whole, so attachments and fields added since are dropped. The title stays, since a revision holds values and the title is how agents and references find the item; a click on the title changes it back.

### Share an item

The share button beside an item's star, or Share… in its menu, makes a link that opens a set number of times, and File › Open share link… opens one sent to you. [Share links](share-links.md) covers both and the keypaste account that making a link needs.

<a id="terms-of-use"></a>

### Terms of use

keypaste's online services, keypaste accounts, share links on keypaste.com and crash reports, have terms of use. keypaste asks for them the first time you use one: sending a sign-in link, making a share link on keypaste.com, or turning Send crash reports on. Read the terms opens them in full; Agree accepts them and goes on, and Cancel sends nothing. One agreement covers every service until the terms' date changes, and the app and the CLI keep it in `app.toml`, so agreeing in one is agreeing in the other. A share to your own service with `--endpoint`, and opening a link someone sent you, ask nothing.

### Copy and select values

An item's pane reads as Passwords on a Mac does: its tile and title centred, then a card of rows, each its label at the left and its value at the row's end, with its copy icon, and a hidden value's eye, at the row's end while you point at the row or the keyboard is in it. Username, password, one-time code, website, notes and when it was modified share the first card, with the fields the item's kind adds in that kind's order, such as a card's Cardholder name, Number, Expiration date and Security code, or a database's Engine, Host and Port above its user and SSL mode, `DATABASE_URL` and Access below its password; Security's verdict on the password, weak, reused, expired or strong, is a card under it with Change password…; a database user's item has Users on this server, every Database item with the same engine, host and port, each opening with a click, and Add another user…, which starts a Database item with the server's connection and its user and password blank; fields you added yourself have their own card, Custom fields; attachments, tags, agent access, projects, where browsers fill it and History share the last, each with at most one quiet action, such as Save… or Show history.

An item's username, website, when it was modified and expires, and every value shown in the clear are text you select as in any text view: a click places the insertion point and copies nothing, a double-click takes a word, a triple-click the line or paragraph, a drag what it passes over, and Shift with the arrows, Home and End extends the selection from the keyboard; Copy copies a selection through the clipboard that clears itself. `Ctrl/Cmd`-click on the website, or Open website in its context menu, opens it in your browser. Fields keypaste's templates write for values that are not secret, such as Host, Port, Database, Engine, SSL mode, Access, Network name, Cardholder name, Expiration date, Public key, First name, Last name, Email, Phone and Address, show in the clear while unprotected, as does any field whose [type](#field-types) is plain. Every other custom field is masked, protected or not, since imported KeePass items often keep a secret in an unprotected field. Passwords, notes and other hidden values are never selectable. A custom field's Generate, Type and rules… and Remove are in its context menu and the Item menu's Field submenu, an attachment's Replace and Remove in its own. A shared link's fields, once opened, read the same way.

### Import from another app

File › Import… opens a sheet that asks what you are importing, a KeePass file or another app's export from 1Password, Bitwarden, LastPass or KeePassXC, and which file; for an export it warns that the file holds every secret in plain text. Continue opens the KeePass file's dialog or previews where each item will land ([Import](import.md)).

<a id="projects"></a>
<a id="environments"></a>

## Projects

Projects lists the vault's projects in a column, as All items lists items: each one's tile, its name, and a line such as "3 stages · ~/code/acme-api", with a search above them. Choose one to see it beside the list, or, in a narrow window, in its place with a way back. Inside a project, pick a stage, such as `dev` or `prod`, and everything you do goes to it. The screen manages values; `keypaste run` and the shell hook run your programs with them.

- **New and Import.** On Projects, `Ctrl/Cmd+N` and New › Project… name a new project, and New's menu also offers Import .env…, which names a new project and brings a `.env` into it, whatever else the list holds. With no projects yet, the empty list offers the same two. File › New project starts the same form; a new project is listed and open at once, and its first variable saves it in the vault.
- **Unmatched IDs.** When a variable's field or the project's tag was changed in another app in a way keypaste cannot match back on its own, such as two fields of one item renamed at once, a quiet notice over the foot of the project names it and what settles it: rename it back there, or copy its reference again. A reference by that variable's ID is refused until then ([kp:// references](references.md#variable-ids)).
- **Rename and delete.** A project's ⋯ menu, its row's context menu and the Project menu in the menu bar offer Rename project… and Delete project…. Rename shows what it changes, the `env:` tags and its own group `env/<name>`, and offers to update its folder's `.env.keypaste`, sealing it again when its seal held. Delete says exactly what happens first, such as "2 items move to Trash: env/acme-api/DATABASE_URL, env/acme-api/STRIPE_KEY." and "'Stripe' stays, untagged.": its own items go to Trash, from where they come back with the project, and every other item tagged into it keeps everything but those tags.

- **Variables.** The stage is one card of an item's rows: each name at the left and its masked value at the row's end, with the eye and copy icon an item's field has. The eye shows a value on a face as wide as it until you hide it, and the copy icon copies it through the clipboard that clears itself; the icon turns to a check, as an item's does, and the clipboard's toast counts down. A row flags "Missing in prod" or says "Same as staging", and names the item it lives on only when that is not the item most of the stage's values are on. Its context menu, or Project › Key in the menu bar, copies its value; copies its reference, the `kp://<project>/<stage>/<NAME>?id=<variable ID>` line a run resolves to that field even after a rename, which holds no value and shows when you point at Copy reference ([kp:// references](references.md#variable-ids)); edits its value in place, where the row becomes an edged input with Generate, Cancel and Save, or removes it, which the row asks about first. The last row adds a variable in the same inputs.
- **Add a variable.** The last row has a Name and a Value. The Name becomes a variable's name as you type it: letters in capitals, a space or a dash as `_`, a leading digit after `_`, anything else left out, so nothing typed is refused; typing `=` moves on to the Value. The Value is masked, with Generate beside it, and the Type menu gives the variable a type, guessed from its name and value unless you choose one. Return saves and Escape cancels. A new name is saved at once as its own item, `env/<project>/<NAME>`, titled with its name and tagged into the stage; a name the stage already has, or one on an item other stages read, shows what changes first, such as "also changes dev". A name keypaste won't keep, such as `URL`, says why under the row when you press Save.
- **Paste.** Paste `NAME=value` lines or a whole `.env` into the Name, or anywhere in the card with Ctrl/Cmd+V; Project › Paste .env pastes from anywhere. Before anything is saved it lists each name as new, replaces the current value, unchanged or refused, and which other stages change with it; no value is shown. A pasted name keeps its case, so `api_url` stays lower case. A paste into the Name that is neither lines nor a name in capitals goes to the Value, since it may be a secret. Save writes every name that is not refused. You never choose an item: a new name becomes its own item, with the type the review names, guessed from its name and value, and a name the stage already has is written where it lives. Where one other item's field already holds a pasted value, the review offers Link to, which stores a reference to that field rather than a copy.
- **Copy ▾.** Copy as .env puts the stage's values on the clipboard as a `.env`, through the clipboard that clears itself, and asks first for a protected stage such as `prod`. Copy references copies the `kp://` lines, each with its variable's ID, which hold no value and are safe to share. Copy run command copies `keypaste run --stage <stage> <project> -- npm start` for a terminal, with `--vault '<this vault's path>'` when this vault isn't the one chosen for the terminal or another open vault has a project of the same name. When the vault's path or the project's name holds characters a terminal could run or change, the app offers no command and says why.
- **Items in each stage.** ⋯ › Items in each stage adds or removes another item's stage tag, after naming what changes. On such an item only fields named in capitals are variables; a lower-case variable, such as `api_url`, counts only on the item titled with its name.
- **Stages.** Add stage… in ⋯ adds one. Double-click a stage's tab, or choose Rename stage… in its context menu or ⋯, to rename it in place: the name turns lower case with dashes as you type, Return saves and Escape cancels. Before saving it says what changes: the items whose `env:<project>:<stage>` tag moves to the new name, and whether the stage becomes or stops being protected, as renaming `prod` to `qa` does. It offers to update the folder's `.env.keypaste` references, and a terminal allowed to load the old stage asks again. A name another stage has is refused, and `dev` keeps its name, since it is the stage a command uses when it names none.
- **`.env` files.** ⋯ › Import .env… takes a `.env` from anywhere, whatever its name, through the same checks as `keypaste project import`, opening in the project's folder. On a Mac the dialog shows hidden files, so `.env` is listed; elsewhere ⋯ › Import from folder… takes the folder and offers its `.env` and `.env.*` files, and on Linux the menu says Ctrl+H shows hidden files in the dialog. The review shows each name, the item and stage it goes to, such as `DATABASE_URL` → field on acme-api · dev, and what git says before anything is written, with a Stage menu: the stage in view, or one the file's name says, so `.env.staging` goes to `staging` and `.env.production` to `prod` where the project already uses `prod`; New stage… names one, made by the import. Changing it updates the list. Then **Import and keep the file** saves the values and leaves the file exactly as it is, or **Import and convert to references** saves the values and replaces the file with `.env.keypaste`, the steps below, which Undo import puts back. A different `.env.keypaste` already beside the file leaves only Import and keep the file. Dropping a `.env` on the window opens the same review, and so does Import as variables in the menu of an item whose notes or `.env` attachment hold a `.env`. ⋯ › Export .env.keypaste… writes the project's sealed file, which names the project and holds no value or stage, and allows that folder on this computer.

### The project's folder

A project's folder is one holding its sealed `.env.keypaste`, which ⋯ › Export .env.keypaste…, Import and convert to references or `keypaste project use` writes. Under the project's name the app says whether that file's seal holds, with Seal or Seal again when it doesn't, and Folders allowed on this computer lists each folder this computer allowed to use the project, with Remove. A folder loads `dev` unless `keypaste stage` or `--stage` chooses another; no folder keeps a stage of its own.

The first time you unlock a vault after updating from 1.0.0, the app moves the folders 1.0.0 linked to that vault's projects into sealed files and allows them on this computer, then shows what it did, once: the folders sealed, each folder that loaded another stage than `dev`, through its saved stage or its old references, and loads `dev` now, the folders it left as they were and why, such as a file naming another project or holding item references, and those waiting for another vault's unlock. A folder whose old file it sealed keeps that file beside the new one as `.env.keypaste.1.0.0`, and 1.0.0's list stays as `projects.json.1.0.0` in keypaste's folder for one release. 1.0.0 can't read the new files, so to go back to it, rename `projects.json.1.0.0` to `projects.json` and each `.env.keypaste.1.0.0` back to `.env.keypaste`, and remove the `.env.keypaste` files that hold only a project line and seal.

When the folder holds a plain `.env` with names the stage doesn't have, a banner says how many and offers Import…, into the stage in view unless you choose another. It first lists each name and what importing does to it, never a value, and what git says: that git tracks `.env`, so its values are in the repository's history and should be rotated. Whether git ignores `.env.keypaste` doesn't matter: the sealed file works either way. Then it offers the same two choices. Import and convert to references, stopping at the first step that fails:

1. saves the values to the stage;
2. writes `.env.keypaste` beside it, the project's sealed file that loads the stage chosen at run time, never over a different one already there; it has its own name so a tool that reads `.env` directly never loads it;
3. adds `.env` to the folder's `.gitignore`, inside a git repository;
4. removes `.env`, only if it still holds what keypaste read; one changed since is kept, and the screen says so.

Removing the file does not overwrite the disk or reach backups or git history. Not now hides the banner until you open the project again.

A conversion can be undone: Undo import on its toast, or ⋯ › Undo import… on the project, for 7 days, until the folder's next conversion. It first lists what undoing does, writing nothing: it puts `.env` back exactly as it was, byte for byte with its permissions, removes the `.env.keypaste` the conversion wrote and takes the line it added out of `.gitignore`, removing a `.gitignore` it created. Each is undone only while it is as the conversion left it; a file changed since stays as it is, and the list names it. A box, off until you tick it, also removes the variables the conversion added, listing them; only those still on their item with the value it wrote are offered, a variable changed since is named and stays, and one it replaced keeps its new value. Undoing needs the vault: the original `.env` is kept in it, protected, as an entry in `.keypaste/imports` that another KeePass app shows, never in keypaste's folder or the project's. It is bound to this computer, so another computer syncing the vault never offers it. Undoing or the folder's next conversion deletes it, and once its 7 days end it is gone from memory at the next unlock and from the file at the next save; backups and synced copies keep it until they roll over. The undo touches only those three files in the converted folder, refusing one that leads outside it through a link, and takes the line out of `.gitignore` in place, so its permissions and a link to it stay. On Windows the restored `.env` gets the folder's permissions rather than its original ACL.

### Run a program with a project's variables

The app doesn't start programs. In a terminal, `keypaste run <project> -- <command>` starts one with the stage's variables; while the app has the vault open, it asks the app instead of opening the vault, so you type no password, and Activity lists the run. With its input piped, as in a script, it opens the vault itself and reads the master password from the pipe. The app asks before releasing the variables to a command run in a terminal, every time.

An attachment of a project's item named like a variable, such as `SSH_KEY`, is a file variable: the command gets the path to its content, which keypaste serves from memory while the command runs, as an in-memory file on Linux and a pipe on macOS and Windows. Nothing of it is written to disk, and the path is gone once the command ends. The command can open the path as often as it likes, one open after another. A pipe has no size and can't be seeked or mapped into memory, so a tool that needs that, needs the file after the command ends, or writes back to it can't use a file variable on macOS or Windows; save the attachment yourself with `keypaste get <item> --attachment <name> -o <file>` for it. The shell hook doesn't load file variables.

Settings › General shows the shell hook's line for your shell, such as `eval "$(keypaste hook init zsh)"`, with Copy; on a Mac or Linux, until a terminal can run `keypaste`, it says so and offers Link first, and shows the line once the command is linked. Add it to your shell's file once; keypaste never edits it. Then entering a project's folder in a terminal loads its stage into that terminal while keypaste is unlocked, after you allow it once for that terminal. A protected stage never loads on its own.

The values go into that terminal's environment, so everything run there can read them. Locking the app, by hand or when idle, or quitting it unloads them at that terminal's next prompt: a terminal waiting at its prompt keeps them until you press Enter, and programs it already started keep their copy. A lock doesn't reach a program `keypaste run` started either; it keeps the variables it was given.

## Answer an agent's request

When an agent asks, a card shows who is asking and what, the item, what keypaste checked and, apart from it, the agent's own words, marked not verified. The answers sit in one row.

| Answer | What it does |
|---|---|
| Deny | Refuses; works at once, as does `Escape` |
| Allow once | Releases this one value. Other cards name their own one-time answer, such as Run once, Save or Pair |
| Always allow | For an agent with a name: keeps allowing that field to that agent. By default it lasts until the vault locks, held in memory only, and also ends when keypaste quits or any of that agent's rules changes; where Agents › Every agent makes it last until you remove it, it lasts until you remove it on the agent's page |

One quiet line under the answers says what Always allow keeps and how long; Every agent's Always allow lasts chooses Until the vault locks, the default, or Until I remove it, and a change applies only to answers given afterwards. Answers kept before keypaste 1.0.1 stay until you remove them.

While an agent holds an Always allow that lasts until the vault locks, a strip at the window's foot says so, such as "Claude Code has access until lock", with Review, which opens the agent in Agents, and End, which ends those answers at once. End leaves the agent's saved rules, which last until you remove them; when it has some, the strip counts them, such as "+ 2 saved rules", beside Review. With several agents the strip says how many and Review opens Agents.

Several waiting requests show one card at a time, saying which it is, such as "2 of 3", with arrows to step through them; each request's 45 seconds start when its card first shows. A card that runs out of time says "Expired, nothing was given" until you dismiss it.

A click on an allow works once the prompt has focus; Return and Space wait a second. The [search shortcut](#search-from-any-app) brings a waiting prompt forward the same way, with nothing focused. [Approvals](approvals.md) owns the prompt, what each answer keeps and the log.

## Set up agents

Agents lists the AI tools on this computer and the agents that asked this vault recently.

- **Connect an AI tool.** In Agents, the + (Connect an AI tool…) opens the Connect sheet: the tools found on this computer, once a terminal runs keypaste a setup prompt that has an AI tool preview its own setup for you to run, and under Set it up by hand the name and server entry for any other tool. A tool's Connect… leads with Add it for me, says what it changes, and writes nothing until you press it; its entry to paste yourself is under Set it up by hand ([MCP setup](mcp-setup.md)). With more than one vault, Connect also asks which vaults the tool can reach: All vaults, the default, "Including vaults you add later.", or Only these, which lists the vaults to tick.
- **Choose which vaults a tool reaches.** A connected tool's Rules start with Vaults: All vaults, or the names of the vaults it reaches. Change… opens Vaults <tool> can reach with the same two choices, and Save rewrites the tool's configuration as Connect does, keeping its backup, so you don't connect it again; a tool that reads its configuration only at launch says to restart it. A tool connected before All vaults shows Only these with its vaults ticked, and nothing changes until you save. Every request from any of those vaults is still asked about or settled by the agent's settings, and logged. With `KEYPASTE_HOME` or `KEYPASTE_APPROVER` set, All vaults can't be chosen, and the sheet says why.
- **Choose what every agent gets.** Every agent, at the top of the Agents list, holds the rules every agent follows until you add an exception on its own page: under Can see, hosts and references; under When it asks, Ask, Allow or Block for each field type; More specific rules, which sets a rule for a type or every type at a chosen agent, this vault or every vault, and a project, and lists each such rule with Remove, the most specific deciding; Always allow lasts; and under Commands, May run commands, off by default. Turning it on asks you to confirm first with Let agents run commands, and each run is still asked. An Allow is confirmed the same way.
- **Choose what an agent gets.** On an agent's page, When <agent> asks, such as When Claude Code asks, is one menu: what Every agent sets, marked as the default, Ask every time or Block, for every type at once. Per type… opens a menu for each field type, which also offers Allow without asking; it opens by itself when the agent's types differ, and the one menu then says Varies by type. An Allow, or a default that is Allow, is confirmed before it holds. May run commands offers Every agent's choice, marked as the default, such as Off (default), then Off and On for this agent alone. Change for every agent opens Agents › Every agent. Rules are kept on this computer, not in the vault ([agents' rules](policy.md)).
- **See what happened.** Security › Activity log shows the audit log, also reached from an agent's Recent use, newest first, one line each: when, such as Today 09:38, who acted, with the agent mark for an agent, and one sentence of what happened, the values and where they live in monospace and what came of it, such as "Requested DATABASE_URL in env/acme-api · Allowed once". Pressing a line opens keypaste's account of it with the full time. The line above says whether the history is intact and how many entries it holds since when, and Check history checks the chain. Three menus narrow it: Everyone, or Agents, Your browser or You; All items, or one item the log names; and All events, or Denied. Your browser's lookups, which list a page's logins by name and release no password, are listed under Your browser alone, and elsewhere the line above the table counts them. After 30 days, a day of lookups reads as one line, such as you, in Chrome on studio, 14 lookups, as an agent's do; fills keep their own lines. A record the hash chain does not vouch for says Edited and is never hidden. `keypaste log` reads the whole log at any time.

## Review security findings

Security, at the sidebar's foot, lists Findings, Shared links and the Activity log, each opening in the item pane. Findings lists what needs attention, never by value. A weak, reused or expired password, or an item about to expire, is listed as Items lists it, with its icon, its title and why it is flagged, and pressing its row opens the item. The line under Findings' heading says the checks run on this computer, with Learn more under it.

- keys left in notes
- weak, reused, expired and soon-expiring passwords
- a vault whose password protection is weaker than keypaste's
- a conflicted copy a sync tool left beside the vault
- a field whose type keypaste guessed and that an agent now gets without asking, naming its type and which agents; pressing it opens the item to change the type, and Confirm keeps the type and ends the finding

Each finding offers its fix on its row while the pointer or the keyboard is on that row, and in the row's menu, and keypaste changes nothing unasked. Change password… on a weak password opens the item to edit with the generator open, and Save keeps the old password in history. Move to a field writes a note's key to a Secret field. Strengthen upgrades the vault's protection once you confirm that KeePass before 2.35 can no longer open it, and keeps a copy of the file as it was. On a weak password, Leave out of checks leaves its item out of Security's checks, a mark kept in the vault that KeePassXC's reports also read, so every computer and KeePassXC agree; the item's reused and expired findings are left out with it. Left out of checks lists every such item, each with Put back, as does Include in Security's checks in the item's ⋯ menu. Dismiss on any other finding hides it on this machine. A weak password dismissed on this machine by an earlier keypaste moves onto its item once, at the first check after the update, and Security says which items it left out.

<a id="editing-your-vault"></a>

## Working beside the CLI and KeePassXC

The app and the CLI write through the same core, so a fresh `keypaste` command reads the app's saved change. A form open in the app saves only the fields you changed, so the last save of a field wins and the other stays in history.

While the app has the vault open, CLI commands that edit it send their change to the app, which saves it once you allow it. `keypaste unlock-methods`, `import` and `share` are refused instead: make the change in the app, or run `keypaste lock` first.

When another program such as KeePassXC or a sync tool saves the vault, the app merges that save within a minute. Where both changed the same field, the newer version wins and the other goes to history. If the other program changed the password or key file, the app locks and you unlock with the new ones.

### A vault an earlier keypaste used

The first time keypaste 1.1.0 or later unlocks a vault keypaste 1.0.2 or earlier used, it asks first, since those versions don't know field types: update keypaste on every device that uses the vault, then choose Upgrade now, or Not now to leave the vault locked and unchanged. The upgrade gives every field a type, Hidden and Multi-line fields becoming Secret and Note and a field without one taking the type keypaste guesses, safe-first, and moves each variable on a project's `.env` item to an item of its own. A notice then says what changed, with Show backup. A vault only another program saved is upgraded without asking, and a vault a newer keypaste upgraded is refused with "update keypaste".

### Backups

The first save after each unlock copies the vault into `<vault>.backups` beside it, keeping recent, daily and weekly copies. A save that upgrades a vault an earlier keypaste used, leaves out another program's data, or replaces a KDBX 3 file with KDBX 4, keeps the file it replaced apart from those, named with `.kept`, until the first save after four weeks, and says where. Every save checks what it wrote before replacing the vault.

Copies beside the vault do not survive losing the disk. Settings › This vault › Export an encrypted copy writes the vault to a new file; keep one on another disk. File › Export… opens a sheet naming the vault and its count, and its Export… leads into the same save dialog.

### Restore a backup

1. Select the vault on the unlock screen and choose File › Restore a backup….
2. Choose a copy by when it was taken.
3. Type the master password that copy was made under, and choose its key file.
4. Restore replaces the vault with that copy, keeping the replaced file as a backup.

Close KeePassXC first: it does not notice a restore. A backup cannot recover a forgotten master password or a lost key file.

### Change the master password, key file or YubiKey

Settings › This vault › Unlock methods lists each way the vault unlocks, the master password, a key file and a YubiKey, with what it is now and its own Change…, which opens that method's form in place under the list. It asks the current master password first.

- Earlier copies in `<vault>.backups` still open with the old password and key file. Delete them if those were exposed.
- A lost or broken YubiKey locks the vault, unless a second key holds the same secret in the same slot, which YubiKey Manager makes and keypaste cannot.

## Lock and settings

The vault locks after thirty minutes without keyboard or mouse input; Settings accepts one minute to eight hours, and idle locking cannot be turned off. An agent's request never counts as activity. `Ctrl/Cmd+L` and Lock in the menu bar or tray icon's menu lock at once, so does quitting, and Settings can also lock on minimize.

The first time you close the window, keypaste asks once: "Keep keypaste running in the menu bar so agents can ask?", or in the tray on Windows and Linux, with Keep running and Quit when closed. Keep running is chosen for you, or, if you used an earlier version, what closing did for you then; Done keeps your answer, and Escape leaves the window open and asks again at the next close. Settings › General changes it later as Keep in menu bar, or Keep in tray. Where Linux shows no tray icon, closing quits and nothing is asked. Closing the window with Keep in menu bar, or Keep in tray, on leaves keypaste running with your vaults unlocked: agents are still answered, until a lock. On a Mac the Dock icon stays while a vault is unlocked, so the Dock and ⌘Tab still reach keypaste. With the setting off, closing the window quits.

On Windows and Linux, Minimize to tray, off by default and available while Keep in tray is on, puts the window in the tray instead of the taskbar when you minimize it; the tray icon's Open brings it back. While an agent's prompt or a request in Waiting to unlock waits for you, minimizing leaves the window in the taskbar. On a Mac, minimizing goes to the Dock, as for other apps.

Locking refuses waiting and later agent requests until you unlock. Values already released to an agent, a terminal or the clipboard are not recalled. [SECURITY](../SECURITY.md) states the memory and clipboard limits.

Locking a vault also ends every Always allow kept until it locks; another open vault keeps its own.

Settings also holds Open keypaste at login, the [search shortcut](#search-from-any-app), crash reports and where backups are kept. Send crash reports stays off until you turn it on and agree to the [terms of use](#terms-of-use).

### Files it keeps

The app keeps this computer's settings in `~/.keypaste` (or `KEYPASTE_HOME`), beside the audit log and the agents' rules for each vault in `agents/`. None of it travels with the vault. [Files and environment variables](files.md) lists each file.

## Keyboard shortcuts

Every command is also in the menus.

| Keys | Action |
|---|---|
| `Ctrl/Cmd+1` … `4` | Items, Agents, Security, Settings |
| `Ctrl/Cmd+F`, `Ctrl/Cmd+K` | Search |
| `⌃⌘K` on a Mac, `Alt+Shift+K` elsewhere, in any app | The window, on the search ([Search from any app](#search-from-any-app)) |
| `Return`, `Shift+Ctrl/Cmd+C`, `Ctrl/Cmd+T` in the search the shortcut opened | Copy the chosen item's password, username or one-time code, and step back to the app you were in |
| `Ctrl/Cmd+Return` in the search | Copy the chosen suggestion's password |
| `Ctrl/Cmd+N` | New item |
| `Ctrl/Cmd+C` | Outside a text field, or in the search with none of its text selected, copy the chosen item's password |
| `Shift+Ctrl/Cmd+C` | Copy the chosen item's username |
| `Ctrl/Cmd+T` | Copy the chosen item's one-time code |
| `Down`, `Up`, `Return` in the search | Choose the next or previous match, or the first |
| `Ctrl/Cmd+O` | Open a vault |
| `Ctrl/Cmd+L` | Lock |
| `Ctrl/Cmd+W` | Close the window; vaults stay unlocked until they lock |
| `Ctrl/Cmd+Q` | Quit |

<a id="removing-keypaste"></a>

## Removing keypaste

Help › Uninstall keypaste…, which also works from the unlock screen with every vault locked, lists what keypaste added to this computer and removes it once you agree: keypaste in each AI tool, browser fill in each browser, the keypaste command's link, Open at login, on Windows keypaste's Windows Hello key, on Linux the handler for `keypaste:` links and the AppImage's entry in the applications menu with its icons, and on a Mac the Touch ID keys an earlier keypaste left in the keychain, under any `KEYPASTE_HOME`, if it quit unexpectedly. It removes only what keypaste wrote: a login entry, link handler or menu entry you wrote yourself at keypaste's place is listed as left alone. Where Settings once moved another `keypaste` aside to link its own, it puts that one back. It says what it couldn't remove or check, and then quits; a Windows Hello or Touch ID key it couldn't check is listed as left, since it opens nothing alone. Browser fill is removed rather than turned off, so installing keypaste again sets it up again. Once it finishes, an AI tool, a terminal or a browser no longer starts keypaste until you open it yourself. From a terminal, quit the app first and run `keypaste uninstall`, which lists and removes the same things, Touch ID keys through the app installed with it, and asks once, or not at all with `--yes`; it exits 2 when anything is left or couldn't be checked, a key aside. It ends by naming the command that removes keypaste the way it was installed, such as `sudo apt purge keypaste`.

[Uninstall keypaste](help/uninstall-keypaste.md) gives the steps for each way of installing keypaste, in order, and what stays.

### When the app is already gone

Without the app, remove each part by hand. First take keypaste out of each AI tool: in its own settings, or with `keypaste setup --remove` if you kept the command. Each step below removes a file only while it holds what keypaste writes, so one of your own at the same place stays.

On macOS, turn keypaste off in System Settings › General › Login Items if it is still listed, delete the LaunchAgent an earlier keypaste wrote, the link at `/usr/local/bin/keypaste` only while it names an app bundle's `keypaste`, putting back what Settings moved aside, and keypaste's file in each browser's `NativeMessagingHosts` folder:

```sh
agent=~/Library/LaunchAgents/com.keypaste.app.plist
grep -q '<string>com.keypaste.app</string>' "$agent" && grep -q '<string>--background</string>' "$agent" && rm "$agent"
case "$(readlink /usr/local/bin/keypaste)" in *.app/Contents/MacOS/keypaste) sudo rm /usr/local/bin/keypaste ;; esac
[ -e /usr/local/bin/keypaste.keypaste-backup ] && [ ! -e /usr/local/bin/keypaste ] && sudo mv -n /usr/local/bin/keypaste.keypaste-backup /usr/local/bin/keypaste
for f in ~/Library/Application\ Support/*/NativeMessagingHosts/com.keypaste.browser.json ~/Library/Application\ Support/*/*/NativeMessagingHosts/com.keypaste.browser.json; do grep -q 's browser fill"' "$f" 2>/dev/null && rm "$f"; done
```

On Windows, after deleting the desktop ZIP's folder, delete Open at login's value while it is keypaste's, each browser's key while it names keypaste's own manifest, the folder of those manifests, and keypaste's folder in `%LOCALAPPDATA%` once it is empty:

```powershell
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ((Get-ItemProperty $run -Name keypaste -ErrorAction SilentlyContinue).keypaste -like '"*" --background') { Remove-ItemProperty $run -Name keypaste }
$manifests = "$env:LOCALAPPDATA\keypaste\NativeMessagingHosts"
'Google\Chrome', 'Chromium', 'Microsoft\Edge', 'Mozilla' | ForEach-Object {
  $key = Get-Item "HKCU:\Software\$_\NativeMessagingHosts\com.keypaste.browser" -ErrorAction SilentlyContinue
  if ($key -and $key.GetValue('') -like "$manifests\*") { Remove-Item $key.PSPath }
}
Remove-Item -Recurse $manifests -ErrorAction SilentlyContinue
if (-not (Get-ChildItem "$env:LOCALAPPDATA\keypaste" -Force -ErrorAction SilentlyContinue)) { Remove-Item "$env:LOCALAPPDATA\keypaste" -ErrorAction SilentlyContinue }
```

On Linux, delete the autostart entry, `~/.local/bin/keypaste` only while it is the script Settings wrote, putting back what Settings moved aside, the handler for `keypaste:` links and its default, the AppImage's menu entry and its icons, and keypaste's file in each browser's `NativeMessagingHosts` folder:

```sh
config="${XDG_CONFIG_HOME:-$HOME/.config}" data="${XDG_DATA_HOME:-$HOME/.local/share}"
grep -q 'Comment=Starts keypaste locked in the tray' "$config/autostart/keypaste.desktop" && rm "$config/autostart/keypaste.desktop"
grep -q 'wrote this; a newer keypaste re-points it' ~/.local/bin/keypaste && rm ~/.local/bin/keypaste
[ -e ~/.local/bin/keypaste.keypaste-backup ] && [ ! -e ~/.local/bin/keypaste ] && mv -n ~/.local/bin/keypaste.keypaste-backup ~/.local/bin/keypaste
grep -q 'Comment=Opens keypaste share links and sign-in links' "$data/applications/com.keypaste.app.links.desktop" && rm "$data/applications/com.keypaste.app.links.desktop"
sed -i '/^x-scheme-handler\/keypaste=com\.keypaste\.app\.links\.desktop;*$/d' "$config/mimeapps.list"
grep -q '^TryExec=.' "$data/applications/com.keypaste.app.desktop" && grep -qx 'Comment=AI agents get your secrets only when you say yes' "$data/applications/com.keypaste.app.desktop" && rm "$data/applications/com.keypaste.app.desktop" "$data"/icons/hicolor/*/apps/com.keypaste.app.*
for f in ~/.mozilla/native-messaging-hosts/com.keypaste.browser.json "$config"/*/NativeMessagingHosts/com.keypaste.browser.json "$config"/*/*/NativeMessagingHosts/com.keypaste.browser.json; do grep -q 's browser fill"' "$f" 2>/dev/null && rm "$f"; done
```

## Build it from source

Install the .NET SDK that `global.json` selects, then:

```
dotnet restore keypaste.app.slnx --locked-mode
dotnet build   keypaste.app.slnx -c Release
dotnet run --project src/Keypaste.Desktop -c Release
```

If a build fails with `Access to the path 'artifacts\...' is denied`, close the app and rebuild with `-nodeReuse:false`.

<a id="checking-a-build-by-hand"></a>

What CI does not yet observe on a desktop, which a person can check by hand and no release waits on, is in [desktop-checklist](desktop-checklist.md).
