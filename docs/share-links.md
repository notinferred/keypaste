# Share links

keypaste encrypts what you share on your computer. The link carries the key. Anyone with the link can open it while it lasts unless you add a passphrase. Making a link on keypaste.com needs a free [keypaste account](#your-keypaste-account). Opening one needs no account.

## Make a link in the app

Choose Share beside the item's star. Choose the whole item or one field, then set the expiry and number of views. A whole item can include its title, username, password, website, notes and custom fields. One-time codes, private keys, passkeys and attachments stay behind. Each field's type tells keypaste whether to hide its value. A link can carry up to 16 KiB.

**Passphrase starts at None in the app.** Generate one makes six words. Type your own… takes at least 20 characters. The eye reveals the passphrase. Use Copy passphrase to send it separately from the link. The [terminal command](#make-a-link-in-a-terminal) generates one by default.

Choose Create and copy link. The sheet shows the link and its limits until you close it. Copy the link while it's there. keypaste doesn't keep the key.

In Security › Shared links you can revoke a link or choose Check status to see when it was opened. For a signed-in opening you can also see the email address. [Security](../SECURITY.md#publisher-statement) explains how long the service keeps these records.

## Open a link sent to you

A share link opens in keypaste, never in a browser: share.keypaste.com's page offers Open in keypaste, which hands the link to the app, and Get keypaste. File › Open share link… takes a pasted link. keypaste first asks whether it still opens, which spends nothing, and says so before anything is spent: "This opens once.", or how many more times it opens, and when it expires. For a link made by this version, that first check says nothing else, not who sent the link nor whether it needs a passphrase, so nobody holding the link can try passphrases without using a view. A link made by keypaste 1.0.0 to 1.0.2 still opens, its fields typed as keypaste would guess them, and keypaste 1.0.1 and 1.0.2 open a link made by this version, masking every field this one would. A link a newer keypaste made in a form this one can't read says to update: before anything is asked of the service where the link itself shows it, and otherwise once it was opened. The sheet says what opening tells the sender: "Opening tells them you received it as bob@example.com." while you're signed in to a keypaste account, which the open then sends, or "Opening tells them it was opened." If keypaste.com no longer takes your sign-in, nothing opens and no view is used: the sheet asks you to sign in again rather than opening the link without it. Open then uses a view and fetches it. If it needs a passphrase, the sheet asks for it then: "This link needs the passphrase its sender gave you. Opening it used a view; typing the passphrase uses no more." A wrong one says so and can be typed again as often as needed without using another view, while the sheet stays open. keypaste decrypts it here, names the sender, "From alice@example.com", as keypaste.com knows them, and shows its fields in the sheet: a value its type masks stays masked until you press its eye, and each value's copy icon copies it; then Save to Personal, naming the vault it saves to, which makes a new item in No folder under the link's title, tagged `shared` and listed under Shared with me, with a last line in its notes such as "Shared by alice@example.com on 29 Nov 2026". It says what it did and offers Undo. What it shows, or holds while it waits for the passphrase, stays until you save it or close the sheet, and while the link won't open again, closing, Lock and Quit first ask "This link won't open again. Close anyway?". A lock keypaste must make, such as the idle lock, closes the sheet and the unlock screen says the share is gone. If the link no longer opens, can't be reached or doesn't decrypt, the sheet says so and whether a view was used, with Try again where it can help. A link made on another host asks before keypaste fetches anything from it. A link opened while every vault is locked waits for the unlock. Opening a link needs no account.

## Your keypaste account

Making a link on keypaste.com needs a free keypaste account. Signed out, Share… asks for your email, and Return sends a sign-in link. Open it on this computer: its page hands it to keypaste, which finishes signing in, but only if this computer asked for that sign-in; a link somebody else asked to be mailed to you does nothing, and keypaste says it was started on another computer. If you open the email on a computer without keypaste, its page shows a code: type it into the waiting sheet. Settings › Account shows the account you're signed in to and signs this computer or every computer out. To request deletion, email contact@keypaste.com from the account's address. Confirming deletion signs out every computer and stops the links opening at once. [Security](../SECURITY.md#publisher-statement) explains what happens to the account and its records. The app and `keypaste account` share one sign-in.

## Make a link in a terminal

```sh
keypaste share github.com
keypaste share github.com --field item --views 2 --ttl 2h
```

`keypaste share` copies the link to the clipboard, or prints it with `--reveal` (`--print` before 1.0.1). It shares the item's password unless `--field` names another field, or `item` for the whole item. A link works for 24 hours and opens once unless `--ttl` (5 minutes to 7 days) and `--views` (1 to 10) say otherwise. The recipient also needs a passphrase of six generated words, which keypaste prints on standard error beside the link's terms, once, to send another way than the link; it is in neither the link nor the audit log, but a script or terminal that records standard error records it too. `--passphrase` asks for your own of at least 20 characters instead, read as one line of standard input when piped, and `--no-passphrase` makes a link that opens without one, protected only by its views and time. `--to` labels the link in your own list and is never sent.

```sh
keypaste share ls
keypaste share revoke <id>
keypaste share open <link> --add
```

`share ls` lists your links, `share revoke` ends one by the id `share ls` shows, or every expired one with `--expired`, and `share open` opens a link sent to you, spending one view: `--add` puts it in your vault as a new item and `--reveal` prints it. It first says how many opens are left, such as `this link opens 2 more times; opening it uses one`, and asks `Open it? [y/N]`; no spends nothing. Signed in, it opens as you, as the app does, so the sender sees who opened it, and it says `opening tells its sender you received it as you@example.com, and when` before asking. `--yes` skips the question, and a piped run must pass it. A passphrase is asked for once the link is open; a mistyped one is asked again, up to three tries, without using another view, and a piped run reads it once as the line after any master password. `keypaste account login` signs this computer in; the app and the CLI share one sign-in. While the desktop app has the vault open, `share`, `share revoke` and `share open --add` send their change to the app, which asks you first and never shows a value: the link it would make, with its item, field, views, expiry and how it is sealed, the link it would end, or the item it would add from a link and who sent it. The app makes the link with your account and hands it back to be copied or printed; `--endpoint` can't be used then, and if copying fails the command ends the link, as when it makes one itself. `share open --add` reaches the app before it opens the link, so an app that doesn't answer, or is older than this version, spends no view.

## Terms of use

keypaste asks you to agree to its [terms of use](desktop.md#terms-of-use) the first time you send a sign-in link or make a link on keypaste.com. Opening a link someone sent you, and sharing through your own service with `--endpoint`, ask nothing.
