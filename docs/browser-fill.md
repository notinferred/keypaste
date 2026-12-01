# Browser fill

keypaste's own browser extension fills logins from the desktop app into Chrome, Edge, Brave, Firefox and LibreWolf. Nothing fills unless you pick a login, and every fill is logged with the page's origin. It works while the app holds a vault unlocked.

## 1. Install the extension

Install the desktop app first, then keypaste's extension for your browser; [keypaste.com/download](https://keypaste.com/download/) links it. keypaste answers only its own extension, never KeePassXC-Browser.

Settings › Browsers in the app, or `keypaste browser` in a terminal, makes keypaste the program each browser starts for the extension:

```sh
keypaste browser
keypaste browser on
```

`keypaste browser` lists each browser, which program it starts for keypaste's extension, and whether the extension is installed. `on` names this keypaste where the browsers read it, replacing another program's; `off` removes keypaste's own. LibreWolf reads Firefox's, and on Windows and macOS Brave reads Chrome's, so each pair turns on and off together.

## 2. Pair the browser

In the extension, choose Pair this browser…. keypaste asks "Pair Chrome with keypaste?" with a code: pair only if the extension shows the same code. One pairing per browser serves every vault unlocked on this computer.

A refusal holds the next pairing request back for a minute, up to an hour. Settings lists paired browsers, each with Unpair….

## 3. Fill a login

Click keypaste's key icon in a login field. It lists the page's logins from every unlocked vault by title, never a password. Pick one and it fills at once.

- An item matches a page on its own host or a subdomain, with the same scheme and port. On an `http` page, a single-label host, or a form that posts to another site, the list says so before you pick.
- The extension takes the site from the browser's tab, never from the page, and refuses a login form in a frame from another site.
- Any item with a username, a password and a website can fill.
- With every vault locked, Unlock… in the list brings keypaste forward on that vault's unlock, then hides it again once the vault opens.
- New login… in the list opens a new login in keypaste, titled with the page's site, with the page's address as its website.

## What is logged

A fill is a line in the [audit log](audit-log.md) with the page's origin, written before the login leaves keypaste. Activity, in Agents, lists your browser's fills and pairings as you, in that browser. Its lookups, which list a page's logins by title and release no password, are folded into one line per pairing per day after 30 days.

## Limits

- A filled password belongs to the page and the extension from then on, whose scripts or updates can send it anywhere.
- Whoever holds a pairing's key can list the login titles of any site it names, and get a login by claiming a pick on that site. Anything that can start keypaste as the browser can show you a pairing request, with a code that differs from your browser's: pair only when you started it.
- A page that fools you into picking a login, or a compromised page of the site itself, gets the login picked there. Whoever controls a subdomain of an item's website has its login listed there.

[SECURITY](../SECURITY.md) and [THREATS](../THREATS.md) (T-48, T-50, T-58, T-59 and T-60) set out the guarantees.
