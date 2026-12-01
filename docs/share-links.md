# Share links

A share link sends one item, or some of its fields, to someone else. The item is encrypted on your computer, only ciphertext goes to keypaste.com, and the key is in the link, so whoever holds the link can open it until its views or its time run out. Making a link needs a free [keypaste account](#your-keypaste-account); opening one needs none.

## Make a link in the app

The share button beside an item's star, or Share… in its menu, makes a link in one step: the whole item is checked, or pick the fields it carries, then Create and copy link. The link is copied and stays in the sheet, with Copy, until Done, under "Opens once. Expires in 24 hours." or the terms you chose; Revoke link takes it back. keypaste doesn't keep the link's key, so copy it then: Settings › Share links lists each link and its status but can't show the link again. Its Check status also says who opened each link, "Opened by bob@example.com · 29 Nov", "Opened (not signed in) · 29 Nov" or "Not opened yet", as keypaste.com recorded it. A link carries the item's title, username, password, website, notes and custom fields, each marked protected or not; its one-time code and attachments stay behind, and a link holds 16 KB at most. Choose an expiry, a number of views and an optional passphrase. The item is encrypted on this machine and only ciphertext goes to api.keypaste.com; the key is in the link. Whoever holds the link can open it until its views or time run out ([THREATS](../THREATS.md)).

## Open a link sent to you

A share link opens in keypaste, never in a browser: share.keypaste.com's page offers Open in keypaste, which hands the link to the app, and Get keypaste. File › Open share link… takes a pasted link. keypaste first asks whether it still opens, which spends nothing, and says so before anything is spent: "This opens once. After you open it, the link stops working.", or how many more times it opens, and when it expires. It names the sender, "From alice@example.com", as keypaste.com knows them, and says what opening tells them: "Opening tells them you received it as bob@example.com." while you're signed in to a keypaste account, which the open then sends, or "Opening tells them it was opened." If keypaste.com no longer takes your sign-in, nothing opens and no view is used: the sheet asks you to sign in again rather than opening the link without it. Open then fetches it, with its passphrase if it has one, decrypts it here and shows its fields in the sheet: click a value to copy it, rest the pointer on a protected one to see it, then Add to vault, which makes a new item at the vault's top level under the title you give, tagged `shared` and listed under Shared with me, with a last line in its notes such as "Shared by alice@example.com on 29 Nov 2026", or Add to an item's field, which replaces that field on an item you pick and keeps the old value in its history. Each says what it did and offers Undo; adding one field leaves the sheet on the others. What it shows stays until you add it or close the sheet, and while the link won't open again, closing, Lock and Quit first ask "This link won't open again. Close anyway?". A lock keypaste must make, such as the idle lock, closes the sheet and the unlock screen says the share is gone. If the link no longer opens, can't be reached or doesn't decrypt, the sheet says so and whether a view was used, with Try again where it can help. A link made on another host asks before keypaste fetches anything from it. A link opened while every vault is locked waits for the unlock. Opening a link needs no account.

## Your keypaste account

Making a link on keypaste.com needs a free keypaste account. Signed out, Share… asks for your email, and Return sends a sign-in link. Open it on this computer: its page hands it to keypaste, which finishes signing in, but only if this computer asked for that sign-in; a link somebody else asked to be mailed to you does nothing, and keypaste says it was started on another computer. If you open the email on a computer without keypaste, its page shows a code: type it into the waiting sheet. Settings › Account shows the account you're signed in to, signs this computer or every computer out, and deletes the account, which stops its links opening. The app and `keypaste account` share one sign-in.

## Make a link in a terminal

```sh
keypaste share github.com
keypaste share github.com --field item --views 2 --ttl 2h --passphrase
```

`keypaste share` copies the link to the clipboard, or prints it with `--print`. It shares the item's password unless `--field` names another field, or `item` for the whole item. A link works for 24 hours and opens once unless `--ttl` (5 minutes to 7 days) and `--views` (1 to 10) say otherwise. `--passphrase` asks for one of at least 20 characters that the recipient must also type; `keypaste generate --words 6` makes one. `--to` labels the link in your own list and is never sent.

```sh
keypaste share ls
keypaste share revoke <id>
keypaste share open <link> --add
```

`share ls` lists your links, `share revoke` ends one by the id `share ls` shows, or every expired one with `--expired`, and `share open` opens a link sent to you, spending one view: `--add` puts it in your vault as a new item and `--reveal` prints it. `keypaste account login` signs this computer in; the app and the CLI share one sign-in. While the app holds the vault, make or revoke links in the app, or run `keypaste lock` first.

## Terms of use

keypaste asks you to agree to its [terms of use](desktop.md#terms-of-use) the first time you send a sign-in link or make a link on keypaste.com. Opening a link someone sent you, and sharing through your own service with `--endpoint`, ask nothing.
