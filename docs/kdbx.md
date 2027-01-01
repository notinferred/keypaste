# What keypaste keeps in a KeePass file

keypaste keeps everything in a KDBX file the person owns, and that file must stay theirs: readable by KeePassXC and other KeePass apps, with nothing in it that only keypaste understands unless it is keypaste's own bookkeeping. This page lists every field, tag and hidden key keypaste writes or reads, and why each is the one it is. It is offered to other KeePass projects as a starting point: anything here another app finds useful can be read, written or proposed as a shared name.

Three rules decide every entry below:

1. **KeePass's own structure first.** A value goes in a standard element (Title, UserName, Password, URL, Notes, Tags, Times, Expires, the icon, attachments, history, the Recycle Bin) wherever one fits, because every KeePass app reads those.
2. **Another app's name before a new one.** Where an established app already names something, such as KeePassXC's `otp` field or KeePass2Android's `KP2A_URL_1`, keypaste writes that name and does not invent its own.
3. **keypaste-only data is hidden data under one prefix.** What only keypaste needs is kept in KDBX custom data, which KeePass apps keep without showing, under keys beginning `keypaste.`. A name other apps might share is proposed to them first, and never invented alone under a new prefix ([below](#proposing-shared-names)).

keypaste reads and writes the KDBX 4 format through KeePassLib and writes no format of its own ([security law 6](security-model.md#security-laws)). CI checks files keypaste writes with real KeePassXC 2.7 or later ([law 14](security-model.md#security-laws)).

## File version

keypaste writes KDBX 4.0, or KDBX 4.1 when the file holds something only 4.1 can: an entry whose password-quality check is off (`QualityCheck`, [below](#browser-and-report-flags)), an entry or group in the Recycle Bin that remembers where it came from (`PreviousParentGroup`), tags on a group, a custom icon with a name or a modification time, or a modification time on the database's own custom data. KeePassLib picks the lowest version that holds everything in the file, so a vault with none of these stays 4.0. keypaste's own records other than a project's turn the password-quality check off ([below](#keypastes-own-records)), so a vault that holds one is 4.1. Projects, stages and the links to them need nothing of 4.1. The upgrade that splits a `.env` entry puts it in the Recycle Bin, where it remembers its group, so a vault that had one is 4.1. A file older than KDBX 4 is saved as KDBX 4.

KDBX 4.1 is described in [KeePass's KDBX 4.1 notes](https://keepass.info/help/kb/kdbx_4.1.html). KeePassXC implements it from 2.7.0 ([its changelog](https://github.com/keepassxreboot/keepassxc/blob/develop/CHANGELOG.md), "Implement KDBX 4.1 [#7114]", released 2022-03-21), and its reader maps `QualityCheck` to excluding an entry from its reports ([`KdbxXmlReader.cpp`](https://github.com/keepassxreboot/keepassxc/blob/2.7.0/src/format/KdbxXmlReader.cpp)), so law 14 holds for 4.1 files. An app that reads only 4.0 may refuse a 4.1 file or drop its 4.1 elements when it saves.

## Entries

### Standard fields

| Element | keypaste uses it for |
|---|---|
| Title | What the item is called. |
| UserName | A login's, server's or database's user name. |
| Password | The item's main secret. An API key keeps its key in a named field instead ([below](#field-names)). |
| URL | The website it opens and fills on; a server's or database's address stays in Host. |
| Notes | Free text. Notes are a value: they reach an agent only as an approved field. |
| Tags | The person's tags, plus the tags [below](#tags). |
| IconID | Drawn as the item's kind ([below](#kind)); read for a kind only while the item keeps none. |
| Expires, ExpiryTime | When the item expires; Security lists items about to. |
| Times: LastAccessTime, UsageCount | When the person last copied from the item and how often ([below](#use)). |
| History | Earlier versions, restorable. |
| Binary (attachments) | Files kept in the item. |
| AutoType | Read, to type the item as KeePass and KeePassXC would, and kept; keypaste never changes it. |

### Kind

An item's kind, such as login or card, is kept in the entry's custom data as `keypaste.kind`, with one of these values:

| `keypaste.kind` | Kind | Icon written | CXF credential |
|---|---|---|---|
| `login` | Login | 1, World | `basic-auth` |
| `api_key` | API key | 13, MultiKeys | `api-key` |
| `card` | Card | 66, Money | `credit-card` |
| `identity` | Identity | 9, Identity | `person-name`, `address` |
| `secure_note` | Note | 7, Notepad | `note` |
| `ssh_key` | SSH key | 29, TerminalEncrypted | `ssh-key` |
| `server` | Server | 3, NetworkServer | `custom-fields` |
| `database` | Database | 26, Disk | `custom-fields` |
| `wifi` | Wi-Fi network | 12, IRCommunication | `wifi` |
| `project` | A project's variables | 30, Console | `custom-fields` |

The values are the names keypaste's agent tools already use for kinds, so a vault and an agent never need a translation. The icon numbers are KeePass's standard icon indices; an entry with a custom icon keeps it. A blank item has no kind and no `keypaste.kind`. A value of `none`, or one not in the table, is read as if the key were absent, and keypaste leaves it as it is. `environment`, which keypaste 1.0.0 wrote for a project's items, is read as `project`, and keypaste's next save rewrites it as `project` without changing the entry's modification time or adding a history version, as it keeps an inferred kind below.

Why a hidden key and not the icon or a tag: a person changes an item's icon for looks, and KeePass apps let them; a tag is the person's own word and shows on every screen. The kind decides what keypaste shows, which fields its form offers and the fixed types of its fields, so it needs a place no cosmetic change moves. The icon is still written, so other apps draw the kind as keypaste does.

**An entry from elsewhere.** For an entry without `keypaste.kind`, keypaste reads a kind from its tags, then its icon, then its fields, in this order:

1. A `Credit Card` tag makes it a card, an `Identity` tag an identity, in any case.
2. A standard icon from the table above gives that kind; a custom icon, or any other standard icon, gives none.
3. A user name or URL makes it a login.
4. Notes with no password make it a note.
5. Any other entry tagged into a project ([below](#projects)) is `project`, with or without a password.
6. Otherwise it has no kind.

keypaste's next save writes the kind it read into `keypaste.kind`, for every entry outside its [own records](#keypastes-own-records) that has no `keypaste.kind` at all, without changing the entry's modification time or adding a history version, so other devices do not see every item as changed. A copy that lost the key is read the same way again.

Once kept, the kind no longer follows the entry's tags or icon: a tag or icon another app changes leaves `keypaste.kind` as it is, since the kind decides the fixed types of the item's fields. Changing the kind is keypaste's Change kind, which writes the new kind's icon unless the entry has a custom one, and removes a `Credit Card` or `Identity` tag naming another kind, and asks first when the new kind moves a field to a type the person's agent rules release more freely.

When two copies of a vault merge and differ in nothing but the kind they keep for one entry, the kind its tags, icon and fields give wins, then the one that sorts first, so the result is the same whichever copy merges into which. When they differ in more, the merged entry keeps the kind of the version the merge chose, or, if that version keeps none, the kind either copy kept.

### Field names

Each kind has one set of field names, in English, so the same item reads the same in any KeePass app and every importer writes the same names:

| Kind | Fields, in order | Protected | CXF member |
|---|---|---|---|
| Login | UserName, Password, URL, `otp` | Password, `otp` | `basic-auth.username`, `.password`; `scope.urls`; `totp` |
| API key | An environment-style name holding the key, such as `OPENAI_API_KEY`; URL | the key | `api-key.key`, `.url`; the field's name as `keyType` |
| Card | Cardholder name, Brand, Number, Expiration date (`MM/YY`), Security code, PIN | Number, Security code, PIN | `credit-card.fullName`, `.cardType`, `.number`, `.expiryDate`, `.verificationNumber`, `.pin` |
| Identity | Name title, First name, Middle name, Last name, Company, Email, Phone, Address (several lines), City, State, Postal code, Country | none | `person-name.title`, `.given`, `.given2`, `.surname`; `address.streetAddress`, `.city`, `.territory`, `.postalCode`, `.country`, `.tel` |
| Note | Notes | — | `note.content` |
| SSH key | Private key, Public key, Fingerprint, Key type | Private key | `ssh-key.privateKey`, `.keyType`; the public key and fingerprint as custom fields |
| Server | Host, Port, UserName, Password | Password | `custom-fields` |
| Database | Engine, Host, Port, Database, UserName, Password, SSL mode, Options, `DATABASE_URL`, Access | Password, Options, `DATABASE_URL` | `custom-fields` |
| Wi-Fi network | Network name, Password | Password | `wifi.ssid`, `.passphrase` |

CXF is the FIDO Alliance's [Credential Exchange Format 1.0](https://fidoalliance.org/specs/cx/cxf-v1.0-ps-20250814.html), the format password managers are adopting to move items between one another. keypaste does not read or write CXF yet; the last column is the member each field corresponds to, so an app moving these items to or from CXF can map them the same way, and a field with no CXF member belongs in the item's `custom-fields`.

Options holds a database address's settings that have no field of their own, as its query writes them, and stays protected, since one can carry a password. `DATABASE_URL` holds KeePass placeholders, such as `postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}`, which another KeePass app fills in, and its other options as text, since keypaste 1.1.0 fills in no other field. The entry's custom data `keypaste.address` says `fields` while the fields are the connection, and keypaste then writes the address from them, encoding each part, or `kept` when `DATABASE_URL`'s own text is. A fingerprint of that text follows the word. Without it, or once `DATABASE_URL` changed, keypaste fills `DATABASE_URL` in as written. KeePass apps and keypaste 1.1.1 and earlier fill it in unencoded, so there an address breaks when the user or password holds a character such as `/`, `@` or `:`.

An identity's title, such as Dr, is Name title, because Title is KeePass's standard field for the item's own name.

**Protection.** A field's type, below, decides whether it is protected. A field with no type gets keypaste's guess when the vault unlocks, safe-first: Text for an unprotected field named one of the set's plain fields above, spelled exactly, and never a type shown in the clear for a protected one, because KeePass items often keep a secret in an unprotected field. A name only one kind's set holds, such as a card's Brand or an identity's Company, is plain only on an item of that kind.

**Line breaks.** A value the file keeps as plain text, such as an item's notes, is saved with `\n` for each line break, since KeePass and KeePassXC turn `\r\n` and a lone `\r` into `\n` when they save. A protected value, such as a private key or a Note, is written as bytes and keeps its own. A `.env` value that spells out `\r` and is kept as a plain type, such as Text, is saved with `\n` too. The field keeps its type. Any other text another program wrote with a carriage return, such as custom data or a field's name, is written back as it was, the return as `&#xD;`. A value of only spaces, tabs or line breaks is kept as it is; KeePass reads one that isn't protected as empty.

Importers map other managers' names into this set: Bitwarden's Expiration month and Expiration year become one Expiration date, and its Address 1, 2 and 3 become the lines of one Address. An item written before these names keeps its own: keypaste never renames an item's fields unasked.

**Field types.** keypaste keeps each custom field's type and order in the entry's custom data `keypaste.fields`, as a JSON list such as `[{"name":"Region","type":"text","fingerprint":"…"}]`, with `"guessed":true` on a type keypaste guessed and the person hasn't confirmed, and `"guessed":false` on a type shown in the clear that the person picked, so a guess keypaste 1.0.2 wrote over, which drops the word, is told apart and decided again. The types are `text`, `url`, `email`, `date` (written `yyyy-MM-dd`), `checkbox`, `secret`, `note`, `file`, `certificate`, `otp`, `private-key`, `passkey` and `reference`; keypaste 1.0.2 and earlier wrote `hidden` and `multiline`, which the upgrade rewrites as `secret` and `note`, and a type keypaste doesn't know counts as `secret`. `file` is an attachment's type, so a field stored with it counts as `secret` too. What is stored stays, through a new name and a new value too, until the person picks a type; only a value guessed to be one given out less than a secret, such as a private key, gets that type instead. A field's own type decides it whatever its name, so one called `attachment` or `totp` is no attachment or current code. An item's password is always `secret`, its username `text`, its URL `url` and its notes `note`. The values stay ordinary fields. A plain type holds only while the field keeps the value keypaste wrote, which the fingerprint checks, since another app may since have put a secret there.

### Names keypaste refuses

A person cannot give a custom field a name another app reserves, because that app would read it as its own: `otp`, `TOTP Seed`, `TOTP Settings`, `_EXEC_CMD`, `URL_<n>`, `AndroidApp` and `AndroidApp_<n>`, `AndroidApp Signature` and `AndroidApp Signature_<n>`, in any case, and any name starting `KP2A_URL`, `KPEX_` or `KPXC_`. Nor can a custom field take a standard field's name (Title, UserName, Password, URL, Notes) in any case. A field with one of these names that another app wrote is kept and shown, never renamed or removed by keypaste.

### One-time codes

keypaste writes an item's one-time code as the protected `otp` field holding an `otpauth://` URI, as KeePassXC does. It reads one as KeePassXC 2.7 does: KeePassXC's older `TOTP Seed` and `TOTP Settings` pair, then `otp` holding an `otpauth://totp/` URI or KeeOTP's `key=` form, then KeePass 2's `TimeOtp-Secret`, `TimeOtp-Secret-Hex`, `TimeOtp-Secret-Base32` or `TimeOtp-Secret-Base64` with `TimeOtp-Algorithm`, `TimeOtp-Length` and `TimeOtp-Period`. Removing an item's code removes `otp`, `TOTP Seed` and `TOTP Settings`, as KeePassXC does. KeePass 2's HOTP fields, `HmacOtp-Secret` in any of its forms and `HmacOtp-Counter`, are kept as they are and computed into no code; like every seed field, no agent, share or reference is given them.

### Passkeys

KeePassXC keeps a passkey in fields named `KPEX_PASSKEY_*` and tags the item `Passkey`. keypaste reads and keeps every such field, typed Passkey, and releases none to an agent unless you let it read private keys, passkeys and setup keys in the app, since a passkey's private key signs in wherever it is registered. An import from another manager writes an item's first passkey the same way: `KPEX_PASSKEY_CREDENTIAL_ID`, `KPEX_PASSKEY_PRIVATE_KEY_PEM`, `KPEX_PASSKEY_RELYING_PARTY`, `KPEX_PASSKEY_USERNAME` and `KPEX_PASSKEY_USER_HANDLE`, all protected, and the `Passkey` tag.

### More websites

| Field | Written | Read |
|---|---|---|
| `KP2A_URL_1`, `KP2A_URL_2` … | Yes, by an import, for an item's websites after the first, as KeePass2Android names them and KeePassXC reads them | Yes, any field whose name starts `KP2A_URL` |
| `URL_1`, `URL_2` … | No | Yes, as further websites, as KeePassDX names them ([its AutoFill notes](https://github.com/Kunzisoft/KeePassDX/wiki/AutoFill)) |
| `AndroidApp`, `AndroidApp_1` … | No | Kept and shown; a desktop browser never matches an Android app's package name |

A website read from any of these lists the item on that site's pages, under the same matching as the URL field.

### Browser and report flags

| Name | Where | Written | Read |
|---|---|---|---|
| `QualityCheck` (KDBX 4.1 element) | Entry | `False` on keypaste's own records other than a project's, and on an item the person leaves out of Security's checks | An entry with `False` is left out of Security's password checks |
| `KnownBad` (custom data) | Entry | No; removed when the person puts the item back in Security's checks | `true` leaves the entry out of Security's password checks, as KeePassXC 2.6 wrote it |
| `BrowserHideEntry` (custom data) | Entry, or a group for everything in it | `true` on keypaste's own records and their groups, and on an item the person hides from browser fill | An entry is never offered for browser fill when its own value is `true`, or when the nearest group above it that sets one says `true`; an entry's own `true` holds even when a group says `false` |
| `BrowserOnlyHttpAuth` (custom data) | Entry, or a group | No | `true` keeps the entry from keypaste's browser fill, which does not fill HTTP authentication |
| `BrowserRestrictKey` (custom data) | Group | No | A non-empty value on the group or the nearest group above it that sets one keeps the entries from keypaste's browser fill, since it names one KeePassXC browser connection, which a keypaste pairing never is; an empty value on a nearer group lifts a restriction above it |
| `KeePassXC-Browser Settings` (custom data) | Entry | No | The hosts in its `Deny` list are never offered the entry, as KeePassXC's access dialog decided |
| `KPEX_DoNotSuggestForAutoFill` (custom data) | Entry | No | An entry whose value is `true`, in any case, or `1`, as Strongbox reads it, is never offered for browser fill |
| `_LAST_MODIFIED` (custom data) | Entry | No | Ignored when deciding whether an item changed, since KeePassXC rewrites it on every save |

`BrowserHideEntry` is KeePassXC's ([`BrowserService.cpp`](https://github.com/keepassxreboot/keepassxc/blob/2.7.0/src/browser/BrowserService.cpp)), `KPEX_DoNotSuggestForAutoFill` Strongbox's ([`Constants.m`](https://github.com/strongbox-password-safe/Strongbox/blob/master/StrongBox/Constants.m)).

### Use

When the person copies one of an item's values in the keypaste app, keypaste sets the entry's standard LastAccessTime to now and adds one to its UsageCount. These are KeePass's own fields for use, so other apps can sort by recent use too. A copy does not change the entry's modification time or add a history version, because nothing in it changed. The new times are written with the next save; if nothing else is saved, keypaste saves them once when the vault locks or the app quits, never once per copy, and drops them instead when that save would need a merge with another program's changes, a hardware key's touch, a conversion from an older format, a change to the key derivation, or leaving out another program's data keypaste cannot keep.

An item counts as used only when its UsageCount is above zero and its LastAccessTime falls in a later second than its last modification: KeePass 2, KeePassLib and earlier keypaste releases count every edit as a use and set LastAccessTime to the edit's time, and importers set it to the last change, so an access time alone does not mean a use. keypaste stamps a copy at least one second after the item's last modification, so a clock behind the one that changed the item still records the use. An edit in keypaste leaves both fields as they were.

A value released to an agent, filled in a browser or printed by the `keypaste` command counts nothing here; the audit log records it.

When two copies of a vault merge, the later LastAccessTime wins and UsageCount takes the larger of the two. Neither makes an entry count as changed.

When both copies changed an entry, or moved it, the later change wins. Two in one second are settled by what the versions hold, not by which copy merges into which, so every copy ends with the same one; the other version stays in the entry's history. Two versions that differ only in their dates are no conflict.

LastAccessTime and UsageCount live inside the encrypted file, readable by whoever can open the vault, like everything else in it.

## Tags

| Tag | Means |
|---|---|
| `favorite` | One of the person's favorites; read in any case, since other apps write `Favorite`. |
| `shared` | Opened from a keypaste share link. |
| `needs-update` | Marked as needing a new value; an agent may set or clear it. |
| `Passkey` | Holds a passkey, as KeePassXC tags one. |
| `Archived` | Written by an import for an item the export marks archived. |
| `Credit Card`, `Identity` | Written on a new card or identity and by a Bitwarden import; read, in any case, to infer a kind ([above](#kind)), and not shown as tags. |
| `env:<project>`, `env:<project>:<stage>` | Puts the entry in a project ([below](#projects)). |

## Projects

A project is the set of variables one codebase needs. keypaste keeps it in ordinary KeePass structure, so a project survives any KeePass app:

- An entry is in a project's stage when it carries the tag `env:<project>:<stage>`; `env:<project>` alone is the stage `dev`.
- The project's variables are the entry's custom fields with environment-style names, such as `DATABASE_URL`, and a lower-case field, such as `api_url`, on the entry titled with its name.
- A reference names a value as `kp://<project>/<stage>/<KEY>`, or `kp://<project>/<KEY>` for whichever stage the run chooses, with `?id=` and the variable's ID from its project's record when keypaste wrote it.
- keypaste creates each new variable as its own entry in the group `env/<project>`, `env` in lower case directly under the root and recognised only in that case, titled with the variable's name and tagged into its stage. keypaste 1.0.2 and earlier kept a stage's variables on one entry titled `.env` for `dev` and `.env.<stage>` for another stage; the upgrade moves each to its own entry ([below](#entries-split-from-env)), leaving on it only a variable whose value holds a placeholder and the variables it names. Which entries are in a project is always their tags' answer, never their group's.
- An entry in `env/<project>` with no field but its title is a key kept without a value, listed in the app and given to nothing. One titled `<stage> environment` holds open a stage that has no variable yet; keypaste removes it once the stage has another entry.

A variable's name is a capitalised environment-style name on any tagged entry, or any name a shell can export on the entry titled with it; the project's own entries are those in `env/<project>`, a group named `<project>` inside a top-level group named `env`, matched group by group, so a top-level group whose own name is `env/<project>` is a person's own group. Any KeePass app can read or write a project from these tags and fields without keypaste. KeePass apps and CXF have no convention for projects, stages or variables; this one is offered to them.

### Entries split from .env

Copies of a vault are upgraded one by one, on different computers, and merged later. The entry the upgrade makes for a variable therefore follows from the `.env` entry alone, so every copy makes the same one. These rules are fixed for format version 1: a copy that followed others would make a second entry for each variable.

**UUID.** An [RFC 9562](https://www.rfc-editor.org/rfc/rfc9562#name-uuid-version-5) version 5 UUID, its 16 bytes in the RFC's order:

```
namespace = 2c09bfda-3c83-5bbc-8714-2e01f00ddb6c
            (the version 5 UUID of https://keypaste.com/kdbx/split-variable/1 in the RFC's URL namespace)
name      = <the .env entry's UUID, 32 lower-case hex digits> "/" <the variable's name>, in UTF-8
UUID      = version 5 UUID of name in namespace
```

For `API_KEY` on the entry `00112233445566778899aabbccddeeff` it is `56c71ed1-e6ab-512d-9f06-49fa7c909b5b`. A `.env` entry keeps its UUID when it is renamed or moved. Each stage has its own `.env` entry and names are compared exactly, so no two variables or stages share one.

**Date.** The entry's modification time is when its value was set: the date of the earliest version in the unbroken run of the `.env` entry's versions, back from the current one, that hold that value. Versions count in the order of their dates, those of one second as the history lists them, and the current one last, since a merge can list one history in two orders. A value whose version is dated no later than one before it, as a clock that was behind writes, is dated one second after the latest of those. The variable's earlier values become the new entry's history, dated the same way. A history another program trimmed can hold no earlier version, and the date is then the earliest one left. The entry's creation time is the `.env` entry's, and so is the time it was last moved, so a person's move of it on another copy, such as to the Trash, is the later one.

**One split for each `.env` entry.** keypaste splits a `.env` entry once, and writes a record of it ([below](#what-an-old-env-entry-holds-later)); from then on each variable's own entry holds its value. Where the stage has another entry in `env/<project>` for the variable with the same value, the variable stays on that one. With another value both stay at the upgrade, so a command says the variable is on more than one item and the person picks one; a `.env` entry that arrives in a vault upgraded before changes no variable, and its value is listed ([below](#what-an-old-env-entry-holds-later)). A `.env` entry holding nothing else goes to the Trash whole; with the Trash off it stays where it is, out of its stages. One that also holds a note, a file or another field stays with those and without its variables. Either that stays is retitled `.env (before 1.1.0)`.

**What the upgrade dates.** Nothing it changes is dated now; only the records and groups it adds for itself are. An entry it changes is dated one second after its latest version, a `.env` entry's move to the Trash one second after its last move, no group's times change but the root group's, one second later so the format version reaches another copy, and a Trash it makes is dated one second after the vault's last change of that setting. So an old copy, upgraded late, never replaces a later name, note or record. A Trash it makes has the UUID that is version 5 of `keypaste.recycle-bin` with the root group's UUID as the namespace, so every copy makes the same one, and a copy without a Trash takes a group with that UUID as its own.

### What an old .env entry holds later

An older keypaste on another device still changes `.env`, and a merge brings that in. keypaste never uses it by itself. An open that only reads makes the same check in memory, writes nothing and gives the same values. keypaste lists the change: the project, stage and variable, the value in use and the one `.env` has, when each was set, and whether the variable was changed, removed or is new. The app names the changed keys in a notice on the project's page, and a terminal command that opens the vault names them with their projects in one line; neither shows a value. Dismissing the notice stops both on that computer: keypaste keeps the UUIDs of the changes' entries in [`dismissed-env-changes.txt`](files.md#keypastes-home) there, so another computer can still tell of them once, and the vault keeps what it lists. A project renamed since is told of under its earlier name, and one deleted since has no page, so only the terminal tells of those.

The format has an answer for each change, which no screen or command gives yet: taking it or leaving it, and an answer holds for that value. A removal taken puts the variable's own entry in the Trash; with the Trash off, or where the entry holds something else, it stays without the variable, and the value goes to the entry's history. A `.env` entry that comes back to its folder, from a merge or the Trash, goes to the Trash again and what it holds is listed.

For this keypaste keeps entries in `.keypaste/env-items` ([below](#keypastes-own-records)), each under a random UUID and never changed once written, so a merge by any KeePass app keeps both copies' entries. `keypaste.env-item` names the `.env` entry by its UUID, 32 lower-case hex digits. All other fields are protected, as a password is. An entry is one of two kinds.

**What was read and answered.** `keypaste.env-read` holds lines of words separated by spaces. A time is in seconds since 1970.

| Line | Says |
|---|---|
| `took <NAME> <print>` | The split gave the variable's own entry this value, or found it already removed |
| `read <NAME> <print> <time>...` | The versions of `.env` dated so had this value; `moved-<time>` stands for the entry's move then, `taken` for what another copy's split took, and `later-<time>` for a value listed because it is later than the one in use |
| `answered <NAME> <print>` | The person took or left this value |
| `same <NAME> <print>` | The variable's own entry had this value already, so nobody was asked |
| `kept <NAME> <print> <UUID> <time>` | The person deleted one of the variable's entries then and kept this one, with this value; `-` for both when they left the variable on none |
| `compared <UUID>` | What this split took was compared with the other copies' |
| `place <time>` | When keypaste last put the `.env` entry where it is |

A `<print>` is `-` where the entry does not hold the variable. For a value it is a fingerprint: the first 16 bytes, in Base64, of the value's HMAC-SHA256 in UTF-8, keyed with the `.env` entry's UUID, a slash and the variable's name. The key is a salt, not a secret: it makes one value in two variables give two fingerprints. Whoever has a fingerprint can test guesses against it, so a short or common password could be found from one. That is why it is only ever inside the vault's encryption and protected there. It tells keypaste that a value is one it saw before, also after the history that held it was trimmed.

**What waits for the person.** `keypaste.env-name` is the variable and `keypaste.env-value` the value, left out for a removal. `keypaste.env-set` is when it was first set or removed there and when it last came back after another value, in seconds since 1970: a merged history doesn't say whether someone set it again then or a copy that still had it changed something else, so both are shown. `keypaste.env-seen` names the versions that had it, and `keypaste.env-tags` the `.env` entry's tags, a line each. The value is kept here because another app can trim the history that brought it. The entry is deleted once the person answers.

The web address of a `.env` entry, its `URL`, is the entry's own field and no variable. Its `read` lines are still written, since keypaste 1.1.0 to 1.1.2 took it for a variable and lists one no line says was read as a change. Those versions also wrote other lines and waiting values that name `URL`. keypaste now passes over every line and entry naming it, and leaves them as they are.

**What is listed.** keypaste looks at every version of `.env`, not only the current one, and lists each value of a version it has not read before that the variable does not have. A version a second after one it read, with the same value, is one keypaste made itself. An older keypaste writes the whole `.env` when it changes one variable, so a version with the value taken at the split, or one already answered, is listed only when a version between them had another value, or when the history no longer reaches a version read before and so could hide one. A version without the variable counts as a removal while the entry has a `.env` title, but not where it only comes before the first value of a variable `.env` got later. A move to the Trash later than keypaste's own is a removal of each variable.

After that, and after every merge, keypaste compares dates once more: where the last value or removal of a variable, on `.env` or on the variable's own entry, is dated after the value in use, and the person never answered it or anything later, it is listed too, whatever the merges between read or replaced. Two cases are answered from the start: a `.env` entry without a variable that another entry of the stage held when both were first read, as when someone replaced one `.env` by another, and one of the variable's entries deleted in keypaste while another held the variable, which picks that one. The same pick made in another app is listed once.

A pick made by deleting an entry in keypaste says which entries it kept. When a kept one is in the Trash or gone after a merge and the variable is on none, its last value is listed, so two copies that each deleted in keypaste the entry the other kept list both. Deleting the last one in keypaste leaves the variable on none on purpose and lists nothing. A value set on one of the variable's entries after another copy deleted that entry, or took its removal, is listed the same way.

**Two copies upgraded apart.** Each writes what it took. Where they took different values, no date picks: each value not in use goes on an entry like the variable's own, titled `<NAME> (2)`, so a command asks for one. Its UUID is the split's formula with the UUID of the entry in `.keypaste/env-items` that took it in place of the `.env` entry's, so every copy makes the same one, and one the person deleted is not made again. A value a person set on the variable's own entry since, which the other copy's then replaced in the merge, is offered the same way. Where a person set the value in use since, a value one copy took is not offered when each other copy had read every version with it and took another. Where one of them had the variable removed, or its own entry was deleted since, the difference is listed instead.

**What it can't show.** A value left once is not listed again when it is the same value set again, unless a version between shows another one. A version another app's merge dropped, because two versions had one second, is not known to keypaste. The same goes for the history's limit: a value that was replaced and never listed goes when the history is full, as any entry's earlier values do. When KeePassXC merges two copies that both have `.env` in one folder, it can leave out that one copy moved it to the Trash or back later. That move is then not listed and the variables stay as they are, so no value is lost. Of two `.env` entries for one stage, deleting one is not listed as a change of a variable the other has. Before any upgrade a `.env` entry gives each variable the value it holds, as 1.0.2 did: where KeePassXC merged two copies that each changed theirs, it kept one of them whole, and the other's values are in its history. A change of the `.env` entry's tags is not listed.

Two copies can also leave a variable on no entry with nothing listed, when each takes away the one the other kept before they are merged:

- **Deleted in another app.** Where each copy's entry was deleted in KeePassXC, no pick says what was kept. Both values are in the Trash, or gone where that database has the Trash off.
- **Taken off an entry that stays.** Where keypaste removed only the variable, because the Trash is off or the entry holds something else, that counts as the person's edit. Each value goes to its entry's history.

### Project records

A project's tags say which items are in it; its record says which is which across renames. keypaste keeps one entry per project in `.keypaste/projects` ([below](#keypastes-own-records)), titled with the project's name, holding these fields, none of them a value:

| Field | Holds |
|---|---|
| `keypaste.project` | The project's ID, such as `k3x9p2qa`. An entry in the group holding it is a record. |
| `keypaste.name` | The project's name, as its tags spell it. |
| `keypaste.stages` | Each stage's ID and name, as JSON: `[{"id":"m4tq8vze","name":"dev"}]`. A renamed stage also has its earlier names, `"formerly":["development"]`, so a merge that keeps a copy without the rename takes the new name back, and a tag the rename missed makes agents ask. |
| `keypaste.variables` | Each variable's ID, the UUID of the item holding it and the field it is, as JSON: `[{"id":"r7bw2kna","item":"<32 hex digits>","field":"DATABASE_URL"}]`. |
| `keypaste.removed` | The IDs of variables removed from the project, as JSON: `["h8cn3wdu"]`, so a reference carrying one is refused rather than resolved by its name. |
| `keypaste.formerly` | The project's earlier names, as JSON: `["acme"]`, so a reference spelling one still follows its IDs after a rename. |
| `keypaste.picks` | The person's picks where two items in a stage hold one variable with different values, as JSON: `[{"stage":"<stage ID>","variable":"<variable ID>","at":"2026-12-24T20:00:00Z"}]`, the variable ID naming the item and field that answer for that stage, and `at` when it was picked. One without `at` is older than any with it. Written only once there is a pick. |
| `keypaste.not-secret` | The keys the person marked "not secret" ([below](#keys-marked-not-secret)), as JSON: `[{"key":"PORT","seen":["h8cn3wdu"],"off":["h8cn3wdu"]}]`. `off` has an ID for each time the mark was taken off, and `seen`, only on a marked key, the ones it was made after. The mark holds while `seen` names every ID in `off`, so a merge never brings back one that either copy took off. Written only once a key was marked. |
| `keypaste.same` | Other IDs of the same project or of one of its stages, as JSON: `[{"id":"<other ID>","is":"<ID>"}]`. References and agents' rules follow them. |
| `keypaste.earlier` | IDs the project or a stage no longer goes by, in the same form, with an empty `is` for a project or stage that was deleted. References and refusals follow them, and nothing an agent was allowed does. |
| `keypaste.seal-key-id`, `keypaste.seal-key` | Written by versions before 1.1.0, which sealed a project's folder files with this key. keypaste no longer uses it and keeps both fields as they are, the key protected. |

#### Keys marked not secret

Every value of a project is hidden in keypaste and protected in the file, whatever its name, type or content, until a person marks its key "not secret" in the app. keypaste marks none by itself, and no command, import, upgrade or agent can. Each save protects any value of a project whose key has no mark, without a new version or date, since only the flag changes, and those in earlier versions of its entry, but for a key that was ever marked.

- **What a mark shows:** the key's value in every stage of that project, stored unprotected. A private key, a one-time code, a passkey, a reference and a login's own field stay hidden under a marked key, and so does a value the file protects, which another app or an older keypaste may have set.
- **Renames:** the mark follows a rename that leaves no other entry of the project with the old name or the new one. A key renamed in one stage only is hidden under its new name, and one the person ever took the mark off stays hidden.
- **Merges:** a mark made in one copy stays when the other copy changed only the value. It is hidden when either copy took the mark off or protected the value since they split, and when the two share no version to compare.
- **What keypaste can't tell:** when another app renames a secret to a marked name and also stores it unprotected, it reads as that key's value and shows. Renaming alone keeps the flag, so it stays hidden.

An ID is 8 characters from lowercase letters and digits without `l`, `o`, `0` and `1`, drawn from the system's random generator and unique within the vault, except those the upgrade to format 1 [calculates](#calculated-ids); keypaste reads any 6 to 16 lowercase letters and digits as one, so a later release may write longer IDs. A record keeps any other field it holds. In a merge by keypaste, a `keypaste.` field it doesn't know, as a later version may write, keeps the change only one copy made to it; where both did, the newer copy's is in use and the other in the record's history.


- **When a record is made.** The first time keypaste tags an item into the project, or Copy reference in the app writes one of its references. A reference gives every stage and variable of the project that has none an ID and saves; a vault whose file can't be written gives none, and the reference is copied without `?id=`. Nothing is written at unlock, so opening a vault never adds a save.
- **Renames in keypaste.** Renaming a project, a stage or a variable's field keeps every ID and rewrites the record's name for it, keeping a project's old name in `keypaste.formerly` and a stage's beside its name; removing a field moves its variable's ID to `keypaste.removed`.
- **Renames elsewhere.** When the vault opens, a variable whose field is gone from its item is matched to the item's one new variable field, when it is the only one gone from that item and keypaste's field layout (`keypaste.fields`) did not already list the new field: a field renamed in another app keeps its item's UUID, and the layout keeps naming the old field. A project no item is tagged into any longer takes the name of the one project all its variables' items are now tagged into, when that project has no record of its own. The match is made in memory and saved with the next save. A field deleted and another added on the same item in another app reads the same way as a rename, so the new field takes the old one's ID. Anything less clear is left as it is and listed for the person: on the project in the app and by `keypaste project show`. A deleted item or project is not listed, since nothing was renamed.
- **Two copies.** Each copy that makes a project's record makes its own entry, under a random UUID, so a merge keeps both and keypaste deletes neither. Records that share an ID, by `keypaste.project` or `keypaste.same`, are one project, under the name of the copy that renamed it, or of the record changed last where both did. Two made apart under one name share none: the person's commands and references treat them as one, the oldest record, by creation time and then entry UUID, first, while an agent's rule keeps to the project it was made for. A record both copies changed merges as any entry does: the newer copy wins and the older stays in its history, from which keypaste takes back, after a merge and when the vault opens, each stage, each other or earlier ID, the later of two picks, a rename of the project or a stage the newer copy missed, and each variable whose ID no record holds any longer and whose item, still in the project, still has its field. An ID marked deleted stays deleted.
- **A lost record.** When no record holds the project or stage an item's link names, keypaste makes it again when the vault opens, under the same ID and the name most of its items' tags spell, while an item is still a member of it. Once none is, a project tagged under that name in keypaste is a new one with the lost ID in `keypaste.earlier`.
- **Deleting and restoring.** Deleting a project or a stage writes its ID to `keypaste.earlier` with an empty `is`, and turns its items' links to `left`, those in the Trash included. A link to another project whose tag spells the deleted name, kept through a rename in the Trash, turns to `left` too, since the tag goes with the deletion. When an item comes back from the Trash and its project or stage was deleted, that returns under a new ID, with the old one in `keypaste.earlier`, so what agents were allowed there stays ended and what they were refused still holds. If another project has taken the name since, the item isn't put in it: agents ask.
- **Deleted elsewhere.** A record another app moved to the recycle bin is not listed in keypaste's Trash: it is keypaste's bookkeeping, not an item.

Why an entry and not the database's custom data: KeePassXC 2.7's merge keeps one side's database custom data whole, dropping the other side's projects, while it keeps both sides' entries.

## keypaste's own records

keypaste keeps its own records in a group `.keypaste` directly under the root group:

| Group | One entry per |
|---|---|
| `.keypaste/keys` | Key keypaste keeps for this vault: `agent-rules`, which seals each computer's agent rules, `browser-pairings`, which seals its browser pairings, `site-icons`, which encrypts each computer's saved website icons, and `audit-checkpoints`; and per computer, the counts of its sealed changes, such as `agent-rules-<home>`, which also keeps the seal it counted last and a one-way fingerprint of each AI tool connected there, and `folders-<home>` from versions before 1.1.0; and `env-files-<home>`: the folders linked to projects and those whose `.env` it keeps up to date, with the key of their marks |
| `.keypaste/audit` | Computer that saved the vault, holding where its audit log stood at the save, so a log cut short or rewritten is noticed |
| `.keypaste/tokens` | Scoped token from 1.0.0, holding a verifier, never the token; 1.0.1 writes and verifies none and leaves them as they are |
| `.keypaste/shares` | Share link, holding its revoke token, never its key |
| `.keypaste/generated` | Generated password, kept so none is lost; the password is protected |
| `.keypaste/imports` | Written by 1.0.1 and 1.0.2 only: `.env` file converted to references, its original bytes protected; deleted 7 days after the conversion |
| `.keypaste/projects` | Project, holding its ID, its stages' and variables' IDs ([above](#project-records)) |
| `.keypaste/env-items` | Reading of an old `.env` entry or answer about it, and value of one that waits for the person ([above](#what-an-old-env-entry-holds-later)) |
| `.keypaste/agents` | Read by no current release; records earlier versions wrote are kept, and marked as below |
| `.keypaste/browsers` | Read by no current release; pairings earlier versions kept here are removed at the computer's next pairing change, since pairings now live on each computer |

These are ordinary groups and entries, so other KeePass apps show them and keep them through their own saves; hiding them would need a feature KDBX does not have. Every save marks each record keypaste wrote, and its group, as keypaste's: a note saying what it is and not to edit it, where its notes are empty (a token's and a share's notes hold their data, so their group's note says what they are), `BrowserHideEntry` so no browser offers it, and, on all but the entries in `.keypaste/projects` and `.keypaste/env-items`, `QualityCheck` off so no app reports its value as a weak password. Those have no password for a report to read, and the mark would make every vault with a project KDBX 4.1. The marks change no modification time and add no history version, so merging two copies settles a record by the changes made to it. An entry another app put in these groups is left unmarked.

keypaste never lists a record as an item, names one to an agent or releases one as a secret. It hides a top-level group named `.keypaste` in any case, with everything in it, so such a group can never be a way to plant items; it reads, writes and marks records only in the groups named exactly as above, matched group by group, so a person's own `.KeyPaste` group is never treated as records, and a group whose own name is `.keypaste/tokens` is not one of them.

## Hidden data

Custom data is KDBX's place for an app's own key-value data, which other apps keep and do not show. Every key keypaste writes there begins `keypaste.`:

| Key | On | Holds |
|---|---|---|
| `keypaste.kind` | Entry | The item's kind ([above](#kind)). |
| `keypaste.fields` | Entry | Each custom field's type and order ([above](#field-names)). |
| `keypaste.address` | Entry | Whether a database's address is written from its fields ([above](#field-names)). |
| `keypaste.identity` | Entry | Which projects and stages the item is in, by ID, beside its tags ([below](#links-to-projects)). |
| `keypaste.generator-settings` | Entry | The generator settings last used for this item, as JSON. |
| `keypaste.generated-for`, `keypaste.generated-field` | Entry in `.keypaste/generated` | The UUID of the item and the field a generated password was made for. |
| `keypaste.generated-for-browser` | Entry in `.keypaste/generated` | The browser pairing a generated password was made for. |
| `keypaste.import` | Entry in `.keypaste/imports` | What a conversion to references did and when, by name, never a value; only its date is read now. |
| `keypaste.browser-draft` | Entry | `true` on a login kept as a draft when a generated password was filled on a sign-up page. |
| `keypaste.browser-any-page` | Entry | `true` to fill the item on any page of its registrable domain. |
| `keypaste.agent-created` | Entry | The agent whose approved save created the item, so only that agent may ask to delete it for good. |
| `keypaste.hidden-notes` | Entry | Which notes the person hid on screen, a JSON list of field names in which `Notes` is the item's own. Absent when none is. Nothing else hides a note, not the file's protection of it. A field `keypaste.fields` marks as guessed to be a `note` is hidden until the person confirms the type, unless its name is one of the set's plain fields above and the file doesn't protect it. |
| `keypaste.former-names` | Entry | The names each custom field had before the person renamed it in keypaste, the latest first, as `{"API_KEY":["TOKEN"]}`, so what the person refused an agent under an old name stays refused. Restoring a version or merging two copies joins what each kept, so the names stay in the file after the versions that held them are trimmed. One keypaste can't read is kept as it is, and until then a refusal for one field of the item asks for its others. Absent when none was renamed. |
| `keypaste.typed-for` | Entry | For each field whose value the person typed and saved at an agent's request, that agent, the day and a keyed hash of the value that tells only whether it changed. Kept with the value; 1.1.0 decides nothing by it. Never the value. |
| `keypaste.supplied-by` | Entry | For each field whose value an agent handed over and the person saved, that agent and the day and a keyed hash of the value that tells only whether it changed, as `keypaste.typed-for` holds them, so Details says who sent it and when until the value changes. Never the value. |
| `keypaste.kept-by-merge` | History version | A version a merge kept, so history trimming keeps it until the entry's next edit. |
| `keypaste.save-count` | Root group | A count of keypaste's saves, so an older copy put back is noticed. Kept on the root group, not the database, because KeePassLib dates the database's custom data, which would alone raise the file to 4.1. |
| `keypaste.format` | Root group | The vault's format version, the shape of keypaste's own data it holds: `1` since 1.1.0, none before. A keypaste that finds a higher one refuses the vault, and one that finds something other than a number refuses it as damaged; one that finds a lower one or none upgrades the vault first (`Core/Upgrades/`). Every later version starts with a digit. Kept on the root group for the same reason. |
| `keypaste.smart-groups` | Root group | The person's smart groups: saved rules with their names, as JSON. Kept on the root group for the same reason. |

### What a later version adds

A keypaste may meet a vault a later one wrote. When that vault's format is a higher number it is refused. When it isn't, what this version doesn't know is kept as it was written, never shown and never acted on:

- **Kept:** another key under `keypaste.` on an entry, a group or the root group, another `keypaste.` field of a project's record, a type or a further part in `keypaste.fields`, a mark in another form in `keypaste.typed-for` or `keypaste.supplied-by`, and a further part or another `state` in `keypaste.identity`, or a further part of a stage, variable or pick in a project's record. Each stays until the person changes the very thing it belongs to, such as by picking a type.
- **Counted as the strictest known one:** an unknown type is a `secret` nobody has confirmed, and an unknown `state` asks.
- **In a merge** of two changed copies, what only one copy added, changed or removed since the version both hold is taken from it, whichever is merged into which. Where both changed one, the later copy's change or removal holds, and an entry's other one is in its history. KeePassXC keeps a version without its hidden data, so the next version that has some stands in for it. Where that and the other copy's record of it differ, without a version both hold, or on a group in two copies that parted, nothing tells a removal from an addition, so it is kept. A value keeps the type it had where it comes from, unless the other copy gave the field one as strict or stricter, or the person later picked a looser one for that very value; an unknown type given for that value stays only where the copy that has it was changed later and the other left its type alone. An undo and a restored version follow the same rule.
- **Bounded:** one record keeps at most 64 KiB of parts it doesn't know, and a merge takes over only what fits in 64 KiB together with all the entry or group already holds, since anyone who can edit the file can add some. Only a part that doesn't fit is left out. An entry's version that had it is then in its history, and what keypaste says of the merge names the entry.

So whatever this version would misread needs a higher format number: a value it knows in another form or meaning, or anything that has to be held more tightly than it would hold it, such as a type stricter than `secret`.

### Calculated IDs

The upgrade to format 1 gives each project and stage an ID that every copy of the vault works out alike, so copies upgraded apart agree. It is the first 40 bits of a SHA-256 hash, 5 bits to a character, most significant first, in the alphabet `abcdefghijkmnpqrstuvwxyz23456789`. The hashed text is UTF-8, its lines separated by one line feed and none at the end:

- A project: `keypaste id 1`, the root group's UUID, the UUID of the oldest item tagged into the project, then the project's name. UUIDs are 32 lowercase hex digits. The oldest item is the one created first, then the lowest UUID, the Trash included, as the vault was before the upgrade moved anything.
- A stage: `keypaste id 1`, the project's calculated ID, then the stage's name.

For the root `00112233445566778899aabbccddeeff`, the item `ffeeddccbbaa99887766554433221100` and the name `shop` the project is `cf7ymxzr`, and its stage `prod` is `3i568xvd`. An ID a record already gave stays, with the calculated one in `keypaste.same`. What a copy that missed an earlier rename would calculate goes in `keypaste.earlier`. A project with no item outside the Trash is marked deleted there, and its items' links are `left`.

### Links to projects

An item's tags say which stages the person's commands find it in. `keypaste.identity` says which project and stage each tag meant, by ID, so agents' access doesn't move when a tag or a name does:

```json
{"item":"<the item's UUID, 32 hex digits>","n":3,"in":[{"project":"k3x9p2qa","stage":"m4tq8vze","tag":"env:shop:prod","state":"member"}]}
```

- `item` is the item the links were written for, so a copy another app makes is told from the original.
- `n` goes up with every link change made or confirmed in keypaste. Such a change is an edit of the item: it has a new modification time and keeps a history version. A history version holding a higher `n` than the item shows that an older version was put back.
- `state` is `member`; `left`, where only refusals still reach the item; or `ask`, where agents ask until the person confirms. A state keypaste doesn't know reads as `ask`.

An item is a member of a stage while the tag and the link agree, the project isn't deleted, and nothing above says otherwise. Where they disagree, agents ask, and a refusal holds for the old place and the new one. A new tag with no link joins a project that has a member outside the Trash, unless the item keeps a history version and no `keypaste.kind` or `keypaste.fields`, which shows that another app wiped its hidden data, or an earlier version was in another project. In a merge, links follow the copy whose tags won; the other copy's further links become `left`, and a link the copies state differently becomes `ask`. Two history versions with one `n` and different links came from two copies another app merged, so the links the item lacks count as `left`. A version put back by an app that keeps no hidden data in history, as KeePassXC 2.7 doesn't, leaves only the tags of the version it replaced to say where the item was: those places count as `left` too. An app that shows or edits project tags can leave this key as it finds it.

`keypaste.smart-groups` holds `{"version":1,"groups":[...]}`. Each group has an `id`, a `name`, a `changed` time when keypaste kept one, and `conditions`, every one of which an item meets, each a `rule` and a `value`:

| Rule | Value | An item meets it when |
| --- | --- | --- |
| `tag-is` | A tag | It carries the tag, in any case. |
| `kind-is` | A kind, such as `Login`, `ApiKey` or `None` | Its kind is that one. |
| `folder-is` | A group path, such as `Work/AWS` | It is in that group or a group inside it. |
| `title-contains` | Text | Its title holds the text, in any case. |
| `username-contains` | Text | Its username holds the text, in any case. |
| `website-contains` | Text | Its URL holds the text, in any case. |
| `has-field` | A field's name | It has that field holding something. |
| `has-one-time-code` | Empty | It has a one-time code. |
| `has-attachment` | Empty | It has an attachment. |
| `changed-within-days` | Days, such as `30` | It was modified within that many days. |
| `expires-within-days` | Days | It expires within that many days, or has expired. |
| `search-finds` | Search words | The search finds it by its names. |

Smart groups are new after 1.0.0, which does not read them. A keypaste that meets a rule it does not know lists the rest without an error. When it writes smart groups or merges two copies of the file, that group and any other part of the record it does not know keep their meaning, though not always the same bytes. If it can read none of the record, it leaves it alone and refuses changes to smart groups, and a conflicted copy is merged only when no smart group of either side would be lost.

keypaste 1.0.0 wrote `acaf.agent-created` and `KEYPASTE_KEPT_BY_MERGE`; keypaste still reads both and writes the new names.

## Proposing shared names

A name here another app could use, such as `keypaste.kind`, is offered to KeePassXC, KeePassDX, Strongbox and KeePassium as a `KPEX_` name, the prefix KeePass apps already share for extensions, such as KeePassXC's `KPEX_PASSKEY_*` fields and Strongbox's `KPEX_DoNotSuggestForAutoFill`. If they agree, keypaste writes the shared name and keeps reading its own. Issues and suggestions are welcome in [keypaste's repository](https://github.com/notinferred/keypaste/issues).
