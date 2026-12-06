# What keypaste sends over the network

keypaste keeps your vault in a file on your computer and works on it there. This page lists every request the keypaste app, the `keypaste` command, the MCP bridge (`keypaste mcp`), the browser relay and the browser extension can make: what starts it, where it goes, what it sends, and what stops it. Every request also shows the server your IP address, as any request on the internet does. [PRIVACY](../PRIVACY.md) says what keypaste keeps of what it receives, and [THREATS](../THREATS.md) T-9 what can still go wrong.

## Local use sends nothing

With Check for updates automatically off, Send crash reports off (its default) and no keypaste account, keypaste sends nothing while you use a vault file: unlocking it, reading and changing items, agents' requests through the bridge, `keypaste run`, the shell hook and browser fill make no request. keypaste's processes talk to each other over a local pipe on Windows or a Unix socket on macOS and Linux, which only your account can open and which never leaves the computer.

The update check is the one request keypaste makes without your asking each time: it is on by default in the desktop app, so turn it off in Settings › General for keypaste to send nothing unless you ask. The `keypaste` command and the bridge never check for updates.

[How this is checked](#how-this-is-checked) says what holds this, and its limits.

## Every request

| Request | Started by | Goes to | Sends | Stopped by |
|---|---|---|---|---|
| Update check | The desktop app 10 seconds after it opens and every 24 hours while Check for updates automatically is on, at once when you turn it on, and Check now. Only an installed copy checks: on macOS the app outside its disk image, on Windows the MSI's install, on Linux the AppImage; a copy run from the disk image, an archive or a source build never does | `GET https://dl.keypaste.com/latest.json` | The running version, as its `User-Agent` | Settings › General › Check for updates automatically, on by default |
| Update download | Update to … | `GET https://dl.keypaste.com/v<version>/<package>.sha256`, then the package | The running version, and by the package's name which platform and processor your computer has | Not choosing Update |
| Crash reports | The desktop app, after it stops working or hits an error it didn't expect, and at its next start for reports still waiting; the first send waits 30 seconds after a start | `POST https://api.keypaste.com/v1/crash` | The report, which [PRIVACY](../PRIVACY.md#crash-reports) lists and Settings › Advanced › Diagnostics shows before it is sent | Settings › Send crash reports, off until you turn it on and agree to the terms of use |
| Account sign-in | Sign in in the app, or `keypaste account login` | `POST https://api.keypaste.com/v1/account/login`, then that sign-in's poll every 2 seconds until the link is used or expires; opening the emailed link on this computer, or typing its code, confirms it | Your email address; then the sign-in's id and its one-time secrets | Not signing in |
| Account status, sign-out and deletion | `keypaste account status`, Sign out and Delete account in Settings › Account, `keypaste account logout` and `delete` | `https://api.keypaste.com/v1/account` | This computer's sign-in token | Not asking |
| Making a share link | Share… in the app, or `keypaste share`, which the app makes while it holds the vault | `POST https://api.keypaste.com/v1/share`, or the server `--endpoint` names | The item encrypted on your computer, which the service can't open, its views and expiry, a fingerprint of the code that cancels it, the running version, and your sign-in token on keypaste.com | Not sharing |
| A share link's status | Check status in Settings › Share links, which also asks after a link is made there, and `keypaste share ls` | `GET /v1/share/<id>` for each live link, and in the app `GET /v1/share/<id>/receipt` for who opened it | Each link's id, and for who opened it its cancel code | `keypaste share ls --offline` |
| Cancelling a share link | Revoke link, and `keypaste share revoke` | `DELETE /v1/share/<id>` | The link's id and its cancel code | Not cancelling |
| Opening a share link | The app's receive sheet, from a `keypaste:` link or File › Open share link…, and `keypaste share open` | The link's own service: `GET /v1/share/<id>` to say how many opens are left, then `POST /v1/share/<id>/open` once you choose Open | The link's id, and your sign-in token when you are signed in to a keypaste account, which the sheet and the command say first; the key stays in the link and is never sent | Not opening; a link made on another host is fetched only once you agree |

The share and account requests carry the running version as their `User-Agent`; crash reports carry none. None carries anything from your vault but the encrypted item a share link holds.

## Pages keypaste hands to your browser

Help, the terms of use, an item's website, a tool's install page and a reminder's page open in your browser, and only when you click them. keypaste hands the address to your system's browser and sends nothing itself; the browser makes the request, under its own settings.

## Programs an update starts

To check a downloaded update before it installs, the app runs the system's own tools: `hdiutil`, `codesign` and `spctl` on macOS, and PowerShell's `Get-AuthenticodeSignature` on Windows. They can ask Apple, or the authority that issued keypaste's signing certificate, whether the signature still stands. They run only after you choose Update.

## The browser extension and relay

keypaste's browser extension makes no request of its own: it talks only to keypaste on your computer, through the relay the browser starts by native messaging, and the relay only to the app over the local socket or pipe. Your browser updates the extension from its store, under the browser's own settings. A login you fill belongs to the page, which sends it where its form says when you sign in ([THREATS](../THREATS.md) T-60).

## What keypaste never sends

Your vault file, your master password, your key file, any value, name or note in the vault except an item you share, which goes encrypted, your audit log, and which agents and apps you allow. keypaste opens a vault only as a file on your computer: a vault path that is a web address or a `data:` URI is refused (Unreleased), since KeePassLib, the KeePass engine keypaste uses, would otherwise read and write it over the network.

## Settings that change where requests go

- `HTTPS_PROXY`, `HTTP_PROXY`, `ALL_PROXY` and `NO_PROXY` send keypaste's requests through the proxy they name, as for any .NET program.
- `KEYPASTE_SHARE_URL` and `KEYPASTE_CRASH_URL` may name only a development server on this computer (`localhost` or `127.0.0.1`).
- `keypaste share --endpoint` makes a link on a share server you run; your sign-in token is never sent to one.

## How this is checked

- **The build.** keypaste's own code reaches the network only through its share, account, crash and update clients: each project's banned symbols fail the build for any other use of HTTP, sockets or DNS ([ARCHITECTURE](ARCHITECTURE.md#rules-the-build-holds)).
- **Local use.** `LocalUseTests` in `tests/Keypaste.Processes.Tests` runs in every desktop-gates CI job, on Linux, macOS and Windows. In a home with Check for updates automatically and Send crash reports off and no account, it runs `keypaste set`, `get`, `ls` and `generate` on a vault; then starts the app through its own start on a headless display, unlocks the vault and copies a password; while the app holds the vault, has the bridge ask it for the vault's item names and runs `keypaste doctor` and `keypaste log`; keeps the app running 35 seconds, past its first update check and its crash reports' first send; and locks and quits.
- **How it sees a request.** Every process gets `HTTP_PROXY`, `HTTPS_PROXY` and `ALL_PROXY` naming a listener in the test, so any HTTP request through .NET's client reaches that listener instead of the internet, and is kept there by its first line. Inside the app's process, .NET's own events for every outbound socket connection, name lookup and HTTP request are recorded as well, so one that bypasses the proxy is seen too; connections to Unix sockets, keypaste's local IPC, are left out. The test fails on any connection the listener sees and any connection, lookup or request the app's record holds, but its own probe.
- **It can't pass by seeing nothing.** The app's process first sends one probe request, which the listener must see and the app's record must hold as its request and its one connection, and a second test runs `keypaste share open` with the same proxy and requires the listener to see it ask for api.keypaste.com. A run whose watch is not working fails.

Its limits:

- The `keypaste` command and the bridge are watched through the proxy only: a connection or name lookup in them outside .NET's HTTP client, or through a client that turned the proxy off, would go unseen. The build's banned symbols keep keypaste's own code from making one; a library it carries could. The shipped command is compiled ahead of time, without .NET's event tracing, so the proxy is the one watch that also works on it.
- The update check is not exercised: a source build can't update itself, so it has no updater. The app's own tests hold that the switch stops the check.
- It watches one session of common use; what it doesn't do, such as browser fill or the shell hook, rests on the build's banned symbols and on review.
- The extension is not part of it; its source makes no request of its own, only native messages to keypaste.
