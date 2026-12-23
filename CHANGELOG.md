# Changelog

What changed in each keypaste release, newest first. Downloads are at `https://dl.keypaste.com/v<version>/`, with checksums and source. [RELEASE](docs/RELEASE.md) lists supported platforms and how to verify a download, and [SECURITY](SECURITY.md#supported-versions) lists which versions are supported and the known defects of older ones.

Each version groups its changes the same way: **Security**, **New**, **Improved**, **Changed**, **Removed** and **Fixed**. Changed and Removed hold what may need you to do something, such as update a script.

## Unreleased

Headed for 1.1.0. A field's type now decides what leaves keypaste on every path, agents' rules are set by type, and each project variable is an item of its own. **Update keypaste on every device that uses a vault before this version first unlocks it:** keypaste 1.0.2 and earlier don't know field types, and release private keys and one-time-code setup keys under their old rules.

### Security

- **Closed forms:** A New item form, an item's edit and a one-time code keep nothing of what they held once you close them or the vault locks: the title, username, website, host, key name, notes, custom fields, pasted lines and the last code.
- **One-time code setup keys:** In keypaste 1.0.1 and 1.0.2, a custom field typed One-time code under a name other than `otp`, such as `GITHUB_2FA`, gave its setup key, from which every later code can be made, wherever its value was read: to an agent that asked for it, to any agent unasked under a custom fields Allow, and to `keypaste run`, `{S:}` placeholders, share links, `keypaste get --field` and `show --reveal`. Every path now gives only its current code. If an agent could reach such a field, set the one-time code up again at its site ([SECURITY](SECURITY.md#supported-versions)).
- **Field types on every path:** A field's type now decides what leaves keypaste wherever a value is read: agents' requests, listings and suggestions, `keypaste run` and the shell hook, `kp://` references, `{S:}` placeholders, auto-type, share links, a project's export and `.env` copy, and `keypaste get` and `show --reveal`. A one-time code gives only its current code, and a Private key or a Passkey gives nothing unless a rule naming it, confirmed in the app, allows it. A File reaches only a run or an agent that asks for it. A field with no type counts as Secret.

- **Hide keypaste from screen capture, on Windows:** Settings › Locking and privacy › Screen has Hide keypaste from screen capture, off by default, on Windows 10 version 2004 and later. With it on, keypaste asks Windows to exclude its windows and popups from supported screenshots, recordings and screen sharing. If Windows refuses, a warning appears and the setting shows an error until the problem clears. Other capture methods can still show revealed values, including every secret shown in Edit. The setting is unavailable on macOS and Linux.

- **Locks when the computer sleeps or its screen locks:** Every open vault now locks as the computer goes to sleep and when its screen locks. Settings › Locking and privacy has a switch for each, Lock on sleep and Lock when the screen locks, both on. Touch ID, Windows Hello or your password opens the vault again as after any lock of your own. On Linux the lock with the screen works only on a desktop that reports its screen lock, and keypaste can't tell which do: the switch can show where nothing is ever reported.

- **Revealed values hide by themselves:** A value you reveal is hidden again after a minute, where it stayed until you left it or keypaste locked. Settings › Locking and privacy › Hide a revealed value after sets 15 seconds to 5 minutes, and the same time masks an item left open in Edit.

- **Choose when copies clear:** Settings › Locking and privacy › Clear copied values after sets how long the app leaves a copied value on the clipboard, 10 seconds to a minute. It stays 15 seconds until you change it, and `keypaste get` keeps its own `--timeout`.

- **One waiting line for every card:** Every request that asks you, an agent's, a terminal edit's, `keypaste run --session`'s or a paired browser's, now waits its turn in one line of at most twelve, three from each asker, and the rest are refused as busy, so a looping client holds at most three places. A request's 45 seconds start when its card first shows, so time spent waiting never counts against it. A browser's request goes ahead of those still waiting, and the shell hook never waits. A card that runs out of time, or whose asker gives up, stays saying "Expired, nothing was given" until you dismiss it, so the next card never appears under a click aimed at it. A card's window title no longer names a vault, since other programs can read window titles; the card itself still does.

### New

- **Generate password from the keyboard:** On a Mac, `Opt+Cmd+G` opens the generator, as New's menu and the menu bar icon's menu show it.
- **Duplicate from the keyboard:** `Cmd+D` on a Mac and `Ctrl+D` on Windows and Linux duplicate the chosen item, except while you type in a field or edit the item. The item's ⋯ and right-click menus show these keys and Move to Trash's, `Cmd+Backspace` or `Delete`. Neither key does anything while several items are highlighted.
- **New field types:** Private key, Certificate, Passkey, File and Reference join Text, Secret, URL, Email, Date, Note, One-time code and Checkbox. A field without a type, such as one another program added or an import brought, gets a type keypaste guesses from its name and value, safe-first, marked as a guess until you confirm it in the app.
- **Rules for one agent, vault or project in the app:** Agents › Every agent has More specific rules, which sets a rule for a type or every type at a chosen agent, this vault or every vault, and a project, and lists every such rule with Remove. The most specific rule decides.
- **Guessed types in Security:** Security lists each field whose type keypaste guessed and that an agent now gets without asking under the rules, naming its type and which agents. Pressing it opens the item to change the type; Confirm keeps the type and ends the finding.
- **File variables:** An attachment of a project's item named like a variable, such as `SSH_KEY`, reaches `keypaste run` and an agent's `run` as a path to its content, which keypaste serves from memory while the command runs: an in-memory file on Linux, a pipe on macOS and Windows. Its content is never written to disk, and the path is gone when the command ends. A tool that seeks in its file, needs its size or maps it can't read a pipe; save the attachment with `keypaste get <item> --attachment <name> -o <file>` for it. The shell hook doesn't load file variables.
- **References:** A field whose whole value is a reference gives its source's value: KeePass's `{REF:P@I:<UUID>}` to a standard field, as KeePassXC writes it, or `kp:///<group>/<title>?id=<UUID>#<field>` to a custom field. The source's type and rule decide, as one credential, and the prompt and the audit log name both fields, such as "STRIPE_KEY → work/Stripe › Secret key". Every path that reads a value follows a reference up to 10 deep, browser fill and auto-type included, through a reference KeePassXC wrote too, and the bridge must reach both items. A reference whose source is missing, that loops or that names no one item is refused, never given as its text. A linked set, a value prompt's suggestion, and a value that reaches another item only through a placeholder such as `{S:STRIPE_KEY}` or `{PASSWORD}` are refused too, since the item it names decides it.
- **Typed project variables:** `keypaste project set --type <type>` sets a variable's type, and the app's row for a new variable shows its type, which you can change. `keypaste project import` and the app's paste give each new variable a guessed type and name it. Where another item's field already holds a pasted value, the app's review offers Link to, and `project import --link` stores a reference to that field rather than a copy.
- **Leave a line out of a `.env`:** Pasting a `.env` into a project or importing one opens a review that names the stage and project, where you untick any line you don't want saved and change the type of any other. A file with a line left out can be imported and kept but not converted, which would delete it. A line whose text after ` #` was read as a comment says so.
- **Import as variables:** `keypaste project import --from-item <item>` imports the `.env` an item's notes or `.env` attachment hold into a project.
- **Terms, privacy and licences in the app:** Settings › About opens the terms of use, the privacy notice and the licences, keypaste's own and those of the parts it includes, whole and without a connection. It also names the commit this copy was built from.
- **Show the vault's file:** Settings › This vault › Location has Show in Finder, which selects the file, and Show in File Explorer on Windows or Show in folder on Linux, which open its folder.
- **Intel Macs:** The app and the `keypaste` command now come for Intel Macs too, as a DMG and an archive of their own, signed and notarized as Apple silicon's are, and Homebrew's cask and formula install them there. They need macOS 15 or later.
- **Windows on Arm:** The app and the `keypaste` command now come for Windows on Arm, as an MSI and a ZIP of their own, signed as x64's are, and Scoop and winget install them there. They need Windows 11.
- **Item icons in Findings:** A finding shows its item's icon, the same one the item list and the open item show for that kind of item. An icon another KeePass app stored for an item stays in the vault file, and keypaste doesn't show it.

### Improved

- **Uninstalling removes keypaste itself.** Help › Uninstall keypaste…, and `keypaste uninstall` once you answer it, now also remove the app or command and what keypaste wrote in `~/.keypaste`: your settings and agents' rules, and your activity log, go to the Trash unless you untick them, and this computer is signed out of keypaste.com. With apt or dnf your computer asks for an administrator's password. Your vaults, their backups, each AI tool's original settings file and any file keypaste didn't write stay. From an archive, a disk image or a Mac folder you can't change, the window says what is left for you to do. If keypaste can't be removed, it opens again and says so. `keypaste uninstall --keep-settings` and `--keep-log` leave that part in `~/.keypaste`, and `--yes` still leaves keypaste and the whole folder.
- **Your home folder as `~`.** The lock screen, key file, project folder and AI tool screens shorten your home folder by one rule. A vault or key file kept directly in it now shows `~` instead of the full path. On a Mac or Windows a project folder's path is shortened whatever its capitals.
- **Search.** Choosing a folder or All items clears the search and its filters, even if you choose the same place again.
- **Vault menu.** The menu starts with the open vaults. Each name shows just its lock state beside it. Item counts remain in the sidebar.
- **Password generator.** The wider preview shows up to three lines at once. Longer passwords and passphrases scroll inside it, and Copy and Use stay in view even at larger text sizes. Select visible text by dragging or using Shift and the arrow keys. Ctrl+A or ⌘A selects it all. Ctrl+C or ⌘C copies the whole password or passphrase, even when only part is selected. Cut is disabled. History keeps the whole generated value once. Saving a new item links its chosen password and keeps any copied alternatives in history.

- **Generator preferences.** The generator remembers the last valid password and passphrase settings on this device. An item's saved settings take precedence for that mode, including when you replace a project variable. Generated values stay out of the preferences file.
- **About keypaste.** The menu opens Settings › About, or the licences while every vault is locked, in place of a small window of its own.
- **Desktop windows.** The terms of use now show in the same sheet as other dialogs. At larger text sizes, long text scrolls while the buttons stay in view. A sheet's outline sits outside it, as a notice's does.
- Floating notices have one × to dismiss them and at most one action, with room around it. A move offers Undo. Closing a project's `.env` notice leaves Import .env… available in the File and Project menus. Dismissing a clipboard notice leaves the clear timer running. A saved attachment’s warning stays until you dismiss it or lock or close its vault.
- The ready update strip stays in view while a notice floats above it. A refused download offers Open keypaste.com, and the first start after an update offers What's new.
- The selected row stands out in a list of radio choices. A request for a missing value keeps the whole command in a scrolling box so a long command leaves the question and buttons in place.
- **Merged saves.** When keypaste merges another program's save, the strip at the window's foot says so in one short line and names the first three items it could not simply combine, such as one whose older copy is in its History.
- **After a vault's upgrade.** The notice in the app says in one line that the vault was upgraded and that your other devices need the update, then a short line for each thing that changed.
- **Deleted items.** Trash shows a chosen item's fields, so you can see what you are restoring or deleting for good: hidden values are dots until you show or copy them, and nothing can be edited. Its details say where the item was, when it was deleted and when it was created, and each row in the list has its kind's icon.
- **New item in a narrow window.** The form takes the list's place; it stayed hidden when no item was open.
- **An empty vault.** All items offers New item beside Import in a vault that holds nothing yet, and no menu to sort or narrow an empty list.
- **Add field on a new item.** It starts an empty row at once, as it does on a saved item, instead of asking which field to add. A chip shows the type guessed from its name or its value, and changes it. A value that looks like a secret hides as you type it; any other type is guessed once you paste the value or leave it, here and on a saved item. A value typed masked, here or on a saved item, stays masked until you choose a type that shows it.
- **Editing an item.** Each one-line row keeps one height, notes and tags included, and each tag shows its × beside its words. Backspace in the empty tag box removes the last tag, and Undo there, `Cmd+Z` or `Ctrl+Z`, brings back what you removed, one at a time, until you save or cancel. A new item's row is highlighted in the list.
- **Title bar in a narrow window.** Its shading ends where the panes under it do, so it no longer changes across the search box.
- **Desktop tags.** An item's Tags row leaves out its projects' tags, which Details shows under Projects. When you edit an item, a warning marks a malformed project tag. In an item, type a tag and press Return to add it, with suggestions open too. The + button is gone, and Save also keeps a tag you typed. The “guessed” label appears beside the field type in the editor, type menu and project paste preview.
- **Desktop item fields.** Click an empty field or press Space on its row to see an Edit prompt for that field. Choose Add a note beside Add field to write the first note. The prompt explains when Edit will show hidden values. Tags are larger in both the item and the editor. A custom Note stays masked and offers Open and Copy. Long lines in the open Note wrap even without spaces. Escape closes the dialog and returns focus to the field. Built-in Notes keeps Reveal. Changing a field to Checkbox keeps keyboard focus on it. An invalid name underlines the row in red and shows the reason below it. Tab keeps the blue focus line above a red error line. A password field's text cursor is as tall and thin as any other field's.
- **Copying a field.** Return on a code row copies the current code. Release and press Return again on the same field to edit. Only the latest successful copy shows a check, including copies from search and fields with identical labels. Switching items clears the old selection and cancels unfinished key presses and clicks so they cannot copy, reveal or open a different value.
- **Keyboard focus.** The ring follows each button’s corners. A dark gap keeps it visible on blue buttons. Scrolling rows keep the ring inside their edges. Tab shows which radio button holds the keyboard even when it is already selected. The generator keeps the keyboard when its settings prevent a new value. In an empty generator history, Tab highlights Close.
- **Empty lists.** The Activity log shows a link beside an empty filter’s message when more rows are available. The message can wrap in a narrow pane.
- **Desktop row actions.** Point at a row or move the keyboard into it to see its actions. In narrow windows, Save a copy and Go to field keep their icons, tooltips and screen reader names. The Copy label and its shortcut give way to keep one-time codes readable. Pressing Return twice on the eye shows and hides the value without starting an edit.
- **Desktop tables.** Details and Settings give names and values consistent spacing. In narrow windows, long names leave room for the value and its controls. Type and rules, a one-time code's setup, a database's users and a stage's items sit in the same outlined table, and lists in sheets have a line between rows. A machine name in Trash is in the monospace, as the item shows it.
- **Desktop shortcuts.** Windows and Linux write every shortcut one way, such as Ctrl K or Ctrl Shift C, in tooltips, hints, menus and Settings. Some places used a + between the keys before.
- **Desktop choices.** Dropdowns mark the current choice with a check. The Log and Agents menus tell screen readers which value is in effect.
- **Desktop forms.** A field shows a thin line at rest, a blue line while you type and a red line when it needs correcting. The unlock card keeps the password prompt visible as you type. Switches without a caption line up with the end of the row. Every empty field shows its prompt in one readable grey, and what you type starts where its label and line do. New item's password hint is the size of the other fields' hints.
- **Desktop buttons.** Links share a lighter blue in forms, strips and floating notices. End stays red where it ends an agent's access. Unavailable buttons keep their size and show dim text with a thin outline. A busy button keeps its usual colours.
- **Desktop menus.** A ring shows keyboard focus even on the current choice. An action has the same icon when you right-click an item as it does in the ⋯ menu. Delete stays red when you point at it. Search suggestions and field choices highlight the row you point at or reach with the keyboard.
- **Counts in your language's format:** Counts follow your language and region, grouped as it groups thousands, such as 1,234 in English. The sidebar and several other places wrote counts without grouping before.
- **New project:** The + beside the sidebar's Projects heading opens New project in the item pane: the name is typed in place in its header, and a name a project already has, or one with `/`, `\` or a control character, is refused under it as you type, with Open it for a project that exists. Three starts wait for the name: Blank opens the project's first stage and the sidebar lists it, Paste or drop a `.env` reviews the clipboard's lines before anything is saved, and Choose a repository folder reads the folder's `.env` files, showing it with a spinner, then reviews them. Nothing is written until the first variable is saved.
- **Switching projects:** Where the sidebar is a strip of icons, or hidden, the open project's name opens a menu of the vault's projects, with the open one checked and New project… under them. It works at every window size, by mouse and by keyboard. It replaces the separate projects list, with its search and right-click menu, and the way back to it: rename and delete are in the project's ⋯ menu.
- **One search field:** The title bar's search is wider, centred on the window and filled at rest, and every other search box, Move to… and a stage's Add item, is the same field with its own placeholder.
- **The star at once:** The star, Leave out of Security's checks and Hide from browser fill show their new state as soon as they're pressed, while the save, still read back before it replaces the file, runs behind them; a save that fails puts them back and says why.
- **One icon set:** Every icon in the desktop app now comes from the notinferred icons library's interface family, drawn with its finer 1.6-unit stroke and, where the library has one, its small drawing at 18 px and below, so the app shows the same icons as its design.
- **Lock and vault screens:** The lock, the vault screen, restoring a backup and the upgrade ask now look as drawn: Iris and the keypaste name together at the top, the window's backdrop under the same tint as the item pane, and Open another vault, Create a vault and Restore a backup as quiet links at the foot. **Use a key** under the password offers a key file or a hardware key such as a YubiKey in one menu, and the key this computer used last for the vault comes chosen; a remembered key file that is no longer there says so before you unlock. Helper lines are one short sentence. Requests waiting to unlock show who asks with its mark or icon, what it wants and the seconds it has left. The password takes no typing while an unlock runs or a hardware key waits for its touch, and the links around it keep their look but take no press until it ends. Create vault waits until the password is typed twice. A damaged backup is listed, dim, but can't be chosen, and choosing it with the arrow keys says why. A KeePass file found on the vault screen shows its focus ring when Tab reaches it, and an open list closes once the keyboard moves elsewhere in the window, so focus is never left out of sight behind it. A file dragged over the lock screen says what dropping does beside the pointer.
- **Lighter text on macOS:** Text draws grayscale and without the extra stroke weight macOS adds to hinted text, as the design draws it. Switches, tags and key hints take the design's sizes and colours: a 28 by 16 switch, 20-high tags in the label size, 18-high keys.
- **No sentences about keys:** Lines such as "Return unlocks · Esc closes", "Esc denies", "Esc cancels", "Esc clears" and "Tab moves to the next field · Esc discards" are gone from the lock screen, the unlock card, cards, sheets, the search and New item. The keys work as before, and menus and a focused field still show their shortcuts.
- **Helper lines you can read:** Quiet lines that tell you something, such as "keypaste can't recover this password", what Always allow keeps, or how to edit a pane, are drawn in the readable grey, at 4.5:1 or more on their background.
- **Dim text you can read:** Labels, counts, shortcuts and placeholders drawn in the dim grey read at 5:1 on the panes, where they read 3.6:1, and disabled text takes the same grey.
- **Same titles told apart:** Two items with one title, such as two accounts named github.com, show each one's username in the list even when they're in different folders, where only items in one folder did.
- **Dropdowns as menus:** Every dropdown's list opens as the app's menus do: on the panel colour with its ring, rows 28 pixels high, and a check on the chosen row.
- **Password fields and Notes.** The caret blinks while you type, including at unlock. Drag, use Shift with the arrows or press `Ctrl/Cmd+A` to select what to replace or delete, even under the dots. Cut and undo stay off. On a masked password row, even in history, `Ctrl/Cmd+C` does nothing. The Copy button still copies the whole value. A custom Note opened for reading also lets you highlight text.
- **The window in its new design:** Three panes over the window's backdrop: the sidebar, the list and the open item. The title bar holds the search at its centre and New and Lock, at its right on a Mac and at its left on Windows and Linux, where a ≡ menu before the window's controls opens the app's menus and Linux draws its controls as GNOME does. The sidebar lists the vault in view's All items, Favorites, Projects and its projects, Folders and its folders, and Trash, with Security, Agents and Settings at its foot; its heading opens a menu that switches vaults, creates one or opens a KeePass file. The list's All kinds menu narrows it to one kind. As the window narrows, the sidebar and list leave room for the item's title beside its actions, including Copy as .env. Under 1100 pixels wide the sidebar folds to a rail of icons, and under 860 an opened item takes the list's place with a back arrow.
- **Edit:** The item's header has Edit and Share beside the star; Share is no longer in the ⋯ menu. Edit, `Ctrl/Cmd+E` or Return in the item pane opens every field of the item at once and shows each hidden value while you change it. In a saved item's visible password or Secret field, `Ctrl/Cmd+C` copies the whole current value even if only part is highlighted. The shortcut does nothing in a masked editor, a Note or a master password field. Cancel and Save take the header's place. Save writes the whole edit once, one revision and at most one backup, and Cancel or Escape puts back every field and writes nothing. The window losing focus, a menu opening, minimizing or hiding the window, or a minute passing untouched hides every value again and leaves the edit open; a lock drops the edit, zeroing the hidden values you typed and discarding the rest, and after the unlock a notice names the item, with Open item. Outside Edit a double-click on plain text selects a word and a triple-click selects the whole value. A click on a masked value selects its row. This replaces editing one field in place.
- **The item and the list in the new design:** The item's header holds a 36-pixel tile with its kind's icon, the title, in the monospace for a machine name, the star and ⋯, where Share now is; its fields are rows on the pane with no card behind them. The list's rows are one line: the kind's icon and the name, in the monospace for a machine name such as `.env.production`, with a second detail only where it says why a search found the item or tells it from another of its name.
- **Settings in the new design:** Each section is a set of boxed tables under small labels: a name column, the value, and the row's control at its end. General groups its rows under Start, Window, Accessibility, Agents and the terminal, Reminders and This computer, which gains Remove keypaste. Use keypaste from the terminal is a switch that links the command and, turned off, removes the link. Search from any app shows its keys with Change, which lists the others. This vault's line counts its items, and its key file and hardware key rows say Add… until the vault uses one. A paired browser's row names the browser, its extension and its last use, with Unpair… when you point at it. Diagnostics puts Copy diagnostics in its header, and each crash report is a row of its day and what failed.
- **Agents and Security in the new design:** Agents lists Every agent, then the tools Connected and those Found on this Mac or this PC, a connected tool drawn with a chip. An agent's page names the file it is connected through under its name, shows Access right now, the items it may use until the vault locks with what it last used from each and End, its connection and the folder it says it runs in, its limits as one boxed table with each type's menu at the row's end, and Recent use in the activity log's words. A request waiting for you is a note at the top naming the value and its item, `VERCEL_TOKEN from .env.release`. Connect, Vaults and an agent's confirmations open over the whole window. The activity log reads one row a record, `Used DATABASE_URL from .env.newsletter · Allowed once`, with the day as `8 Dec`, a record changed outside keypaste tinted and marked Edited, and Check history's answer over the menus; its header names the vault, and it reads the log each time it opens, so its Refresh button is gone.
- **Security's findings one by one:** Security lists each finding under its kind, Reused, Weak, Expired, Keys left in notes and the rest, above Shared links and the activity log, and opens each on a page of its own with Ignore in its header. A password several logins share is one finding, "Password used by 3 logins", whose page names each login with Generate and says how to fix it, and Security's count counts it once. With several vaults open and All vaults chosen, each finding names its vault. Findings' Learn more is gone, and so are Select all and Move selected: each item's page moves its own keys.
- **Every agent as one table:** Can see, Show hosts and references, When an agent asks with each type's own menu under Per type, Let agents run commands and Always allow lasts are rows of one table, each a menu or a switch at its end; More specific rules stay under it.
- **Connect in the new design:** Connect an AI tool ticks the first tool it found and shows exactly the lines keypaste adds to its settings, or the command it runs, what that changes, the vaults it will reach, then Cancel and Connect with the tool's name, which replaces Add it for me; once connected it says whether the tool reaches keypaste and that the file was copied first, and Connect again shows the plan anew for Connect to run. Set it up by hand shows the lines to add yourself with Copy. Tick several tools to connect them at once: each has a row naming what keypaste changes, with Show lines for its exact lines or command, and its own result, they reach the same vaults, and one that fails is named and stops none of the others.
- **A project's saved rule on the agent's page:** A rule saved for an agent in one project is a row of its own, `In keypaste-services · Always allow`, whose menu changes or forgets it; Always allow is confirmed first.
- **The activity log's words:** A value an agent had you save reads `Changed DATABASE_URL in .env.newsletter · Approved by you`, and a release you allowed until the vault locks reads `Allowed until lock` rather than `Allowed once`.
- **New item in place:** New item opens in the item pane rather than over the window, its title ready to type and Cancel and Save beside it; Escape discards it, and switching its kind carries over what you filled in and says so.
- **Delete a field with the Delete key:** The Delete key, Backspace on a Mac, on a field asks before deleting it, then offers Undo; the field stays in the item's history.
- **Search.** At rest the title bar’s search shows the item count and its shortcut. An accent line marks it while it has the keyboard, with the filter and a × that clears the search at its end. With nothing typed, its menu lists Recent searches, Last used and Saved searches under their headings; as you type, the folders and tags the word fits, then the items found, each with its username and its project or folder under it, or a variable's project and stage, then Search and Save this search. Results list under no heading unless some item's title is the whole search, which Top results then holds. Escape from anywhere in the window clears a search in effect.
- **Security, Agents and Settings in three panes:** Security lists Findings, Shared links and the Activity log in its list and opens each in the item pane. Agents lists each agent on one line with its state, In session, Recently seen or Set up, and the agent mark while it is in session; the chosen agent's header names it in full, its rules are under Limits for its name, and Recent use says when it last asked, with the Activity log one click away. Settings lists six sections, General, This vault, Locking and privacy, Browser, Account and About, each opening as tables in the item pane.
- **Unlock methods:** Settings › This vault lists each way the vault unlocks, the master password, a key file and a YubiKey, with what it is now and its own Change…, which opens that method's form in place. Touch ID or Windows Hello has its row there too: turned off, it is off for that vault until you turn it on there again, and a password unlock no longer offers to keep it.
- **Projects in the new design:** A project chosen in the sidebar lists its stages in the list, a protected stage with a lock and the word protected, and Add a stage under them. The chosen stage opens in the item pane under a header naming it and its project, with Copy as .env and a ⋯ menu that holds the stage's items, its export and changes to the stage and project; its variables show as an item's fields, each value as twelve dots, a variable the stage lacks as Not set with the stages that hold it, and Add a variable adds one in a row of its own. A stage with no variable offers Add a variable and Import a .env. Projects in the sidebar is a heading over the projects, as Folders is, and the project open is the row the sidebar marks.
- **Trash in the new design:** Trash lists each deleted item on one line with how long ago it went, Empty Trash in the list's header and Restore and Delete forever in the item's.
- **Who has access, at the window's foot:** While an agent holds an Always allow that lasts until the vault locks, a strip at the foot of the window says so, such as "Claude Code has access until lock", with Review, which opens the agent in Agents, and End, which ends those answers at once. End leaves the agent's saved rules, which the strip counts beside Review; with several agents it says how many.
- **The activity log as sentences:** Security › Activity log reads one sentence a line, with when, who and what came of it, under a line saying the history is intact and how many entries it holds since when, and Check history. Everyone, All items and All events narrow it. The columns and their resizing are gone, and a sentence wraps rather than being cut.
- **Import and export sheets:** File › Import… first asks whether the file is a KeePass file or another app's export, and which file, warning that an export holds every secret in plain text, then opens a KeePass file's dialog as before or an export's review. File › Export… first names the vault in view and its count, then opens the save dialog for an encrypted copy of that vault.
- **An export's review in one glance:** The review before an import counts what comes in by kind, such as 212 logins, asks once whether names your vault already has are kept beside yours or skipped, and names the folder everything goes into, `imports`. Back returns to the file.
- **The terms of use sheet:** It says when the terms last changed and links to them on keypaste.com.
- **Uninstall keypaste… in the new design:** One table says what happens to each part: the app and its command, the AI tools and browsers together, your settings and agent rules, and your activity log, with a tick on the two you can keep. If something can't be removed, the same table says what is left and why, and links to the guide.
- **Disconnect asks first:** Disconnect… in Agents shows exactly the lines it removes from the tool's settings file, or the tool's own command it runs, with Cancel as the default and Disconnect named for the tool.
- **The states in the new design:** An empty list says why in one muted line, with its one next step as a link. Shared links and the Activity log show loading rows while they are read. The item's header says "Saving…" while a change saves, then "Saved". An item in a vault whose file can't be written says so across its pane, and no field opens for editing.
- **The lock in its new design:** The lock screen is one column on the window's backdrop: the lock, the vault's name and Locked, then Use Touch ID or Use Windows Hello above the master password, masked one dot per character, which Return unlocks. Unlock shows where neither leads, or once a key file or YubiKey is chosen, and waits with no fill until there is something to try. With requests waiting, Unlock comes first and the password field wakes only on its press, then the requests with their time left and "Unlocking answers none of these." A wrong password draws a red line under the field and one line naming the vault. The vaults this computer opened moved from the sidebar to Open another vault… at the window's foot, beside Restore a backup….
- **The vault screen:** A computer that has opened no vault shows only what keypaste can't work without. KeePass files it finds, the databases KeePassXC last opened, come first, then Create a vault; with none found it opens on Create a vault, which asks the vault's name, where it is saved and the master password twice, with its strength. Open a file… and the terms of use are links at the screen's foot, and you still agree to the terms only when you first use an online service. A new vault starts with its password alone; Touch ID or Windows Hello, a key file, a YubiKey and the terminal link are in Settings.
- **A vault you open from outside wins:** A vault you double-click, open with keypaste or name when starting it now opens at its unlock form even while Create a vault is showing. If you've typed a name or password there, one line asks before discarding it, and the passwords typed are wiped.
- **Only real choices:** A choice with one answer is said rather than offered: Export names its one format, the default vault for agents shows the one vault, a new agent rule shows Every agent or Every project when there is no other, and moving an item into a stage names the one stage in its preview.
- **Use keypaste from the terminal on a Mac:** Settings › General › keypaste in a terminal links `/usr/local/bin/keypaste` after an administrator password, and below it, for an account without one, shows the line to add to your own shell's file, with Copy; keypaste never edits that file. Where Homebrew already links the app's own `keypaste`, Settings says so.
- **Sheets, menus and toasts in the new design:** Share, a link opened in keypaste, imports, Connect, the generator's history, saved searches and the YubiKey's touch open as one 520-pixel sheet near the window's top: the title, one line under it, then the buttons at the right, no longer stretched across. Menus have rows of one height with the pointed row in the accent's tint, and toasts at the window's foot are 36 pixels high when the words fit on one line. The generator is 340 pixels wide.
- **The item pane as drawn:** Under the title, a login says its kind and folder, such as "Login · Folders › Host", and a project's variables their project. Fields line up in one 220-pixel name column, a machine name such as `DATABASE_URL` and its value in the monospace, every hidden value the same twelve evenly spaced dots, and a field an agent was given in the last two hours, its password and username rows included, carries the agent mark after its name, which a screen reader says too. Hover buttons sit side by side on their own fill, and Copy's Return key is drawn as an icon. A project's variables show only their variables and Copy as .env, which copies them as one `.env` through the clipboard that clears itself. Tags show each tag as written, a project's in the monospace. The password's health is one line under the fields, with Change password… as a link and why in its tooltip. Details is always shown, a table of Location, the agents released the item with when and how often, its projects with a protected stage marked, Created and Changed, such as "1 hour ago, by you".
- **Paste a .env into Add field:** Pasting a `KEY=value` line into a new field with no name, in Edit or in New item, names it and fills its value. Several lines are listed with their values and guessed types, which you can change, and offer Add N fields, each a field of its own, or Keep as one value, which stays hidden when any line looks secret or you gave it a hidden type. The values hide when an item's secrets do in Edit: when keypaste isn't in front, a menu opens or nothing is touched for a minute.
- **Paste a private key or any lines into a field:** A field you add keeps every line and line ending you paste, where it refused them or kept only the first: a private key becomes a hidden Private key, and other lines a Note or a Secret. A field whose type you chose to be one line says nothing was pasted.
- **The generator as drawn:** The generator is a 340-pixel popover: the value in the clear with its eye and New value, then Password or Passphrase, the length's slider with its number, the kinds of character as chips, Advanced folded under them, and Copy and Use. A setting it can't make says why under the rows, such as "The minimums need 12 characters." Its history is one sheet listing each kept value masked with its item and when it was kept, such as "Today, 14:02", with its eye, Copy and Delete on hover, and Clear history asks in a note before it deletes them all. The value keeps a box of one line, two for a passphrase, and a longer one wraps and scrolls inside it, so the Length slider stays under the pointer while it's dragged.
- **New item as an item's pane:** New item draws its rows as the item pane does: the name column, a placeholder in each empty row, the row holding the keyboard underlined, Add field the last row and Details with where the item will be. The list shows the item being made, such as "New login", chosen at its top. A login's form includes Notes, and its one-time code row offers Add setup key…, which opens the masked setup key in place. A database's DATABASE_URL row says it is built from the fields above.
- **New's menu as drawn:** New lists Login, Password, Note, Database and Card, then Project…, Folder…, Import… and Generate password. The vault it adds to is named only while several vaults are unlocked.
- **The list's menus and sections:** The sort menu splits Sort by, the direction and Group by with lines, its headings in the label's grey; All kinds marks the kind in force on the selection's tint, under a line. Grouped by folder, a project's items lead under its name in the monospace, and the sections' headings take no fill.
- **The vault file's state in the title bar:** "updated 14:32" shows after another program's save was taken in, a spinner while it saves or merges, the danger dot and words while the file can't be read or changed on disk, and the idle lock counts down with a clock, "Locking in 28 seconds".
- **Notices after an event:** A merge of another program's save is said in a strip at the window's foot, above the access strip, closed with its ×. Any other notice, such as an upgrade's report, leads with its first line, says the rest more quietly under it, offers Show backup as a link and closes with its ×.
- **Dragging a file onto the window:** Where a file would land is framed in the accent on the selection's tint, and what letting go does, such as "Attach passport-scan.png to northwind.dev", shows in a toast low in the frame with its icon.
- **Touch your YubiKey:** A save waiting on the vault's YubiKey shows one sheet: "Saves once the key answers.", the key and its slot with a spinner, and Cancel.
- **History in the item pane:** Show history replaces the item's fields with its earlier versions, each with Restore on its row, and Back to fields in the header returns.
- **A field that failed to save says why under it:** A save refused while a field is edited, such as when another program changed the vault, keeps the danger line under the field and adds one line under it saying why.
- **Undo's key in its toast:** The toast after a delete shows ⌘Z (Ctrl+Z elsewhere) beside its Undo or Restore.
- **Settings › Account:** The account shows as a table of its email and the day this computer signed in, with Sign out of this computer, and once a sign-in link is sent, its code is typed in a sheet over Settings with Send again and Cancel.
- **Shared links and the Activity log:** A link that still opens shows Revoke… on its row, not only when pointed at. The Activity log's rows sit on the pane without a box, its times in the dim colour, and the log check's verdict is one line under the header.
- **Move to…:** The item's ⋯ › Move to… opens a popover under ⋯ with a query that narrows the vault's folders by name as you type, Return moving to the first, and New folder… at its foot.
- **Deleting asks in one form:** Delete forever, Empty Trash, discarding what you typed, uninstalling and a change that gives agents more each ask in the same sheet: the action as its question, one boxed statement of exactly what it removes or allows, what it covers, up to three names then "and 2 more", and Cancel, which holds the keyboard, beside a button named for the action, such as "Delete 2 items forever".
- **Notices at the window's foot:** An update ready and another program's save keypaste couldn't merge show as a strip across the window's foot, with their links, What's new, Update now or Reload, and ×, no longer as a card over the content.
- **Text size:** Settings › General has Accessibility, whose Text size sets the interface's zoom, as View › Zoom in and Zoom out do; motion follows your computer's settings, as before.
- **First close:** The first time you close the window, keypaste asks whether to keep running in the menu bar or tray so agents can ask, with what closing did for you before chosen. Where Linux shows no tray icon, closing quits and nothing is asked.

- **Attach to a new item:** `keypaste set <item> --attach <file>` creates the item holding the file when it isn't there yet, instead of refusing.
- **Confirming what a rule gives:** A change in the app that gives agents more, on Every agent or an agent's page, now asks in one sheet over the screen: the action, exactly what it allows, the type, agent, vault and project it covers, then Cancel and a button named for the action. A rule naming a setup key, a Private key or a Passkey says it releases the raw value.
- **Change a new item's kind:** In New item, clicking the item's icon switches its kind and the fields it starts with. What you filled in stays: a field the new kind also has keeps its value there, and any other becomes a custom field of its type, a hidden one still hidden. A line under the title names what was kept from the kind before.
- **A database's connection string:** New item keeps a pasted connection string whole, as a Secret field named Connection string, beside the host, port, user, password and database it fills in; before, only the fields were kept. One keypaste can't read is kept as pasted too.
- **Each field shown by its type:** An item's fields now show as their types say. A one-time code is an ordinary row: its current code at the values' size and its time left as a small ring at the row's end beside Copy, and a click on the row copies the code; a Private key shows its kind and fingerprint, never the key, with no Copy or Reveal; a Certificate shows the name it is for and a table of its subject, issuer, expiry and names, its expiry in the warning colour within the days Settings › General › Warn before a certificate expires sets (30 by default), and Save a copy writes its certificates to a file, never a private key pasted with them; a Passkey shows its site and account; a Reference shows its source as "Item › Field" with Go to field; a Checkbox toggles with a click; an Email address has Write; a Note has Open, which shows its lines to read. The actions show as buttons with words, such as Reveal and Copy, while the row is pointed at or holds the keyboard. A Private key, a Passkey and a Reference carry one line saying what agents get from them, and a one-time code only once a rule lets agents get its setup key.
- **Choosing a field's type:** While an item is edited, each field you name shows its type as a chip that opens the type menu, grouped as Can be shown, Asked and Special, with an eye-off mark on the types that start hidden. A new field's value shows while you add it, and its type is guessed from its name and value, marked "guessed" until you choose one.
- **Linking a field by typing @:** Typing `@` in a field's value while editing an item lists other items' fields that match what follows, each with its type; choosing one makes the field a Reference to it, shown as "Item › Field" with Unlink.
- **Type and rules:** A field's menu holds Type and rules…, which shows its type, whether it starts hidden, what agents get from it, naming the agent a rule gives the most, and which rule decides, and changes its type. A type that gives agents more, such as a Private key made Text, is confirmed first in the same sheet as a rule, in Type and rules and at Save alike. It replaces Protect field, since the type now decides whether a field is protected.
- **A type changed elsewhere:** When another app or computer gives a field a type that would let agents get more, its row says agents still get it as the earlier type, with a button to confirm the new one in this app.
- **Checking a one-time code before saving it:** Setting up an item's one-time code shows the code the key gives now, so you can enter it on the site before saving; the key stays hidden once saved.
- **Typing a pasted `.env`:** The app's review of a paste shows each line's type as a chip reading "guessed Secret" until you choose another from the type menu, and the type you choose is the one written, no longer marked guessed. Link to starts ticked where another item's field holds the value, and makes the line a Reference.

- **Cards where keypaste's icon is:** A card opens under keypaste's menu bar icon on a Mac, above the tray at the bottom right on Windows, and at the top right under the top bar on Linux, over the app in front, and keypaste's window stays where it is. Several waiting requests show one card at a time, saying which it is, such as "2 of 3", with arrows to step through them. The card that asks you to unlock opens in the same place, and every card stays whole on the screen at every size, scale and taskbar side.

- **Cards in their new design:** Every card that asks you has one frame: who asks and what, such as "Claude Code wants a secret", the item in monospace, what keypaste checked apart from the agent's words, which are marked not verified, then the answers in one row, Deny, the card's own one-time answer, such as Allow once, Run once, Save or Change, and Always allow where it is offered, one quiet line saying how long Always allow lasts, and the timer, with Details at the card's foot. A secret's card states what an allow gives, the agent's words sit unquoted in their box, and nothing on a card changes while it arms. When several items answer an agent's request, the card says how many match and names each with its folder; the end of each site shows, and pointing at one shows all of it. A run's card lists its command, stage, folder and every variable; a terminal's load, its folder, shell and every variable; a linked set, each field and its item in a table; a value two items hold, each item with its folder and when it changed, its value masked until you press its eye. Details is in every card's footer, after the answers. The label over the agent's words always shows "(not verified)" and whether keypaste altered or cut them, leaving out a name too long to fit beside them. No card says "Trust".
- **The tray menu:** The menu bar or tray icon's menu shows whether a vault is unlocked, then Open keypaste, Generate password, Lock, Settings… and Quit keypaste, with their shortcuts. Search… is in the Dock menu on a Mac and behind the search shortcut everywhere.
- **Sheets in their new design:** Importing a KeePass database or another app's export, Share and a link shared with you look as drawn: the file as a card with whether it is locked, unlocked, imported or unreadable; the lock screen's fields, with Use a key for a key file or a YubiKey; warnings on the warning tint; and the buttons in the sheet's foot after its fields, as the keyboard reaches them. A wrong password says so in one line under the field, and a file that is neither a KeePass database nor an export keypaste reads says so on its card. After an export is imported, the sheet says where the items came and to delete the export, which backups and snapshots may still hold.
- **Reports float:** What an action did, or why it did nothing, is said in the notice floating at the window's foot, with ×, instead of a line that pushed the screen: a saved attachment's copy and that it isn't encrypted, an attachment removed that history can't keep, a paste into a project that brings nothing in or lands in Value, Settings' results (an export, Open at login, the terminal link, the default vault, Forget them all, a browser turned on or off, a pairing removed, signing in and out, a preference that couldn't be saved, a change of the vault's access), Diagnostics' crash report switch, Agents' rule changes, and Security's results. A new item's title another item in that place already has is said under the title on its danger line; New item's other refusals float. Settings' bar at the page's foot is gone.
- **Toasts as drawn:** An item moved to Trash and a deleted field are marked with the trash and read "fabrikam.com moved to Trash" or "NEWSLETTER_LIST_ID deleted · kept in History", with Undo and its key. After Copy, the toast reads "RESEND_API_KEY copied" and when the clipboard clears, with Clear now. Notices and toasts now stand above the strips at the window's foot, centred on the window, rather than over them, so the access strip stays in view. Notices and toasts float over the window's content instead of cutting it short, and a list or pane under one can scroll its last row clear of it.
- **The item's ⋯ menu:** History, Add tag for an item with none, Duplicate, Move to…, Import as variables… and Copy reference, each with its icon, and Move to Trash last, or Delete where the vault keeps no Trash. Import as variables… can run while the item holds `.env` text in its notes or a `.env` attachment. Move to… lists No folder first, which moves the item out of every folder, and checks the folder the item is in.
- **Items with no title:** An item with no title shows its site, without `https://`, or else its username, muted, in the list and its header, rather than "(unnamed)"; search finds it by either, and it keeps no title until you name it.
- **An item's marks in Details:** Details lists Security's checks, Checked or Left out, and Browser fill, Offered or Hidden, each a choice made in place, with Location. They set the same marks KeePassXC reads.
- **List rows and headings** now use the same spacing in Trash and the other lists. Machine names keep their smaller type in the item list. Dividers in History and the Activity log stay clear of the selection, and menu dividers have equal insets on both sides. Saved logins in the browser's update prompt use the same row height as other single-line choices.
- **Use it in your code** opens with a new blank project. Choose a folder, copy a run example and set automatic loading for that folder on this computer. Linking waits for the first variable save. New links made here start with automatic loading off. Existing links keep their settings. Use [current versions of the app and commands](docs/files.md) to keep those choices.
- **No folder** now names the location of an item outside every folder throughout the app and in the command line's import preview.
- **Right-click on an item:** An item's row and its pane offer its copies, then the ⋯ menu's rows: History, Add tag, Duplicate, Move to folder, Import as variables…, Copy reference and Move to Trash. Change kind, Rotate, the one-time code's rows and Edit fields… are in the app menu's Item menu.
- **Delete project asks in a sheet:** Delete project… asks over the window, listing the stages with their variables and the linked folder it removes, with Cancel holding the keyboard and Delete named for the project.
- **Signing in to share:** Share and Settings › Account ask for the email on the lock screen's field, then say where the link went and how long it lasts ("Waiting · the link expires in 15 minutes") over the code from the sign-in page.

### Changed

- **Who acted in the audit log.** Each new line of `audit.jsonl` has an `actor`. A change to an agent's rules now names that agent in `args.agent`, no longer in `client.label`. `keypaste log`'s agent column is now called who, marks each agent `(agent)` and shows what you did in the app as `you`, and `--json` adds `actor`, `actor_recorded` and `agent`. In the item column, a change to an agent's rules names the agent, such as "Changed settings for claude-code". For lines already in the log, `client` in `--json` is now who made such a change, no longer the agent. A script that reads any of these may need updating. keypaste 1.0.2 still reads and verifies the log.

- **Project variables live in their project.** All items and its count leave out the items keypaste made for a project's variables. Open the project to see them, or search: a result names its project and stage, such as `billing › dev`, and Favorites, tags, saved searches and Security still list them. A login or other item a project only uses stays in All items. A variable's page says which stages it is in, and pressing one opens it in its project. Nothing in the vault changes.

- **Sharing.** The sign-in prompt explains when an account is needed. The links list points to Share in the item menu.

- **A new item's password starts empty:** New item no longer fills a generated password as it opens; Generate, at the password's end, fills one, and the generator beside it sets how.
- **Every other kind in File:** API key, Identity, SSH key, Server, Wi-Fi and Blank item are no longer in New's menu; File › New item by kind makes every kind.
- **Save this search:** Save this search, and the filter's Save search, open the saved search editor with the search's conditions and its name filled in, so you name or change it before Save keeps it; they no longer save at once.
- **Recent:** Items' list now opens most recently used first: an item a waiting request names, then by the latest of when it was last released to an agent, filled by your browser or copied by you in keypaste, then the items never used, by name. Its sections by day are gone.
- **Agents in the sidebar** counts the requests waiting for you and shows the agent mark while an agent holds access until the vault locks. The sidebar and icon rail still warn when keypaste stops answering or refuses requests. When it answers, the green dot is gone and the status remains in the tooltip and screen reader announcement. A list row shows the agent mark after its name while an agent was released the item in the last two hours or is asking for it, and says so to a screen reader.
- **`keypaste project set` refuses a value built from another item's field:** A value that mixes text with another item's field, such as `postgres://u:{S:API_KEY}@db` where `API_KEY` is another variable's item, is refused in one line that says what works instead: the whole value, or a whole reference with `--type reference`. Before, it was set and then refused wherever it was used. A placeholder naming a field of the variable's own item, set with `--entry`, still works.
- **Where Settings' sections went:** Share links is now Security › Shared links, and the Activity log moved from Agents to Security. Diagnostics opens from Settings › About, which also holds updates. Lock after and Lock when minimized moved to Locking and privacy with Keep activity for; Vault access is This vault › Unlock methods.
- **`keypaste unlock-methods`:** `keypaste access` is now `keypaste unlock-methods`, the dictionary's word for what unlocks a vault. `access` keeps working through 1.x with the same output and `--json`, and prints a one-line notice naming the new command first; change scripts to the new name before 2.0.
- **The command line in the design's colours:** On a terminal, `keypaste` prints in the ratified design's colours: what to act on in blue rather than amber, warnings in amber, labels dim, and every error or refusal with what is wrong in red and what to do in grey. A value prompt that reads nothing says "No value given. Type it at the prompt or pipe it in." Output shapes, exit codes and `--json` are unchanged, and piped or redirected output, `NO_COLOR` and `TERM=dumb` still get no colour.
- **Smart groups are saved searches:** Smart groups are now called saved searches and open from the search's menu rather than the sidebar; their rules and the vault file's record are unchanged. The kinds of item, such as Logins and API keys, moved from the sidebar to the list's All kinds menu, and Items is All items.
- **Dark, in the design's colours and type:** The app is dark only, in the ratified design's colours, and draws in Gantari and JetBrains Mono, which it now carries, rather than the system's fonts. It shows keypaste's new mark, the iris, and its wordmark in Gantari. The app icon is the iris on a dark tile, and the menu bar or tray icon is the iris alone, dark on a light taskbar or panel and light otherwise. It no longer follows the system's light setting or accent colour, and Settings no longer offers a theme.
- **Vault upgrade:** The first time this version unlocks a vault an earlier keypaste used, it asks first, says where the copy from before will be and to update keypaste on every device first; Not now leaves the vault locked and unchanged. The upgrade renames Hidden and Multi-line fields Secret and Note, types every field without a type as a guess you confirm in the app, and moves each project variable to an item of its own (below). Its save first copies the file as it was to `<vault>.kdbx.backups/<vault>.<time>.kept.kdbx`, kept four weeks whatever later saves rotate out. A notice then says what changed, with Show backup. A vault only another program saved, such as KeePassXC, is upgraded without asking, and so are a vault reloaded or merged after another program saved it and a KeePass file you import. Each later unlock converts again anything an older keypaste or a merged copy brings back, and types any field another program added without one.
- **A command upgrades too:** A command that opens the vault itself, such as `keypaste run --no-session` or `keypaste get`, upgrades a vault that needs it and prints the same notice, asking first in a terminal; with no terminal, such as in CI, it upgrades and prints the warning. When it can't write the vault, such as on a read-only disk or while another keypaste has it open, it refuses and changes nothing.
- **Newer vaults refused:** A vault a newer keypaste upgraded to a format this version doesn't know is refused, in the app and from a terminal, with "update keypaste"; KeePassXC still opens it. An `agents.toml` with a newer version of its own is not read, so every agent request is refused until keypaste is updated.
- **Rules by type:** Agents' rules are set per field type instead of per category: a rule names a type or every type, an agent or Every agent, and optionally this vault and a project, and the most specific rule decides. Text, URL, Email, Date and Checkbox are released by default and logged; Secret, Note, File, Certificate and a one-time code's current code are asked; a one-time code's setup key, a Private key and a Passkey are blocked. A rule that gives an agent a value without asking, or lets a setup key, Private key or Passkey leave, is made only in the app, which names what it allows. The audit log and each prompt name the field's type and what it gives, such as "one-time code: current code only".
- **Agent rules reset:** On each computer, the first time the app opens a vault after the upgrade, it writes that computer's agent rules in the new form, with a format version of their own. Rules by category, remembered Always allow answers and remembered item picks are dropped, so every type starts at its default; remembered Always block answers stay. The upgrade notice counts the rules reset.
- **`keypaste agents`:** `keypaste agents set <agent> <type>=ask|block|every` takes a type, such as `secret`, `note`, `otp` or `setup-key`, in place of a category such as `password` or `notes`; `every` removes the agent's own rule. `keypaste agents --json` lists each type as `{"kind":"type","type":…,"rule":…,"release":…}` and each rule as `{"kind":"rule",…}`, in place of the `username`, `category` and `agent-rule` rows.
- **Secret and Note:** The Hidden and Multi-line field types are now called Secret and Note. A new field starts Secret unless it is one of the fields keypaste's templates write for values that are not secret, such as Host; a name without a secret word no longer makes it Text.
- **Notes start hidden:** An item's notes and every Note field show as dots until you show them, as a Secret does, and copying them clears the clipboard after its countdown; selecting part of the notes is no longer offered. An item's one-time code now shows its current code instead of dots.
- **`keypaste set --field`:** `--type <type>` replaces `--plain`. A new field takes the type it names, such as `text`, `secret`, `note`, `date`, `checkbox`, `otp`, `private-key`, `certificate` or `reference` (whose value must be a whole reference), or a guessed one; the type decides whether the field is protected. `--type` naming a field the item already has is refused.
- **Fields in `--json`:** `keypaste show --json` names each field as `{"name","type","release"}`, its type's token and what it gives (`value`, `current-code`, `use-unseen` or `never`), in place of `protected`, and each attachment as `{"name","type","release","size"}` with `"type":"file"`; `keypaste get --json`'s `field` is that object instead of a name; `keypaste share open --reveal --json` gives each field's `type` and `release` in place of `protected`. `show` without `--json` names each custom field's type. `project list --json` keeps its stages' `protected`.
- **Agents' listings:** `list_entry_names` and `find_access` list each field as `{"name","type","release"}` instead of a name, and their text names each field's type, such as `GITHUB_2FA (one-time code: current code only)`.
- **The app and the command together:** The `keypaste` command, the agent bridge and the app speak a new version of their local protocol, which names each field's type. This version's app refuses a `keypaste` command or bridge from 1.0.2 or earlier, and the other way round, so update them together.
- **Share links:** A link carries each field's type, which decides whether the recipient's keypaste masks it. keypaste 1.0.2 and earlier can't open a link made by this version, so the recipient needs to update. A link made by 1.0.2 or earlier still opens until it expires, each field typed as keypaste would guess it.
- **A variable is its own item:** A project variable with its own value is now an ordinary item, `env/<project>/<KEY>`, titled with its name, typed and tagged into its stage, in place of a field on the stage's `.env` item. The upgrade moves the variables you have to items of their own, keeping their references, `.env.keypaste` lines and undo records working; one whose value holds a placeholder, such as `{S:DB_PASSWORD}`, stays with the variables it names, since a placeholder fills in from its own item. An emptied `.env` item goes to Trash, or, with the Trash off, stays out of every stage as `.env (before 1.1.0)`. A variable an older keypaste later writes back onto a `.env` item goes into the variable's own item, its earlier value kept in the item's history. A lower-case variable, such as `api_url`, counts only on the item titled with its name, wherever it sits. Removing a variable moves its item to Trash when the item holds nothing else and its stage keeps another item.
- **Run values by type:** A run receives a Checkbox variable as `true` or `false`, a Date as `yyyy-MM-dd` and a one-time code as its current code.
- **`kp://` references:** A reference to an item's field may carry the item's ID, `kp:///<group>/<title>?id=<UUID>#<field>`, which keypaste 1.0.2 and earlier don't read. A `?` in a hand-written item reference now starts its ID, so a title holding `?` is written `%3F`, as keypaste writes it.
- **Automatic updates off by default:** The desktop app no longer installs an update when you quit it unless you turn on Settings › General › Install updates automatically. It still checks for updates and shows a notice with Update now when it finds one.
- **.NET 11:** keypaste is built with .NET 11. On x64, the command and the desktop app now need a processor with the x86-64-v2 instruction set, which every x64 processor Windows 10 supports has ([Microsoft's notice](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)); on an older one they don't start. Arm computers are unaffected. Building from source needs the .NET 11 SDK that `global.json` pins.
- **macOS 15 or later:** keypaste 1.1.0 needs macOS 15 or later, because .NET 11 supports only macOS 15 and later ([.NET 11's supported systems](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md)).

- **Waiting requests:** A terminal's edit, `keypaste run --session` and a browser's questions wait their turn behind the card on screen instead of being refused as busy. Each asker holds at most three places in the line, the card on screen included, where an agent had three waiting besides it. The agent's bridge, `keypaste run`, the `keypaste` edits and the browser relay wait as long as the cards ahead of a request could take, so a request far back in the line isn't given up on at 235 seconds; a bridge or command from an earlier version keeps its old wait.

- **Always allow, by one name:** The lasting answer's button is always named Always allow, and a line under the answers says how long it lasts, until the vault locks or until you remove it, as Agents › Every agent sets; it was named Allow until locked by default.
- **Allowed sign-in frames:** A sign-in form another site shows in a page is now allowed, not trusted: its card asks "Allow sign-in from … on …?" with Allow, and Settings lists Allowed sign-in frames with Stop allowing.
- **One word for one-time codes:** The app, the command line and what agents are told say one-time code, never TOTP; an agent is told a code is current for its seconds left, and that asking never gives the setup key. `keypaste agents` heads its Always allows, Always blocks and picks KEPT, and the request word `totp`, `--json`'s keys and the agent tools' names are unchanged.

### Removed

- **Delete account:** Settings › Account, the app menu and `keypaste account delete` no longer delete your keypaste account. To delete it, email contact@keypaste.com from its address; its share links then stop opening. A script that runs `keypaste account delete` now gets that answer and exit code 1. Both sign-outs work as before.
- **Lock when minimized:** Settings no longer has this switch, and minimizing the window locks nothing. If you had it on, your vaults now lock on sleep and when the screen locks instead, both on until you turn them off, and after the idle time as before. On a Linux desktop that reports neither sleep nor its screen lock, only the idle lock remains. To lock as you step away, press Ctrl+L or ⌘L.
- **Accounts on one website folded into one row:** Each account is its own row; items sharing a title show their username under the name.
- **Share's extra choices:** Share makes a link of the whole item or one field, no longer of several chosen fields, always with a passphrase of six generated words; Recipient and Require a passphrase are gone from the app, and `keypaste share` still takes `--passphrase` and `--no-passphrase`. Revoke link left the sheet that makes a link; Security › Shared links revokes it. A link shared with you is saved as a new item with Save, which names the vault it saves to; Add to an item's field and the title box are gone.
- **The item's ⋯ menu's extra rows:** Rotate, Generate a new password…, the one-time code's rows, Add field…, Add attachment…, Copy KeePass ID, Import as variables, Leave out of Security's checks and Hide from browser fill left the ⋯ menu. Rotate, Generate a new password…, the one-time code's rows, Add field… and Add attachment… stay in the app menu's Item menu; Security's findings still leave a password out of checks, and KeePassXC's own settings still hide an item from browser fill.
- **The grid of kinds:** New item opens as the kind you chose, never on a grid of kinds first, and New item from template (Shift+Cmd+N or Ctrl+Shift+N) is gone; File › New item by kind makes every kind.
- **The generator's strength bar, Cancel and Close:** The popover shows no strength estimate; Escape or a click outside cancels it, as before.
- **New item's browser line:** New item no longer says a login fills in your browser on its website.
- **Search's extra controls:** The filter's Search in row (the scope menu at the field's start chooses where a search looks), the → button that ran a search (Return and the menu's Search row run it), the key button on an item in the search's menu (⌘↩ or Ctrl+Enter still copies its password) and the folder badge on each result are gone.
- **List grouping and sorts:** Items' list groups by folder or not at all, and sorts by Recent, Name, Kind or Changed, ascending or descending, as its header's Recent menu offers them. Grouping by date, kind or website and sorting by username or URL are gone. A list you left sorted by username or URL opens in its own order, Recent; one sorted by Last used keeps its way as Recent.
- **The Terminal offer after each unlock:** A Mac's app no longer shows "Terminal can't find the keypaste command yet" at the window's foot after every unlock; Settings › General links the command, and on a Mac shows the line for your own shell file.
- **The tour and first run's steps:** The four-idea tour, Help › Take the tour, the terms step, How you unlock after creating a vault, and the terminal step after the first vault opens are gone. What they set is in Settings: This vault › Unlock methods for a key file and a YubiKey, and General for the terminal.
- **The toolbar and All Accounts:** The toolbar over the list is gone: New, Lock and Generate password are in the title bar and its New menu, and Delete, Move to folder, Favorite and Share in the open item's own buttons and ⋯ menu. All Accounts, which listed every open vault's items together, is gone; the search's All vaults scope finds across vaults, and the vault menu switches between them.
- **Rules by category:** A rule set by category in `agents.toml`, such as for passwords or notes, is no longer read; the app's Agents pages list types in its place (above).
- **The Usernames switch:** Usernames are Text, released by default and logged, as every Text field is; a rule on Text, for every agent or one, keeps them back.
- **Item pane rows:** The Modified row is gone, since Details' Changed says when an item last changed and, where keypaste knows, who changed it; Details' Browser row and its Agents row's Activity button are gone, and History and Add tag moved to the item's ⋯ menu. An item with no tags shows no Tags row. The name column no longer widens by dragging. Generated passwords sit in a table of their own above Details, with Reveal and Copy; Use is gone from it.
- **A tag's own menu:** Right-clicking a tag opens the item's menu, and Make a saved search and Remove tag are gone. To save a search for a tag, search for it as `tag:`, such as `tag:work`, and choose Save this search; Edit removes a tag with its ×.
- **Access on a new database:** A new database no longer asks what its user may do. Edit on the saved item has the Access row, and an Access note you already saved stays.
- **The × on a new item's rows:** A row you leave empty isn't saved, so New item's rows have no × to remove them. A database's Engine always holds a choice, PostgreSQL to start with, and is saved. A field you add yourself keeps Remove field in its ⋯ menu. An API key needs its name and its key; for one without a key, make another kind of item and choose Change kind in the app menu's Item menu.
- **New's changing rows:** New's menu always lists the same things: Login, Password, Note, Database and Card, then Project…, Folder…, Import… and Generate password. It no longer adds the kinds made last or, over Projects, Import .env…. File › New item by kind makes every other kind, and a new project still starts from a `.env`. keypaste drops the kinds it had kept from `app.toml` the next time it saves the file.
- **Save in on a new item:** A new item goes to the vault in view, which New's menu names while several are open. To add to another vault, choose it in the vault menu first.
- **Where a deleted item comes back:** Trash no longer says, on an item whose folder is gone, that it comes back in No folder; Restore says it when it puts the item there, now also when you restore several at once.
- **Tags on a new item:** New item has no Tags row. Once the item is saved, Add tag in its ⋯ menu, or Edit, adds one; a project's Add item adds an item to the project.
- **The Project kind:** New item no longer offers the Project kind; a project's variables are items of their own (above).
- **Minimize to tray:** On Windows and Linux, minimizing the window always leaves it in the taskbar, whatever you chose before; Settings › General no longer has Minimize to tray. Closing the window still keeps keypaste in the tray while Keep in tray is on.
- **The shell hook's longer note:** Settings › General and a project's linked folders now say only which file the shell hook's line goes in and what it does. Each terminal still asks once, and a protected stage still never loads on its own.
- **Learn more on Backups:** Settings › This vault says only that a copy is kept beside the file at each save. The copies and when each was taken are in Restore a backup on the lock screen, and the [guide](docs/help/back-up-and-restore-your-vault.md) says how long they are kept.
- **The Vault label on Agents and Security:** With several vaults open, the menu over each list shows only the vault it lists, or All vaults, as Items' menu of kinds does. A screen reader still says Vault before the name.
- **Text shown only under the pointer in Agents:** Every agent's line and an agent's Limits heading no longer hold a sentence that a keyboard or touch couldn't reach. Each type's rule is on Every agent's page, and [Agents' rules](docs/policy.md#one-agents-own-rules) says which rule decides first.
- **Every agent on an empty list:** Until Agents lists an agent or a tool, it offers only Connect an AI tool. Every agent's rules hold all the same, and its row shows with the first one listed.
- **Extra lines on Connect:** The sheet no longer has Copy setup prompt, here or in the Agents menu, the sentence naming the file Connect edits, since the lines and their file are shown above it, or Link it in Settings, which is in Settings › General. It still says when connecting replaces a narrower `--expose`, and once connected that a copy of the file was kept. To have an AI tool preview its own setup, ask it to run `keypaste setup --tool <id> --dry-run`.
- **Always allow's extra words on a card:** The line under a card's answers alone says what Always allow keeps and for how long. The button's tooltip, the notice shown once after updating from 1.0.0 and, under Details, why Always allow isn't offered are gone; [Approvals](docs/approvals.md) says when it is offered, and Agents › Every agent sets how long it lasts.
- **Advice on two terminal cards:** The card for a change from a terminal says only that any program you run could have sent it, and the card for a `keypaste run` only that keypaste can't check the command. Neither adds what to allow.
- **What's new on the update strip:** The strip's one action is Update now. What's new is offered once the new version has started.
- **The folder choice for an export:** The app imports an export into `imports`; `keypaste import --into` still names another folder.
- **Disable automatic updates on the update strip:** The strip offers Update now; Settings › About › Install updates automatically turns automatic installs off, as before.
- **High contrast:** The app no longer turns to a high-contrast palette when the system asks for more contrast, and Settings › General's Accessibility no longer lists Increase contrast; the app is dark only, as the design specifies.
- **Copy references and Copy run command:** A project's ⋯ menu, right-click menu and app menu no longer copy every `kp://` line or a `keypaste run` command. Copy reference on a variable still copies its line, a folder's sealed `.env.keypaste` loads every variable of its project, and `keypaste run --stage <stage> <project> -- <command>` runs a stage from a terminal.
- **Undo import:** Import and convert to references can no longer be undone, and keypaste no longer keeps the original `.env` in the vault. The values stay in the vault; the file's comments don't, so the review says how many comment lines, and values cut at a ` #`, a conversion loses. To keep the file too, choose Import and keep the file. An original an earlier version kept is still deleted 7 days after its import.
- **The imports in a stage's ⋯ menu:** Import .env…, Import from folder… and Paste .env left the menu. Import from the File menu, the folder's notice or by dropping the file, and paste into Add a variable or anywhere in the stage's variables.
- **Seal and Seal again on a project's page:** The page no longer says whether its folder's `.env.keypaste` still holds its seal. A changed file is still never used: the next `keypaste run` in the folder shows the change in the app, with Seal again, as before. A file with no project line is sealed by `keypaste project use <project>` in its folder, after `keypaste lock` while the app has the vault unlocked.
- **Same as another stage:** A variable whose value another stage also holds shows its dots, as every other does, rather than Same as staging. `keypaste project diff` still says which values match.
- **Learn more with no projects:** The empty Projects page offers New project… and Import .env…, without a help tip. The [guide](docs/desktop.md#projects) says what a project is.
- **Moving 1.0.0's folder links:** The app no longer reads 1.0.0's `projects.json` or moves its folder links at the first unlock, and its summary window is gone. Folders that 1.0.1 or 1.0.2 moved stay linked. If you update straight from 1.0.0, or never unlocked a vault in the app with 1.0.1 or 1.0.2, your folders are no longer linked: the list and the folders' files stay as they are, and `keypaste project use <project>` in each folder links it again, after `keypaste lock` while the app has the vault unlocked. A folder then loads `dev`; `keypaste stage` chooses another. `keypaste doctor` no longer reports the file.

### Fixed

- **Links in an empty list.** Import in an empty vault and Clear search after a search that finds nothing take a click; they answered only the keyboard.
- **Who did what in Activity.** An agent whose name starts with "keypaste" lost its agent mark, and a rule you changed for an agent read as that agent's act. keypaste now records what kind of party acted and never goes by a name. Your change reads as yours and names the agent, such as "Changed settings for Claude Code". The Agents filter leaves out what a terminal, the shell hook and keypaste itself did. Lines already in the log are read the same way as far as they can tell, and stay as written: an earlier share link names `keypaste share` rather than you, since its line doesn't say who made it. A change to an agent's rules, or an Always allow that ended, no longer counts as a use of the item it names.
- **List and Log menus.** Reopening a menu shows the latest sort, filters and log items. Choosing an item during a log refresh keeps it checked if it is still in the log.
- **One-time code setup.** Once a corrected setup shows the current code, the previous error and its red line disappear.
- **Request cards.** Deny and Always allow now change shade when you point at them or press them. So does Dismiss on an expired unlock card. A red tint sets Delete for good apart from Deny.

- **Import .env… from the File menu.** It opens Import, where you choose the file and the project it goes into. It used to open the first project in the list, whose values the file could then replace. A `.env` dropped outside an open project asks for its project the same way. Import as variables on an item that belongs to no project asks too, when there are several.
- **Importing with several vaults open.** Items from a file go into the vault the Import sheet names. They used to go into the first one opened. The sheet closes when that vault locks.
- **Importing a project file.** Changing files refreshes the review even when both files go to the same stage. Both import actions require a file and a valid stage. The name shown for a new stage matches the destination, even after pasting over a name. The Git check uses the exact file name. Conversion keeps the original if its sealed file changes or disappears. If you start reviewing another file during an import, the new review stays open.
- **Folder permissions.** If a folder moves, **Remove** revokes only the permission you chose. If keypaste can't prepare a settings change, your existing choices still apply. If the vault already recorded the change and writing the list fails, keypaste explains that you need to allow each folder again.
- **Terminal approval.** The shell hook checks the project seal again after asking. Locking the vault providing the variables ends that terminal approval even if another vault stays open. Renaming a stage in the app also ends it, for a folder's `.env.keypaste` and for the project Projects opens on: the terminal unloads the stage's values at its next prompt, and asks once you choose the new name with `keypaste stage`. It kept the loaded values before.
- **A changed file too long to show:** The message about a `.env.keypaste` whose changes are too long to seal in the app now names `keypaste lock` before `keypaste project use`, which is refused while the app has the vault unlocked.
- **Cancelled requests during unlock.** When an agent cancels a request waiting for a vault to open, the row leaves the unlock screen. The app logs the cancellation once. The same request used to appear again as a timeout. A cancelled search or listing across vaults no longer returns partial results from a vault that answered first.
- **The backdrop on a large window:** On a window larger than 1600 by 800, such as one full screen on a large display, the backdrop stopped short and the window's plain colour showed in bands at the foot, the side and behind the title bar; it now covers the window at any size.
- **An empty box under the search:** The search, holding the keyboard with nothing to suggest, drew an empty dropdown under the field; it opens only with something to list.
- **"1 items":** Counts of one item, such as Security's Left out of checks, say "1 item". The rest of the app now does the same: the search field's "Search 1 item", Share's "1 field", a project's "1 stage, 1 variable", a certificate's "warns at 1 day", the note after adding a shared item with one field left out, and the counts in Trash, imports, Security, Projects, Settings and request cards.
- **An empty folder in the search's suggestions:** A folder holding no items is suggested as "0 items", where it read " items".
- **Group by inside a folder:** The list's Recent menu no longer offers Group by inside a folder, where it could make only one group.
- **The line over Shared links:** Choosing Shared links in Security no longer fills the line above it.
- **An agent's folder on macOS and Linux:** Agents shows the folder an agent says it runs in with its slashes, `~/code/keypaste-services`, where it read `~ code keypaste-services`.
- **Agents' Repair and Disconnect:** A tool found connected after its page opened can now be repaired and disconnected without choosing another agent first.
- **Answers kept until lock name their items:** An agent's answers kept until the vault locks named their items "an item no longer in this vault"; they now name the item.
- **Where you're typing:** A password field now shows a caret after its dots, and the lock screen's and the vault screen's fields draw the accent line under them while you type and the red line when a password is refused; before, neither line drew, so nothing showed which field had the keyboard. Keyboard focus on a button or checkbox is now a whole rounded ring rather than a square one cut off on two sides over what sat beside it, and a field no longer draws a ring when clicked. Create a vault no longer draws a second line under an empty master password.
- **Undo and Restore in a notice:** The notice after deleting an item or a field drew its Undo or Restore with no width, so it could not be seen or clicked; it now shows.
- **Field names in Share:** A field whose name holds an underscore, such as `DATABASE_URL`, lost it in Share's list of fields, which read `DATABASEURL`.
- **A link shared with you:** Before it was opened, the sheet showed Send sign-in link and Send again, greyed out, beside Open; they now show only when keypaste must sign you in first.
- **Agents:** The chosen agent's heading could read "…" instead of its name; two agents asking in turn swapped places in the list; choosing a segment in an agent's settings dropped the keyboard; and the sentence saying how agents are answered never showed. It now sits on Every agent.
- **Settings' lists in the language in force:** Settings' option lists, such as Keep activity for, kept the language that was active when they first loaded until a restart.
- **Contrast:** Scrollbar thumbs, the segmented control's track and a table's resize line now read at 3:1 or more.
- **`keypaste update` names the update command:** When a copy installed by Scoop, Homebrew, apt or dnf is up to date, the text output now names the command that updates it, as its help says; before, only `--json` gave it.
- **Key file warning:** The note that a vault's key file isn't one keypaste or KeePassXC made now prints in the warning colour, says the vault opens only while that file stays as it is, and names `keypaste unlock-methods --new-keyfile` to switch; before, it read like an error on every command.
- **Waiting to unlock:** When an agent or `keypaste run` asks for a locked vault, keypaste's unlock card now comes up in the corner of the screen where its icon is, top right on a Mac and Linux and bottom right on Windows, and keypaste's window stays where it is. Type the master password there and press Return. The card takes no keys for its first second, so typing you had under way goes nowhere; before, the window came forward without the keyboard, and typing went to the app in front. Touch ID or Windows Hello asks only when you press its button, which comes first where it is on. Each request is one sentence, such as "Chrome asked to fill a login on northwind.dev.", and an agent's card has the agent colour's ring. The card's password stays masked, with no button to show it. The card shows no countdown, and a screen reader hears none. Esc closes the card, and the request keeps waiting on the unlock screen; if it runs out of time, the card says "Expired, nothing was given" until you dismiss it.
- **Touch ID or Windows Hello after your password:** Once your master password was right, the vault opened to agents, terminals and your browser while Touch ID or Windows Hello was still asking to be set up for the next lock, so a request could come up, or the browser come forward, under the system's prompt. The vault now opens once you answer, for all of them at once, and still opens if you cancel. A lock while it asks leaves the vault locked and wipes its key at once, Lock in the menus and `keypaste lock` work meanwhile, and the line under Unlock, now on the unlock card too, reads "Password correct. Confirm to use Touch ID next time." `keypaste lock` also stops an unlock while your password or YubiKey is still being checked, where it said there was nothing to lock and the vault then opened.
- **Waiting requests named with backslashes:** A waiting `keypaste run` row on Windows lost the backslashes of the command's path, on screen and to a screen reader.
- **A screen reader's press on Allow:** A card's allows read as unavailable to a screen reader while the card was not the focused window, which on a Mac VoiceOver's focus never changes. A press there now brings the card in front without answering, and the next press answers.
- **A card after Touch ID or Windows Hello:** A request's card that appeared as the system's unlock sheet closed could lose the focus to keypaste's own window; it takes it back, still disarmed.
- **A request keypaste could not answer:** When keypaste could not write its reply to an agent or `keypaste run` waiting for a locked vault, as when it gave up first, the request's row stayed on the unlock screen until it expired. It now leaves at once without bringing keypaste forward, and the audit log records it as cancelled.
- **Cards at 200% zoom:** A card's scale now settles once its layout is final, so a card with a list keeps its answers in view.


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

- **Open at login on a Mac:** After keypaste.app was moved, Open at login started nothing and Settings showed it as off. Open at login is now keypaste's own entry in System Settings › General › Login Items, which follows the app when it moves; an earlier Open at login moves there the next time you open keypaste. If macOS asks, allow keypaste there; Settings says when it is waiting.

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
