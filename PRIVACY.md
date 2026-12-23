# keypaste privacy policy

Version 2026-12-08.

Dan I Ochoa Barrios, an individual doing business as keypaste ("keypaste", "we", "us"), publishes keypaste and runs its services. This policy says what keypaste's app, command line, MCP bridge, browser extension, services and website send to us, what we keep, and what you can ask of us. Our [terms of use](https://keypaste.com/terms/) cover the rest.

## What we never receive

Your vault, your master password, your key file, the secrets, notes and names inside your vault, your activity log, and which apps and agents you allow. keypaste keeps your vault in a file where you choose and never sends it to us. The command line sends us only what its `share` and `account` commands send: the share links you make, check, cancel and open, and your keypaste account's sign-ins. The MCP bridge sends us nothing. The browser extension talks only to the keypaste app on your own computer. With update checks and crash reports off, keypaste sends nothing unless you ask, such as by making or opening a share link or signing in. [What keypaste sends](https://github.com/notinferred/keypaste/blob/main/docs/network.md) lists every request it can make, what starts it, what it sends and what stops it.

## Crash reports

Crash reports are off unless you turn them on, with Send crash reports in the app's Settings. While they're on, the desktop app sends a report when it stops working or hits an error it didn't expect.

A report holds: keypaste's version and build; your operating system, its version number and your processor type; the .NET version; roughly how long the app had been running; which part of the app was open; the date; the type of error; and the names of keypaste's code functions involved, with their positions in the code.

A report never holds: anything from your vault; your master password or key file; error messages; file names or paths; environment variables; agent or app names; your activity log; your user or computer name; or any identifier for you or your installation.

A report waits on your computer until it can be sent, and you can see it under Settings › About › Diagnostics. Turning reports off stops collection and deletes reports waiting to be sent. Reports go over HTTPS to api.keypaste.com. We keep a report 90 days after the same failure was last reported, and a deleted report can remain in PlanetScale's backups until those expire. Only keypaste's maintainers read them. Because a report holds no identifier, we can't find your particular report; if you ask, we can delete every report for a given version.

## Update checks

The desktop app checks for updates by default: it asks dl.keypaste.com whether a newer version exists when it opens and once a day, until you turn off Check for updates automatically in Settings › About, and whenever you choose Check for updates there. That request tells us only the version you run and, as any request does, your IP address; once a check finds a newer version, the app downloads it, which also tells us which package your computer needs. The MCP bridge never checks for updates, and the command line checks only when you run `keypaste update`, sending the same.

## Share links

`keypaste share` encrypts a value on your computer before uploading it. Our services store only the encrypted value, which they can't open because the key stays in the link, along with how many views are left, when the link expires, and a fingerprint of the code that cancels it. A link opens 1 to 10 times within 5 minutes to 7 days. It is deleted after its last view, within about 30 minutes after it expires, or when you cancel it. Making a link on keypaste.com needs a keypaste account. Opening a link needs none: the keypaste app or command line asks our services for the encrypted value, which tells them the link's id and your IP address, and decrypts it on your computer. The share page in your browser never decrypts or shows it. Whoever holds a link made with a keypaste account can see that account's email address. When you open a link in the keypaste app while signed in to a keypaste account, the app sends your sign-in token, and we record your account's email address with when you opened it; otherwise we record only when it was opened. We show these records to the link's maker and delete them 30 days after the link was made.

## Your keypaste account

You sign in to a free keypaste account with your email address and a link we email you. The account holds your email address, when you made it, a fingerprint of each computer's sign-in token with when it was made and last used, and which of your live share links it made. It holds nothing from your vault.

A token is deleted after 180 days unused, and an account unused for 180 days is deleted with its share links. A sign-in request, and our count of the sign-in emails sent to an address, are deleted within a day. We keep the account until you ask us to delete it by emailing contact@keypaste.com from its address; keypaste 1.0.2 and earlier can also delete it, under Settings › Account or with `keypaste account delete`. Deleting it deletes its address, tokens and live share links, though PlanetScale's backups can hold them until those expire.

## The keypaste newsletter

If you enter your email address in the form on keypaste.com, we add it to the keypaste newsletter: keypaste news, such as new releases, and keypaste Cloud when it's ready. There's no confirmation step. We store your address and when it was added, and use it only to send you keypaste news. Every newsletter email has a link to unsubscribe, and unsubscribing deletes your address; we keep no record of it, though PlanetScale's backups can hold it until those expire. You can also email contact@keypaste.com from that address and we will delete it.

## The website

keypaste.com and its subdomains set no cookies and run no advertising. They count visits with Cloudflare Web Analytics, which records the page, the site that linked to it, your country, browser, operating system and device type, and how fast the page loaded, without cookies or an identifier for you. Cloudflare keeps the detail 7 days and a sample for six months. We see totals and don't sell them. The home page asks GitHub for keypaste's star count from your browser, so GitHub sees that request under [its own privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

## Your IP address

Every request to our services and website reaches Cloudflare, which sees your IP address to deliver it. Our services use it for a moment to limit how many requests one address can make, and we don't log it with what you sent. To limit sign-in emails, we keep a keyed fingerprint of it that changes daily and can't be turned back into the address without our key, until the day ends (UTC).

## Who processes data for us

- **Cloudflare**, Inc. runs our services and website, sends our email through Cloudflare Email Service and counts visits.
- **PlanetScale**, Inc. stores share links, crash reports, keypaste accounts and the newsletter's addresses, in the United States (AWS us-east-1).

We don't sell or share personal information, and we don't use it for advertising. We disclose information only to these processors or when the law requires it.

## Your choices and rights

You can turn crash reports off at any time, cancel a share link you made, and ask us to delete your keypaste account or your email address. Depending on where you live, such as California, the European Union or the United Kingdom, you may have the right to know what personal information we hold about you, to have it corrected or deleted, and to complain to a data protection authority. Email contact@keypaste.com and we will answer within 30 days. We hold almost nothing that identifies you: at most your email address, if you made a keypaste account or subscribed to the newsletter.

Our services are in the United States, so information you send them is processed there.

## Children

keypaste isn't directed at children under 13, and we don't knowingly collect their personal information.

## Changes

We post changes at keypaste.com/privacy with a new date. If a change affects crash reports, the app stops sending them until you agree to the new terms.

## Contact

contact@keypaste.com
