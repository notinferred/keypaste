# Fill a password in your browser

Sign in to websites with the logins in your vault, without copying anything.

**Before you start:**

- keypaste open, with your vault unlocked.
- keypaste's extension added to Chrome, Edge, Brave, Firefox or LibreWolf. [keypaste.com/download](https://keypaste.com/download/) links to it.

## Pair your browser

You do this once for each browser.

1. keypaste sets your browser up by itself within 30 seconds of the extension being added. To check, open **Settings › Browser**: under **Browsers**, your browser shows **On**. If it shows **Off**, turn on its switch.
2. In your browser, click the keypaste icon in the toolbar, then click **Pair this browser…**. The extension shows a code.
3. Compare the codes in keypaste and the extension. If they match, click **Pair**. If they differ, click **Deny**.

![keypaste asking to pair Chrome, with the code to compare, Deny and Pair](images/pair-browser-dark.png)

## Fill a login

1. Go to a website's sign-in page.
2. Click in the username field to see your logins for this website.
3. Choose one. keypaste fills the fields the page shows.

To fill the only match without opening the list, click the field icon. If keypaste needs you to choose or read a warning, it shows the list first.

If you have no login saved, sign in as usual. keypaste can [save the login](../browser-fill.md#4-codes-new-passwords-and-saving) once the site shows you're signed in.

## If it doesn't work

- **The list says keypaste is locked.** Click **Unlock…** in the list. Unlock in keypaste, then choose your login in the browser.
- **Can't reach keypaste.** Open keypaste and check that your browser shows **On** in **Settings › Browser**. If another program answers the extension, turn on the switch to put keypaste back.
- **On Ubuntu, Firefox or Chromium never reaches keypaste.** Ubuntu installs them as Snaps, which keypaste doesn't support. Use a browser your package manager installs instead, as [Browser fill](../browser-fill.md#snap-browsers) says.
- **Your login isn't listed.** Check the item's website. Normally the host or one of its subdomains must match, with the same scheme and port. [Browser fill](../browser-fill.md#3-fill-a-login) explains other matches and which logins stay hidden.

## Related

- [Install keypaste](install-keypaste.md)
- [Unlock your vault](unlock-your-vault.md)
- [Full details](../browser-fill.md): which pages fill, what is recorded, and the limits
