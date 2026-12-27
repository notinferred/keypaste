# Browser fill

keypaste's own browser extension fills logins from the desktop app into Chrome, Edge, Brave, Firefox and LibreWolf. Nothing fills unless you pick a login, and every fill is logged with the page's origin. It works while the app holds a vault unlocked.

## 1. Install the extension

Install the desktop app first, then keypaste's extension for your browser; [keypaste.com/download](https://keypaste.com/download/) links it. keypaste answers only its own extension, never KeePassXC-Browser.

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

In the extension, choose Pair this browser…. keypaste asks "Pair Chrome with keypaste?" with a code: pair only if the extension shows the same code. One pairing per browser serves every vault unlocked on this computer.

A refusal holds the next pairing request back for a minute, up to an hour. Settings lists paired browsers, each with Unpair….

### Keeping the extension up to date

Your browser updates keypaste's extension from its store, once each store has approved the new version: Chrome and Edge look every few hours, Firefox once a day. Unreleased: once the extension has connected since keypaste started, Settings › Browser names its version beside the pairing, such as "Chrome · extension 1.0.3"; one from before 1.0.3, which doesn't say its version, shows "old extension", and pointing at its row says why. A browser host left from an earlier keypaste, which passes on no version, shows none.

When the extension is older than keypaste expects, pointing at its row says which version keypaste expects, and the row has Update…. Meanwhile the extension asks Chrome or Edge to check its store each time it connects, at most once an hour, and restarts to apply an update once it holds nothing a restart would lose: no request waiting on keypaste or on your answer, no login waiting for its bar, no Undo still open, no draft login and no sign-in waiting for its next part; it looks again each minute. Update… says how to update now:

- Chrome, Edge and Brave: open `chrome://extensions`, `edge://extensions` or `brave://extensions`, turn on Developer mode and press Update.
- Firefox, which has no way for the extension to ask: open `about:addons`, press the gear button and choose Check for Updates.

The version is the extension's own word, and keypaste asks no store which version is current. It expects a new version only once Chrome, Edge and Firefox all list it.

## 3. Fill a login

Click in a login field, or on keypaste's key icon in it. It lists the page's logins from every unlocked vault by title, never a password. Pick one and it fills at once. Only your own click opens the list, on a field nothing covers; a page focusing the field, or its scripts clicking it, opens nothing.

- An item matches a page on its own host or a subdomain, with the same scheme and port. On an `http` page, a single-label host, or a form that posts to another site, the list says so before you pick.
- The extension takes the site from the browser's tab, never from the page, and refuses a login form in a frame from another site; since extension 1.0.3 (Chrome and Firefox; Edge has 1.0.1), a sign-in frame fills as [Sign-in frames](#sign-in-frames) says.
- Any item with a username, a password and a website can fill.
- An item hidden from browser fill, by KeePassXC's own setting on it or a folder above it, is never listed. keypaste's own records in `.keypaste` are never listed either, and are marked so KeePassXC's extension does not offer them.
- With every vault locked, Unlock… in the list brings keypaste forward on that vault's unlock, then hides it again once the vault opens.
- Unreleased, for the next extension: a login the page lists can be opened in keypaste, to edit it or copy from it. keypaste shows it over the browser, only when it matches the page, and the browser keeps the keyboard until you click. If you have unsaved work open in keypaste, it asks about that first.
- New login… in the list opens a new login in keypaste, titled with the page's site, with the page's address as its website.
- An item whose "any page on its domain" switch is on is listed on every page of its registrable domain, such as `www.example.com` for a login saved on `login.example.com`. Sites that share one sign-in, as Apple's password-manager-resources lists them, such as `envato.com` and `themeforest.net`, list each other's logins. The list names the page's site either way.

## 4. Codes, new passwords and saving

These come with extension 1.0.3 (Chrome and Firefox; Edge has 1.0.1); keypaste already answers them.

