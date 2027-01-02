# Browser fill

keypaste's browser extension fills logins from the desktop app in Chrome, Edge, Brave, Firefox and LibreWolf. You ask for each fill. keypaste records the page's origin before it releases anything.

## 1. Install the extension

Install the desktop app first. Get the extension from the Chrome Web Store, Microsoft Edge Add-ons or Firefox Add-ons via [keypaste.com/download](https://keypaste.com/download/). keypaste answers only its own extension.

The app sets the browser up by itself: at start and every 30 seconds, wherever the extension is installed and no manifest answers it, it writes the manifest that lets the browser start keypaste. It never replaces another program's manifest, and never sets up a browser you turned off. When another program takes keypaste's place in a browser keypaste set up, the app says so once.

To find the extension it lists the folders in each browser's profiles folder and asks only whether these names exist, opening no file there:

- Chrome, Chromium, Edge and Brave: `Extensions/kabnajpeogcbndlfgibmhiichfkgpdla` or `Extensions/fnecgepocmpbfaplbgmoolfkaphlbfpc` in each profile named `Default` or `Profile <n>`.
- Firefox and LibreWolf: `prefs.js` and `extensions`, to tell a profile, and `extensions/browser@keypaste.com.xpi`.

An extension loaded unpacked, or a browser whose profiles are outside its usual folder, isn't found; turn it on yourself.

<a id="snap-browsers"></a>

On Linux, keypaste supports browser fill only in a browser your system's package manager installs, such as Firefox from Mozilla's apt repository or Google Chrome's `.deb`. A Snap or Flatpak browser isn't supported, and Ubuntu installs Firefox and Chromium as Snaps.

Settings › Browser in the app lists the browsers on this computer, each as On, Off or what is in the way. In a terminal, `keypaste browser` does the same for every browser keypaste supports:

```sh
keypaste browser
keypaste browser on chrome
keypaste browser on --found
```

`keypaste browser` lists each browser, which program it starts for keypaste's extension, and whether the extension is installed. `on` names this keypaste where the browsers read it; another program's manifest is left unless you add `--replace`, as Settings asks first. `on --found` does the app's check once. `off` removes keypaste's own and keeps the browser off. LibreWolf reads Firefox's, and on Windows and macOS Brave reads Chrome's, so each pair turns on and off together. `browser-hosts.toml` in keypaste's home keeps which browsers keypaste set up and which you turned off.

## 2. Pair the browser

Choose **Pair this browser…** in the extension. Compare the code in keypaste with the one in the extension. Pair only if they match. One pairing per browser serves every unlocked vault on this computer.

A refusal holds the next pairing request back for a minute. Each further refusal doubles the wait, up to an hour. Settings lists paired browsers, each with Unpair….

If the app is closed, **Open keypaste** on the setup page or in the toolbar popup can start it before you pair. You still need to compare the codes.

### Keeping the extension up to date

Your browser updates the extension from its store. From extension 1.0.3, Settings › Browser shows the version beside the pairing once it connects. Earlier extensions show as **old extension**. A browser host that passes on no version leaves the space blank.

When an extension is older than the app expects, its row shows Update…. An extension that reports its version can ask Chrome or Edge to check the store up to once an hour, unless Offline mode is on. It restarts to apply the update once idle. You can also check by hand.

- Chrome, Edge and Brave: open `chrome://extensions`, `edge://extensions` or `brave://extensions`, turn on Developer mode and press Update.
- Firefox, which has no way for the extension to ask: open `about:addons`, press the gear button and choose Check for Updates.

The app compares the reported version with its own minimum for updates, 1.0.1. It never asks the store. You can have an older extension without seeing **Update…**.

## 3. Fill a login

Click in a login field to see matching logins from every unlocked vault. The list shows usernames and uses titles to tell similar names apart or when there is no username. Pick one to fill it. Putting the cursor in a field by script opens nothing.

Click the field icon, use the [fill shortcut](#5-a-sign-in-split-across-pages) or right-click and choose **Fill login** to fill the only match without the list. This works in a recognised login field with no warning and no frame from another site. All vaults in the app must stay unlocked throughout the request. You can also pick a login in the toolbar popup.

- An item matches a page on its own host or a subdomain, with the same scheme and port. On an `http` page, a single-label host, or a form that posts to another site, the list says so before you pick.
- The extension takes the site from the browser's tab. For a form inside another page it checks the address of the [sign-in frame](#sign-in-frames) too.
- Save the site's address on the login you want to fill. Expired logins stay out of the list. You can hide an item from browser fill in its Details.
- keypaste respects KeePassXC's exclusions on items and folders and Strongbox's AutoFill exclusion. Its own records in `.keypaste` stay out of the list.
- With every vault locked, choose Unlock… in the list. Unlock in keypaste, then return to the browser.
- If the page doesn't take a fill, the notice lets you retry or choose **Open in keypaste**. Click in keypaste's window before you type. keypaste asks before discarding any unsaved edit.
- An item set to match any page on its domain can appear on both `login.example.com` and `www.example.com`. The app has no switch for that setting yet. Sites that share a sign-in can list each other's logins. The list names the site you're on.

## 4. Codes, new passwords and saving

- **One-time codes.** Click in a code field and pick a login to fill its current code. The list leaves out logins known to have no code. Where the site has one box per digit, the extension fills them in order.
- **The code icon.** On a page with a code field, the extension can check for a possible match before you click. It checks again after a lock or unlock and, after a negative answer, when you return to the page. The icon disappears only when every vault is open and keypaste finds no code for the site.
- **A new password.** Click the icon in a new-password field, or right-click and choose **Make a password**. keypaste's [generator](desktop.md#new-item-and-the-generator) opens over the browser and names the site. The page gets nothing until you press **Apply**. **Cancel** gives it nothing. A click in the field itself only offers the button that opens the generator.
- **What the site takes.** keypaste tries the field's `passwordrules` first, then its own site rules, then a simple `pattern`. The generator starts from them and says when a setting can't go there. A site's rules can weaken the password, so check its strength before using it.
- **When nothing is filled.** If the page goes, its field changes or another page asks, the window says that nothing was filled. The password stays there to copy. Locking closes the window.
- **Older versions.** An extension before 1.1.2 can't use the window. keypaste says to update it. With an older keypaste, the extension says to update keypaste.
- **Drafts.** Apply fills the password and its confirmation. On a sign-up form keypaste keeps a draft until you save or cancel. Saving or generating for a different username leaves a named draft alone and adds a second login.
- **Automatic saving.** By default, a new login can save when the page shows a way to sign out or confirms sign-up. A notice offers Edit and Undo. Turn off **Save new logins by themselves** in the extension's settings to be asked first. A missing username, a possible match in an open vault or a conflicting draft still needs your answer.
- **Saving a login.** After you submit a password you typed or generated, the save bar or toolbar popup can ask whether to save it. A sign-in with a username keypaste recognises gets no save offer. This also applies to an email keypaste filled for that username. A sign-up can keep both username and email. New logins take the site's name and go in No folder.
- **Password changes.** Updates always ask. The bar or toolbar popup offers **Update** when just one login matches the site and its username matches too. Otherwise **Choose in keypaste…** lets you pick the account or save a new login.
- **Undo.** The bar offers Undo for 30 seconds. You can also undo a recent save or update in the toolbar popup for up to 30 minutes, until the vault locks. The login must be unchanged. Undoing an update also needs the old password in the item's [history](desktop.md#restore-an-earlier-version).
- **What keypaste checks.** The extension checks usernames and passwords before sending them. The app also refuses references, placeholders and characters the vault can't store. Enter references and placeholders in keypaste itself. A fill follows a reference only by item ID.
- **What the browser keeps.** A submitted password can wait in memory for up to two minutes, even if keypaste locks. **Not yet** leaves the offer in the toolbar popup. **Not now** clears it. Saving, closing the tab, leaving the site or unpairing in the extension also clears it.
- **Never save on this site** stops offers and automatic saves. You can still right-click a field and choose **Save this login**. Paired browsers share one [list of sites](files.md#keypastes-home) on this computer. Each sends the site's scheme and host when a vault is unlocked. Remove a site in Settings › Browser. If the list is full or unreadable, the extension keeps your choice until it can add the site. A waiting choice can add a site back later. Remove it in that browser's extension settings.
- **Unlocking from the browser.** The unlock card names the browser, site and request. For a vault the card can't open, use [keypaste's window](desktop.md#open-and-unlock-a-vault). Touch ID or Windows Hello can ask at once. One request can wait up to 45 seconds. After unlock, keypaste finishes that request. Unlocking to see a list fills nothing. On a new login's save offer, **Open keypaste** or **Unlock** can finish the save once the extension checks the matches again.
- **Typing during unlock.** The extension helps keep typing and pastes out of the page while keypaste opens. On Windows the unlock card can take the keyboard after you press Unlock. Wait until keypaste's password box has the keyboard. Type your master password only there.

## 5. A sign-in split across pages

- **Only what the page shows.** A page with only a username field gets the username. The password stays in keypaste until a page shows its field.
- **Email.** An email-only box can use the login's Email field if it holds one address and the username isn't an email. A box that accepts either gets the username.
- **The next page.** In the same tab on the same site, click the field icon, use the shortcut or choose **Fill login** or **Fill one-time code** from the field's menu. Within two minutes of each fill, this can fill the password after the username or the code after either, without showing a list. Each part fills once. A new pick starts over. The extension forgets the sign-in when you close the tab or leave the site.
- **The fill shortcut.** Press `Ctrl+Shift+U` on a Mac or `Alt+Shift+U` on Windows and Linux. It works in the field you're typing in or, with none, in the page's first login field. You can change the keys in your browser's extension settings.

### Sign-in frames

- An HTTPS sign-in frame on the same site fills like the page. For example, `login.example.com` can appear inside `www.example.com`. Over HTTP, keypaste refuses a frame whose scheme, host or port differs from the page's. The extension refuses sandboxed frames.
- For a frame from another site, both sites must use HTTPS. The frame gets only its own logins. keypaste recognises Apple's sign-in on `www.icloud.com` and `icloud.com`. For other sites it asks in its own window, and only when a login matches the frame.
- The surrounding page can draw over the frame. Allow a frame only on a page you trust. Approval applies to that browser's pairing. In Settings › Browser › Allowed sign-in frames, choose Stop allowing to make keypaste ask again.
- When the shortcut looks for a login field outside the frame you're typing in, it skips frames that need your approval.

In 10 minutes a paired browser can open the generator 20 times. It can propose 5 saves, updates or drafts per origin (scheme, host and port) in 10 minutes and 30 across sites in an hour. A refused automatic save counts only toward the hourly limit. keypaste refuses further requests until the limit passes.

## What is logged

The [audit log](audit-log.md) records the page's origin before a login or code leaves keypaste. Both a list choice and a direct fill of the only match show as `picked`. A later part of that sign-in shows as `continued`. For a frame, the log names its page too. Activity log shows your browser's fills and pairings as yours. After 30 days, lookups become one line per pairing per day.

The log also records sign-in frame choices, passwords applied for a page, saves, updates, drafts, discarded drafts and Undo. An automatic save shows as `saved-unasked`. If keypaste can't record a change, it doesn't save it.

## Limits

- Check the site before you fill. A login can also match a subdomain, a site that shares a sign-in or a whole domain if the item allows it. Once filled, the page and the extension both have the password.
- keypaste relies on the paired extension to identify the site and report which login you requested. Pair only when you started it and the codes match.
- A site can learn from the icon whether you may have a code for it. Where you have none, it may also learn whether a vault is locked. The check gives no information about other sites. It leaves no log entry.
- keypaste relies on the extension to report your answer, the submitted password and whether sign-in succeeded. A page can imitate the save bar.
- A paired browser can bring up the unlock card. Unlocking opens the vault for other paired browsers and connected agents too. Their usual rules still apply.
- A matching page on the same site can receive the next part of a sign-in at your request. Only the extension can check that it's the same tab.
- A sign-in frame you trusted, or one keypaste knows, can be drawn over by the page it is in, and a trust covers every page of both hosts.

See [what a paired browser can receive](security-model.md#browser-fill) and [what can go wrong during a fill](../THREATS.md#a-browser-asks-for-a-login).
