# What keypaste sends over the network

keypaste keeps your vault in a file on your computer and works on it there. This page lists every request the keypaste app, the `keypaste` command, the MCP bridge (`keypaste mcp`), the browser relay and the browser extension can make: what starts it, where it goes, what it sends, and what stops it. Every request also shows the server your IP address, as any request on the internet does. [PRIVACY](../PRIVACY.md) says what keypaste keeps of what it receives, and [THREATS](../THREATS.md) T-9 what can still go wrong.

## Local use sends no more than a website's name

keypaste is local: your vault is a file on your computer, and using it, unlocking it, reading and changing items, agents' requests through the bridge and browser fill, makes no request but one: the app asks for the icon of a website it shows. keypaste's processes talk to each other over a local pipe on Windows or a Unix socket on macOS and Linux, which only your account can open and which never leaves the computer. keypaste doesn't call itself offline, because it isn't by default:

- The desktop app's update check is on by default, and Settings › About › Check for updates automatically turns it off. The bridge never checks for updates, and the `keypaste` command checks only when you run `keypaste update` (1.0.2).
- Crash reports are on by default (unreleased; 1.0.2 and earlier send none until you turn them on), and Settings › About › Diagnostics › Send crash reports turns them off. The app sends one only after it stops working or hits an error it didn't expect.
- Website icons (unreleased) are asked for while a vault is open, by the website's registered name alone. The answers are saved, so an unlock asks for none it has. Offline mode stops them.
- Everything else is a request you make yourself, such as making, checking or opening a share link or signing in to a keypaste account. Opening a share link someone sent you, and making one on your own server with `keypaste share --endpoint`, need no account.

With the update check and crash reports off, keypaste asks only for website icons unless you ask for more, and with Offline mode on it sends nothing.

## Offline mode

Unreleased: Settings › General › Offline mode stops every request on this page that keypaste makes, the ones you ask for included. Share, Sign in and Check for updates say that Offline mode is on, and so do `keypaste share`, `share open`, `share revoke`, `account login`, `account logout` and `update`, which make no request; `keypaste share ls` lists the links it knows without asking about them. A request under way as you turn it on is ended. Your other settings keep their values and work again when you turn it off. A crash report made while it is on stays on this computer and is sent after you turn it off, if crash reports are on then; turning crash reports off deletes the reports kept. Agents, terminals and your browser still reach keypaste, over the local pipe or socket.

The setting is `offline_mode` in `app.toml`. If a later version wrote a value there that this one doesn't know, keypaste sends nothing, as if Offline mode were on, and keeps that value until you change the setting. If the file can't be read when the app starts, keypaste sends nothing until it can: General says so, a change you make in Settings is refused, and the file is left as it is. If it can't be read later, the app goes on with the settings it has: turning on Offline mode, or turning off crash reports or update checks, works until you quit and says it wasn't saved, any other change is refused, and the `keypaste` command sends nothing. The app saves such a change once the file reads again, at the next unlock, change or opening of Settings. If you delete a file the app has read while it runs, it is written again at the same moments with the settings the app has; if a `keypaste` command made a new one first, only crash reports or update checks you turned off, and Offline mode if you turned it on, are written into that. An answer you put in the file yourself stays. With the app closed, a deleted file goes back to the defaults: crash reports and update checks on, Offline mode off. Uninstalling with Offline mode on takes your sign-in from this computer and says it wasn't ended on the server. keypaste 1.0.2 and earlier don't know the setting and don't follow it.