- **One-time codes.** A code field has the key icon: one marked `one-time-code`, one named or labelled as a code, such as "Verification code" or `otp`, or a code split into one box per digit. Picking a login there fills its current one-time code and nothing else of it, a digit per box, logged with the page's origin like a fill. A code goes only into a field found as a code field. Unreleased, for the next extension: keypaste marks which listed logins may have a one-time code, and sends nothing of the code until you pick one; and a code field has no icon when keypaste is unlocked and no login for the site has a one-time code. The extension asks keypaste only for that yes or no, once for a page with a code field, again after a vault locks or unlocks, and again when you return to a page that was told no. So a one-time code you save in keypaste while the page is open is noticed when you go back to it. While a vault is locked and none of the others has one, the icon stays.
- **A new password.** A new-password field has the key icon: one marked `new-password`, the second of a password and its confirmation, or a sign-up form's password. Clicking in it asks keypaste for a password, shown masked with Use, Another one and Not now. It meets the field's `passwordrules`, then the rules keypaste's bundled library lists for the site, then the field's `pattern` where it is simple, such as `[a-z0-9]{8,16}`, and otherwise keypaste's default of 20 characters; the field's `minlength` and `maxlength` hold either way. The password is kept in the vault's generator history before it reaches the page. Use, or Enter in the field, fills it into the field and its confirmation; keypaste then keeps a draft login for the site with it, until you save it or press Cancel in keypaste's bar, which removes the draft. Unreleased: when you save or generate for another username than the draft's, keypaste adds a second login and leaves the draft. Unreleased, for the next extension: keypaste also makes a password from the length and characters you choose, or a passphrase, within what the site takes, and says how strong it is. The ones you only try stay in keypaste's memory; the one you apply or copy goes to the generator history and the audit log.
- **Saving and updating.** After you sign up, change a password or sign in with a password you typed, keypaste's bar at the top of the page offers Save, Not now and Never for this site for a new login, or Update and Not now when one saved login matches and has the username the form sent. The bar is drawn apart from the page, which can neither read it nor restyle it, and sends keypaste only your answer. Only a form you send yourself, by its button or Enter, with a password you typed or a generated one you chose, gets a bar; a page's own scripts can't raise one. A sign-in keypaste filled, or one for a username keypaste already holds, gets no bar. Unreleased, for the next extension: neither does one with an email keypaste filled in place of a login's username, which counts as that login. The extension holds the password only in its background's memory, until you answer, the tab closes or leaves the site, keypaste locks, or two minutes pass. Never for this site is kept in the extension, whose options page lists those sites with Remove. Unreleased, for the next extension: each paired browser hands its sites to keypaste, which joins them into one list for every browser paired on this computer, kept in [a file of its own](files.md) and in no vault. Settings › Browser shows it, with Remove. The browser sends only the page's scheme and host, and once keypaste is unlocked; until then, and while the list is full or can't be read, it keeps the choice itself and still doesn't offer there. A site you remove comes back if another browser hands over an older list with it later. When several match, or the one that matches has another username, Choose in keypaste… opens keypaste's own window, centred on the screen, listing each by title, username, last change and folder, with Update, Cancel and Save as new login. An update keeps the old password in the item's history where the vault's history limits allow. The bar shows Undo for 30 seconds after a save or update, and keypaste can take back the last one for up to 30 minutes, or until the vault locks. A new login is titled with the site, such as `github.com`, and saved in the folder you choose or in No folder. Unreleased: a username or password that is a reference or holds a placeholder, such as `{REF:…}` or `{NOTES}`, or one that makes KeePass 2 do something, such as `{CMD:…}` or put in a value from outside the item, such as `{GROUP}` or `%API_KEY%`, isn't saved from a browser; write it in keypaste yourself. One holding a character keypaste can't store isn't saved either. A fill follows a reference only when it carries its item's ID. Unreleased, for the next extension: a new login may save by itself, once the page shows a way to sign out or, after a sign-up, says to check your email or that the account was created, with a notice and Undo. On any other page the extension asks. You can turn this off in the extension. keypaste still asks when the login has no username, when an open vault already has one with that username, or the email you typed beside it, as its username or in its Email field, anywhere on the site's domain, or when the site has a draft login with another username or password. Replacing a password always asks. Unreleased, for the next extension: a sign-up form with an email and a username keeps both, the email in the new login's Email field.
- **Unlocking from the browser.** When every vault is locked, a request from your paired browser puts keypaste's unlock card for that vault over the browser, or [its window for one the card can't open](desktop.md#open-and-unlock-a-vault), saying which browser asks to do what on which site, with Touch ID or Windows Hello asked at once where they reopen it. Once you unlock, keypaste finishes that request alone and gives the page the keyboard back. You type the master password only into keypaste, never the browser; if the browser ever asks for it, it isn't keypaste. The request waits 45 seconds, and one is held at a time. Meanwhile the extension's popup says "Unlocking in keypaste…" and changes by itself when it ends; it also tells keypaste being locked, not running and this browser not being paired apart, and Pair this browser… on a locked keypaste asks you to unlock first.

## 5. A sign-in split across pages

These come with extension 1.0.3 (Chrome and Firefox; Edge has 1.0.1); keypaste already answers them.

- **Only what the page shows.** A pick fills only the fields the page shows: a page with only a username field gets the username, and the password stays in keypaste until a page shows its field. Unreleased, for the next extension: a box that asks only for an email gets the one in the login's Email field, unless the username is an email itself or that field holds no single address. A box that takes either, such as "Email or username", gets the username.
- **The next page.** Within two minutes, a click on keypaste's key icon on a page of the same site fills the part of that login left with no list: the password after the username, then the item's current one-time code in a code field; after you pick a login's one-time code, the next click fills its username and password the same way. Each part fills once, each click renews the two minutes, and picking a login again starts over. keypaste decides it, not the extension, checking the pairing, the login, the site, the two minutes and the parts left, and logs it as continuing your pick. The extension keeps what may continue for the tab it filled, and forgets it when you close the tab or leave the site.
- **The fill shortcut.** ⌃⇧U on a Mac, or Alt+Shift+U on Windows and Linux, does what a click on the key icon does, in the field you're typing in or, with none, in the page's first login field: the username, or the password when the page shows no username. On the next page of a sign-in it fills the part left with no list. Your browser's settings for extension shortcuts change the keys.

### Sign-in frames

- A sign-in form in a frame of the page's own site, such as `login.example.com` inside `www.example.com`, fills as the page does, over `https` only; keypaste fills no frame of another address over `http`, and the extension refuses a sandboxed frame.
- One from another site inside an `https` page, such as Apple's sign-in on iCloud, is offered only that site's logins, never the page's; in an `http` page it fills nothing. keypaste knows Apple's on `www.icloud.com` and `icloud.com`, and asks once, in its own window, about any other: "Allow sign-in from idmsa.apple.com on www.icloud.com?". It asks only when one of your logins is for the frame's site. The page around the frame can draw over it, so allow a frame only on a page you trust. The answer is kept for that browser's pairing; Settings › Browser lists the frames you allowed under Allowed sign-in frames, and Stop allowing makes keypaste ask again.
- The fill shortcut reaches into a frame only when keypaste already fills it there, and never asks you to allow one.

A browser may ask for 20 passwords in 10 minutes. Next extension: passwords you only try in its popup don't count, up to 300 in 10 minutes, and each one you apply or copy counts toward the 20. A browser may also propose 5 saves, updates or drafts on one site in 10 minutes, and 30 in an hour across sites. Unreleased: a login that keypaste wouldn't save by itself counts only toward the 30. Past that keypaste refuses until the window passes.

## What is logged

A fill is a line in the [audit log](audit-log.md) with the page's origin, written before the login leaves keypaste, as `picked`, or `continued` for the part left of a sign-in split across pages, naming the page it was picked on and the frame's page when it was in a frame. So are a code fill, a sign-in frame you trusted, refused or removed, a generated password, and each save, update, draft, removed draft and undo, each written before the vault is saved, a new login saved by itself as `saved-unasked`; a write whose line can't be written isn't made. The Activity log, in Security, lists your browser's fills and pairings as you, in that browser. Its lookups, which list a page's logins by title and release no password, are folded into one line per pairing per day after 30 days.

## Limits

- A filled password belongs to the page and the extension from then on, whose scripts or updates can send it anywhere.
- Whoever holds a pairing's key can list the login titles of any site it names, in the next extension with which of them may have a one-time code, and get a login by claiming a pick on that site. Anything that can start keypaste as the browser can show you a pairing request, with a code that differs from your browser's: pair only when you started it.
- Unreleased, for the next extension: a site can learn whether you may have a one-time code for it, from whether its code field gets the icon, and, where you keep none, whether a vault is locked. It learns nothing about other sites. Whoever holds a pairing's key can ask that about any site, at most 60 times in 10 minutes until keypaste quits, with no line in the log.
- A page that fools you into picking a login, or a compromised page of the site itself, gets the login picked there. Whoever controls a subdomain of an item's website has its login listed there, and with its switch on, any page of its domain; a site the shared sign-in library groups with the item's gets it listed too.
- A page can draw a lookalike of keypaste's bar, but it saves nothing without keypaste. Whoever holds a pairing's key can claim your answer and save or update a login on a site it names. Undo refuses if the login has changed since. To undo an update, the item's history must still hold the previous version. That you sent a login which saves by itself is the extension's word, so a compromised one can add new logins with nobody asked. A saved password is whatever the form held when the extension read it.
- Whoever holds a pairing's key can put keypaste's unlock card in front of you. Unlocking for a browser opens the vault for every agent and browser, not only that request.
- For two minutes after a fill, any page of the item's site gets the part left with one click on the key icon and no list. That it is the same tab is the extension's word, which keypaste can't check.
- A sign-in frame you trusted, or one keypaste knows, can be drawn over by the page it is in, and a trust covers every page of both hosts.

[SECURITY](../SECURITY.md) and [THREATS](../THREATS.md) (T-48, T-50, T-58 to T-60, T-68 to T-71 and T-80) say how this version keeps the laws, and what it can't prevent.
