# Fill a password in your browser

Sign in to websites with the logins in your vault, without copying anything.

**Before you start:**

- keypaste open, with your vault unlocked.
- keypaste's extension added to Chrome, Edge, Brave, Firefox or LibreWolf. [keypaste.com/download](https://keypaste.com/download/) links to it.

## Pair your browser

You do this once for each browser.

1. keypaste sets your browser up by itself within 30 seconds of the extension being added. To check, open **Settings › Browser**: under **Browsers**, your browser shows **On**. If it shows **Off**, turn on its switch.
2. In your browser, click the keypaste icon in the toolbar, then click **Pair this browser…**. The extension shows a code.
3. keypaste asks, for example, "Pair Chrome with keypaste?" with a code. If it matches the extension's code, click **Pair**. If it doesn't, click **Deny**.

![The extension showing its pairing code beside keypaste asking to pair Chrome](images/pair-browser.png)

## Fill a login

1. Go to a website's sign-in page.
2. Click the keypaste icon in the username field. It lists your logins for this website by title.
3. Choose one. keypaste fills the username and password.

A login fills on its own website when it has a username, a password and a website. On a site you have no login for yet, click **New login…** in the list to save one in keypaste.

## If it doesn't work

- **The list says keypaste is locked.** Click **Unlock…** in the list. keypaste comes forward; unlock your vault and it steps back so you can choose your login.
- **"Can't reach keypaste."** Open keypaste, and check that your browser shows **On** in **Settings › Browser**. If it says another program answers its extension, that program took keypaste's place; turn on the switch to put keypaste back.
- **On Ubuntu, Firefox or Chromium never reaches keypaste.** Ubuntu installs them as Snaps, which keypaste doesn't support. Use a browser your package manager installs instead, as [Browser fill](../browser-fill.md#snap-browsers) says.
- **Your login isn't listed.** Check the item's website. A login is listed on the same site or one of its subdomains, and only over the same kind of address, so a login saved for `https://` isn't listed on an `http://` page.

## Related

- [Install keypaste](install-keypaste.md)
- [Unlock your vault](unlock-your-vault.md)
- [Full details](../browser-fill.md): which pages fill, what is recorded, and the limits