[How this is checked](#how-this-is-checked) says what holds this, and its limits.

## Every request

| Request | Started by | Goes to | Sends | Stopped by |
|---|---|---|---|---|
| Update check | The desktop app 10 seconds after it opens and every 24 hours while Check for updates automatically is on, at once when you turn it on, and Check for updates. Only an installed copy checks: on macOS the app outside its disk image, on Windows the MSI's install, on Linux the AppImage; a copy run from the disk image, an archive or a source build, or one a package manager installed, never does | `GET https://dl.keypaste.com/latest.json` | The running version, as its `User-Agent` | Settings › About › Check for updates automatically, on by default |
| Update check from the command line | `keypaste update` | `GET https://dl.keypaste.com/latest.json` | The running version | Not running it |
| Update download | A check that finds a release, or Update now | `GET https://dl.keypaste.com/v<version>/<package>.sha256`, then the package | The running version, and by the package's name which platform and processor your computer has | Turning off Check for updates automatically, and not choosing Update now |
| Crash reports | The desktop app, after it stops working or hits an error it didn't expect, and at its next start for reports still waiting; the first send waits 30 seconds after a start | `POST https://api.keypaste.com/v1/crash` | The report shown in Settings › About › Diagnostics before it is sent, including the error type, keypaste version and operating system | Settings › About › Diagnostics › Send crash reports, on by default, or Offline mode |
| Website icons | The desktop app, while a vault is open, for each website whose item is on screen in the item list or open: once, then again when it is on screen after seven days, or after five minutes when no usable answer came. The answers are saved with a key the vault gets in the first save after one came, at the latest its lock's. A vault that is never saved gets none, such as a read-only one, or one a YubiKey unlocks until you change something in it, and is asked about again after each lock. At most 200 in any minute, and none for five minutes after the library refuses or can't be reached, whatever locks | `GET https://icons.notinferred.com/v1/<site>` | The website's registered name, such as `github.com`: no subdomain, path, port or user name, and nothing else about the item, the app or you. A name that isn't on the public internet, an IP address and a site hosted under a shared platform's name are never asked for | Offline mode |
| Account sign-in | Send sign-in link or Send again in the app, or `keypaste account login` | `POST https://api.keypaste.com/v1/account/login` | Your email address | Not signing in |
| Checking for confirmation | At once after sending the link, then every 2 seconds while waiting, and on confirmation here. Temporary failures can delay retries for up to 2 minutes at a time | `POST https://api.keypaste.com/v1/account/login/<id>/poll` | The sign-in's id and this computer's secret for checking it | Successful sign-in, cancellation, expiry or a final failure. After temporary failures keypaste can retry until a minute past expiry |
| Confirming by link | Opening the emailed link in keypaste on the computer that asked for it | `POST https://api.keypaste.com/v1/account/confirm` | The sign-in's id and the secret in the link | No matching sign-in pending here |
| Confirming by code | Submitting the six digits from the sign-in page in the app or while `keypaste account login` waits | `POST https://api.keypaste.com/v1/account/login/<id>/code` | The sign-in's id, this computer's secret for checking it and the code | Not submitting a code |
| Account status | `keypaste account` or `keypaste account status` | `GET https://api.keypaste.com/v1/account` | This computer's sign-in token | No sign-in on this computer |
| Signing out here | Settings › Account › Sign out of this computer, `keypaste account logout`, or uninstalling through the app or `keypaste uninstall` without `--yes` | `DELETE https://api.keypaste.com/v1/account/token` | This computer's sign-in token | No sign-in on this computer |
| Signing out everywhere | Confirming Sign out of every computer in Settings › Account, or `keypaste account logout --everywhere` | `DELETE https://api.keypaste.com/v1/account/tokens` | This computer's sign-in token | No sign-in on this computer |
| Making a share link | Share… in the app, or `keypaste share`, which the app makes while it holds the vault | `POST https://api.keypaste.com/v1/share`, or the server `--endpoint` names | The item encrypted on your computer, which the service can't open, its views and expiry, a fingerprint of the code that cancels it, the running version, and your sign-in token on keypaste.com | Not sharing |
| A share link's status | Check status in Security › Shared links, which also asks after a link is made there, and `keypaste share ls` | `GET /v1/share/<id>` for each live link, and in the app `GET /v1/share/<id>/receipt` for who opened it | Each link's id, and for who opened it its cancel code | `keypaste share ls --offline` |
| Cancelling a share link | Revoke link, and `keypaste share revoke` | `DELETE /v1/share/<id>` | The link's id and its cancel code | Not cancelling |
| Opening a share link | The app's receive sheet, from a `keypaste:` link or File › Open share link…, and `keypaste share open` | The link's own service: `GET /v1/share/<id>` to say how many opens are left, then `POST /v1/share/<id>/open` once you choose Open | The link's id, and your sign-in token when you are signed in to a keypaste account, which the sheet and the command say first; the key stays in the link and is never sent | Not opening; a link made on another host is fetched only once you agree |

Offline mode stops every one of them.

The icon library counts the requests for each website by day, and [What is counted](https://github.com/notinferred/icons#what-is-counted) says what it keeps. Like any server, it sees your IP address while it answers. The app saves the answers on this computer, also that a website has no icon, encrypted with a key kept in the vault whose items have those websites ([Files](files.md)).

The share and account requests carry the running version as their `User-Agent`; crash reports and icon requests carry none. None carries anything from your vault but the encrypted item a share link holds and the website name an icon request asks for.

## Pages keypaste hands to your browser

Help, the terms of use, an item's website, a tool's install page and a reminder's page open in your browser, and only when you click them. keypaste hands the address to your system's browser and sends nothing itself; the browser makes the request, under its own settings.

## Updates your system makes

1.0.2: a `.deb` or `.rpm` from keypaste's repository makes no request of its own for updates. Your system's apt or dnf asks dl.keypaste.com for the repository's signed metadata and the packages it names, on the schedule and settings your system keeps.

## Programs an update starts

To check a downloaded update before it installs, the app runs the system's own tools: `hdiutil`, `codesign` and `spctl` on macOS, and PowerShell's `Get-AuthenticodeSignature` on Windows. They can ask Apple, or the authority that issued keypaste's signing certificate, whether the signature still stands. They run once a check finds a release, before anything installs.

## The browser extension and relay

keypaste's browser extension makes no request of its own: it talks only to keypaste on your computer, through the relay the browser starts by native messaging, and the relay only to the app over the local socket or pipe. Your browser updates the extension from its store, under the browser's own settings. Next extension: the extension tells keypaste its version, which Settings › Browser shows beside the pairing, and keypaste compares it with the version it was built to expect, never asking a store. While the extension is older, and Offline mode is off, it asks Chrome or Edge to check its store at most once an hour, which is the browser's own update check made sooner, not a request of keypaste's; Firefox has no such call. A login you fill belongs to the page, which sends it where its form says when you sign in ([THREATS](../THREATS.md) T-60).

## What keypaste never sends

Your vault file, your master password, your key file, any value, name or note in the vault except an item you share, which goes encrypted, and the registered name of an item's website, which asks for its icon, your audit log, and which agents and apps you allow. keypaste opens a vault and its key file only as files: a path that is a web address or a `data:` URI is refused (1.0.1), since KeePassLib, the KeePass engine keypaste uses, would otherwise read and write it over the network.

A vault or key file you keep on a network share or a mounted network drive, such as a Windows `\\server\share` path, SMB or NFS, is a file to keypaste, but your system reads and writes it over that network, encrypted as the vault is on any disk. On Windows, opening a file on a `\\server` path can send that server your Windows sign-in's NTLM credentials, as for any program that opens one. A sync folder such as Dropbox or iCloud Drive is a local file that the sync app sends.

## Settings that change where requests go

- `HTTPS_PROXY`, `HTTP_PROXY`, `ALL_PROXY` and `NO_PROXY` send keypaste's requests through the proxy they name, as for any .NET program.
- `KEYPASTE_SHARE_URL` and `KEYPASTE_CRASH_URL` may name only a development server on this computer (`localhost` or `127.0.0.1`).
- `keypaste share --endpoint` makes a link on a share server you run; your sign-in token is never sent to one.

## AI tools that Connect sets up

Agents › Connect and `keypaste setup` register the bridge with an AI tool, by writing its configuration file (VS Code, Cursor, Claude Desktop) or by running the tool's own `mcp add` command (Claude Code's `claude`, Codex's `codex`, Gemini CLI's `gemini`, Devin's `devin`). That command is the tool's, not keypaste's, and it can make requests of its own, such as a version or sign-in check, under that tool's settings; keypaste sends nothing through it. The tool itself talks to its model's service as it always does, and what an agent is given from your vault goes with it, which [THREATS](../THREATS.md#assumptions-and-scope) leaves out of scope.

## How this is checked

- **The build.** keypaste's own code reaches the network only through its share, account, crash, update and site icon clients: each project's banned symbols fail the build for any other use of HTTP, sockets or DNS ([ARCHITECTURE](ARCHITECTURE.md#rules-the-build-holds)). Each of them sends over a transport from one place, which refuses while Offline mode is on, and a rule test fails when any other code opens a connection.
- **Local use.** `LocalUseTests` in `tests/Keypaste.Processes.Tests` runs in every desktop-gates CI job, on Linux, macOS and Windows. In a home with Check for updates automatically and Send crash reports off, no account and no item with a website, it runs `keypaste set`, `get`, `ls` and `generate` on a vault. It then starts the app through its own start on a headless display, with Core's real updater and the icon library, which a source build and a test otherwise lack, and with a crash report waiting and the crash endpoint pointed at the test's listener. The app must say at once that its crash sender and its update schedule are not running, and delete the waiting report. It unlocks the vault and copies a password; while the app holds the vault, the bridge asks it for the vault's item names and `keypaste doctor` and `keypaste log` run. Nothing may have been seen by then. Last, it presses Check for updates, the person asking. A second run has only Offline mode on, with update checks and crash reports as they come, a report waiting and an item with a website; there Check for updates, `keypaste update` and `keypaste share open` must reach nothing either. A third has an item whose address holds a user name, a subdomain, a port and a path, and requires one request, for the icon of its registered name, and nothing else.
- **How it sees a request.** Every process gets `HTTP_PROXY`, `HTTPS_PROXY` and `ALL_PROXY` naming a listener in the test, so any HTTP request through .NET's client reaches that listener instead of the internet, and is kept there by its first line. Inside the app's process, .NET's own events for every outbound socket connection, name lookup and HTTP request are recorded as well, so one that bypasses the proxy is seen too; connections to Unix sockets, keypaste's local IPC, are left out.
- **It can't pass by seeing nothing.** The app's record must hold one name lookup the test asks for first. Check for updates must reach the listener as `CONNECT dl.keypaste.com:443` and appear in the app's record as its request and connection, so the update check's own transport is shown to be watched both ways. Another test runs `keypaste share open` with the same proxy and requires the listener to see it ask for api.keypaste.com. A run whose watch is not working fails.

Its limits:

- The `keypaste` command and the bridge are watched through the proxy only: a connection or name lookup in them outside .NET's HTTP client, or through a client that turned the proxy off, would go unseen. The build's banned symbols keep keypaste's own code from making one; a library it carries could. Their build turns off .NET's event tracing and startup hooks, as the shipped, ahead-of-time compiled command has neither, so the app's in-process watch can't be loaded into them.
- That the switches stop the timed requests is shown by the app's own state, at once, rather than by waiting out the 10 seconds before the first update check and the 30 before crash reports' first send; the app's unit tests hold that the state is what schedules them.
- It watches one session of common use; what it doesn't do, such as browser fill, rests on the build's banned symbols and on review.
- The extension is not part of it; its source makes no request of its own, only native messages to keypaste.
