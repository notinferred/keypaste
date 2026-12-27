# Security policy

What each of keypaste's security features gives you, and where its limits are, is in [Security features](docs/security-features.md). This policy holds the laws every feature keeps and how to report a problem.

## Reporting a vulnerability

Email <security@keypaste.com>. Don't use public issues, discussions or pull requests, and note that GitHub private vulnerability reporting is off.

Include the affected version or commit, a description, reproduction steps or a proof of concept, and the expected impact. Any language is welcome, and so are anonymous reports.

| Response | Target |
|---|---|
| First reply | Within a week |
| Fix or mitigation plan | Communicated when available, with a timeline |
| Coordinated disclosure | Up to 90 days, shortened by agreement or active exploitation |

**In scope:** this repository, its build and release pipeline, dependencies on the secret path, and the services keypaste runs: api.keypaste.com (accounts, share links, crash reports and the newsletter signup, which stores email addresses), share.keypaste.com (the share page) and dl.keypaste.com (downloads and the update feed). Their source is not public.

**Out of scope:** static site content and third-party deployments.

Report a dependency's vulnerability both upstream and here, since neither report reaches the other and vendored patches are merged by hand. [UPSTREAM.md](third_party/KeePassLib/UPSTREAM.md) records KeePassLib's provenance and local changes, and [its own](third_party/KeePassLib/bouncycastle-twofish/UPSTREAM.md) those of the BouncyCastle Twofish code it compiles in to encrypt Twofish vaults.

Security reports get the highest priority. Credit in the advisory and changelog is your choice, and there is no bug bounty. Every security-relevant fix is disclosed. We tell people about a breach as soon as we know of it, and about a serious bug in a released version once its fix is out, or sooner if it is being used against people ([law 10](#security-laws)).

## Supported versions

The newest version gets fixes. If you have an older one, update.

The published release is 1.0.2. The desktop app's first release was 1.0.0, with the CLI and MCP bridge at the same number. The CLI and MCP bridge's previous release was `v0.3.0`. [RELEASE](docs/RELEASE.md) records distribution status.

| Version | Supported | Status |
|---|---|---|
| `main` | Yes | Fixes land here first |
| `1.0.x` | Yes | Current release line |
| `0.3.x` | No | Superseded |
| `0.2.x` | No | Superseded; affected by the defects below |
| `0.1.x` | No | Superseded; affected by the defects below |

Fixes go to `main` and the next release. Published archives never change, so an old download keeps its defects.

**If you installed `v0.1.0`, `v0.2.0`, 1.0.0 or 1.0.1, replace it with the current release, 1.0.2** ([changelog](CHANGELOG.md#102)). These are the recorded defects of published versions; 1.0.2 doesn't fix the last one:

<!-- defects:1.0.2 -->

| Defect | In | Fixed in |
|---|---|---|
| env export can delete your vault by writing over it | `v0.1.0` | `v0.2.0` |
| env rm and env set can act on the wrong item when a path is ambiguous | `v0.1.0` | `v0.2.0` |
| get can return the wrong password | `v0.1.0` | `v0.2.0` |
| env pull can delete an edit it never imported | `v0.1.0` | `v0.2.0` |
| moving the clock back can revive an expired approval | `v0.1.0` | `v0.2.0` |
| an approved credential too large to send costs you every other grant | `v0.1.0` | `v0.2.0` |
| listing a large vault costs you every other grant | `v0.1.0` | `v0.2.0` |
| an agent can queue approval prompts | `v0.1.0` | `v0.2.0` |
| item names can render unescaped | `v0.1.0` | `v0.2.0` |
| saving while another program saves the same vault can undo its change, with no history record | `v0.1.0`, `v0.2.0` | `v0.3.0` |
| on Windows 11 24H2 and Windows Server 2025, a save can fail when another keypaste or KeePass program is saving at the same time; nothing is lost | `v0.1.0`, `v0.2.0` | `v0.3.0` |
| an agent asking for item names on a loaded machine can be told to start keypaste agent for a process that is already running; nothing is lost | `v0.2.0` | `v0.3.0` |
| an agent can get a KeePass 2 HOTP seed (`HmacOtp-*` fields), on request or without asking under a custom fields Allow; reset that token at its issuer | `v1.0.0` | `v1.0.1` |
| a custom field typed One-time code under a name other than `otp`, such as `GITHUB_2FA`, gives its setup key rather than its current code: to an agent on request, or without asking under a custom fields Allow, and to `keypaste run`, `{S:}` placeholders, share links, `keypaste get --field` and `show --reveal`; set that one-time code up again at its site, and until 1.1.0 keep the new key on a login item of its own, with Add one-time code… in the app, which agents and share links never read, though `show --reveal` and `get --field otp` still print it | 1.0.1, 1.0.2 | 1.1.0, unreleased |

## Verifying a release

Each version's downloads at `https://dl.keypaste.com/v<version>/` include:

- `SHA256SUMS`, a `.sha256` file per asset, and the corresponding source.
- From `v0.3.0`, a manifest, `keypaste-<version>-manifest.json`, and an attestation bundle, `keypaste-<version>-provenance.sigstore.jsonl`. `v0.2.0` and earlier have neither.
- In a version that publishes the desktop packages, a second manifest and bundle, `keypaste-app-<version>-manifest.json` and `keypaste-app-<version>-provenance.sigstore.jsonl`.

Up to `v0.3.0`, the binaries are unsigned and un-notarized, so Gatekeeper and SmartScreen may warn. [Install](docs/install.md) shows the macOS quarantine workaround, and its install blocks keep quarantine in place. From 1.0.0, the Windows programs and MSI are signed with keypaste's Authenticode identity, and the macOS code is signed with its Developer ID and notarized, with the disk image's ticket stapled; Linux binaries stay unsigned. 1.0.2: keypaste's apt and dnf repository is signed with keypaste's repository key, and the system checks each `.deb` or `.rpm` against it ([RELEASE](docs/RELEASE.md#linux-repository)). SmartScreen may still warn while the identity builds reputation.

`release.yml` tests the NativeAOT binaries it uploads, including KeePassXC compatibility in both directions. It publishes a tag only once the tag's own `ci.yml` run is green, including the real AI tools and the signed desktop packages it publishes; only advisory jobs and the jobs a tag's run skips by design are excepted. That run tests an ordinary build of the same commit.

### Checksums

A checksum catches a corrupted or truncated download. The archive and its checksum come from the same origin, so an attacker who replaces both defeats the check.

### Build attestation

From `v0.3.0`, every asset and the manifest carry a GitHub build attestation, signed through Sigstore by `release.yml` running in `notinferred/keypaste` for the release tag. Checking one needs [GitHub CLI](https://cli.github.com/) (tested with 2.86.0) and no GitHub account:

```sh
v=<version>
curl -fLO "https://dl.keypaste.com/v$v/keypaste-$v-linux-x64.tar.gz"
curl -fLO "https://dl.keypaste.com/v$v/keypaste-$v-provenance.sigstore.jsonl"
gh attestation verify "keypaste-$v-linux-x64.tar.gz" \
  --bundle "keypaste-$v-provenance.sigstore.jsonl" \
  --repo notinferred/keypaste \
  --signer-workflow notinferred/keypaste/.github/workflows/release.yml \
  --source-ref "refs/tags/v$v"
```

Substitute any other asset name. An MSI or AppImage is checked the same way against the app's bundle, and the signer workflow is still `release.yml`, which attests what it publishes rather than what compiled it. A changed byte, another repository or another workflow fails the check.

- **Offline:** the command fetches Sigstore's public trust root. Run `gh attestation trusted-root > trusted_root.jsonl` on a connected machine, then add `--custom-trusted-root trusted_root.jsonl`.
- **Without `--bundle`:** `gh` fetches the attestation from GitHub and needs `gh auth login`.
- **A whole release:** [verify-provenance.sh](scripts/verify-provenance.sh) `<version>` downloads it and checks the manifest and every asset; `--component app` does the same for the desktop packages.

An attestation shows which repository, workflow, tag and commit produced the bytes. It doesn't show that the source is safe, that the build is reproducible (it isn't) or that the release workflow was uncompromised [T-21]. To run only code you have read, [build from source](docs/install.md#building-from-source); dependencies are pinned by content hash in `packages.lock.json`.

## Security laws

These laws stand above every other rule of keypaste's and change only by a dated re-ratification.

Laws 1, 2, 3, 8, 13 and 14 re-ratified 2026-12-11. Laws 2 and 4 re-ratified 2026-12-14. Laws 3 and 5 re-ratified 2026-12-23. Law 4 re-ratified 2026-12-24. Laws 2 and 3 re-ratified 2026-12-26.

1. The vault master key never leaves the local process, including through telemetry or an encrypted server backup. There are no exceptions. A recovery key is a separate secret, held only by the person and the people they name, never by keypaste. Device-to-device transfer is end to end encrypted.
2. Agents never get the vault. Each release is one credential with one scope, or a set of them that the person approved by its full list or by a rule they wrote for that place. It follows the person's answer or a rule the person wrote, and never goes past a limit an organization set for a vault it owns. Default is deny: a value is asked for or refused, except a project key the person marked not secret, which an agent may read without asking and which is logged. A browser gets one login at a time, at the person's pick in keypaste's own list, which shows names and no password. keypaste never shows an agent a value the person types for it; a command the person allows can. [Browser fill](#browser-fill-100) holds the browser's detail.
3. Every release is recorded as its own line in a local, human-readable log before keypaste answers, whoever's rule allowed it. That covers every agent request for a value, a command, a save or a change to an item, and every login or one-time code released to a browser and every login saved or updated from one, with the page's origin. A line records who or what asked for which item, when, and whether it was granted or denied; nothing rewrites a line. An agent's or a browser's lookups of names, a listing or a search, keep their own lines for 30 days and are then folded into one sealed summary line per agent or browser pairing per day. The person sets how long the log is kept, one year by default, and can remove it when they uninstall keypaste; older lines are removed only as whole days, behind a sealed line recording what was removed. The person's log is always local and complete. A copy goes only to those who own the vault, for vaults they own. [PRIVACY](PRIVACY.md) says what keypaste's own services may keep, and [What keypaste sends](docs/network.md) lists every request keypaste makes. Until a command that opens the vault itself is logged, it is a stated exception (a known limit, [T-30]).
4. Keypaste never writes secrets to disk unencrypted, except a key file the person asks keypaste to create, an attachment the person asks it to save and a file the person explicitly asks to export, such as `project export --reveal` (1.0.1; `--dotenv` before it), each written once where they choose, and the `.env` of a project folder where the person turned that on, which keypaste keeps up to date there until they turn it off. Injection uses process memory only: the environment, and for a file, content keypaste serves to the run from memory (an in-memory file on Linux, a pipe it serves until the run ends on macOS and Windows), never the file's content on disk.
5. For the app, the CLI, the MCP bridge and the browser extension: analytics and telemetry never include secret content or entry names. The desktop app may send three things by itself — update requests, crash reports and requests for website icons. It may check for updates until the person turns that off. The check names only the running version. Downloading an update also reveals the system and processor. The app may send crash reports until the person turns them off. They hold no exception message, secret content, entry or vault name, file path or value. Requests for website icons name the website and nothing else about the item. They may be counted without saying who asked. It may also count which features are used, without saying who used them. Offline mode stops all of this. No count holds a value, a name from the vault, a file path or what an agent asked for. For website analytics, see [What we may collect](PRIVACY.md#what-we-may-collect).
6. keypaste writes vault files in the KDBX4 format, with Argon2 for every new vault (AES-256, ChaCha20 or Twofish, the ciphers KeePassXC writes). A vault made in another app can keep its own key setting until you strengthen it. All encryption comes from established libraries. Never write custom cryptography or modify the format.
7. Fail closed: every error path in the bridge denies access.
8. Code that runs only on keypaste's servers is private. Code that encrypts or handles vault data, or runs on the person's device, is open source and stays open: the desktop app, the CLI, the bridge and the browser relay under AGPL-3.0, which takes KeePassLib's GPL-2.0-or-later as GPL-3.0, and the browser extension under the GPL-3.0 of the KeePassXC-Browser it forks. One installed exception: a separately installed program, such as a connector, that links no GPL code and never receives vault data or the master key may be closed. It receives only what the person's answer or a rule releases, like any tool. Each closed service or program publishes its interface and what it can and cannot see instead of source, and [THREATS' Trust boundaries](THREATS.md#trust-boundaries) hold its trust record. Auditable code establishes trust. *Needs legal review before it is relied on.*
9. Dependencies are minimized and pinned. Every new dependency on the secret path is justified in one line beside the package in `Directory.Packages.props`.
10. Provide a security policy, a private vulnerability-reporting contact and honest responses. Tell people about a breach as soon as we know of it. Tell them about a serious bug in a released version once its fix is out, or sooner if it is being used against people.
11. The bridge and the browser relay never open a vault; each forwards requests to the process holding it.
12. A save never replaces a vault without keeping a backup and reading the new file back successfully.
13. The trust boundary is the person's OS account: other processes running as the same user are outside keypaste's protection, as [THREATS](THREATS.md#assumptions-and-scope) says. Where keypaste writes an AI tool's sandbox settings, with the person's consent, the tool enforces them. keypaste does not claim to contain a same-user process, and never starts agents or projects on its own.
14. Every release opens the vaults of every release since 0.5.0, and KeePassXC 2.7 or later opens what keypaste writes.

## Publisher statement

*Needs legal review before it is relied on.*

- keypaste can't read a vault. The master key never leaves the person's computer, and a keypaste server holds ciphertext at most.
- For a share link, keypaste's service keeps the ciphertext until the link's last view, its expiry or a revoke. For 30 days from when the link was made, whichever of these ended it, the service also keeps the sender's account and email address, the time of each open and, when the opener is signed in, their account and email address; the sender reads those times and the openers' addresses for the same 30 days. Deleting the sender's account removes all of this at once, and deleting an opener's removes their account and address. The service sees each opener's IP address as they open the link [T-33].
- The update channel is a trust point. Whoever publishes an update can ship code that reads future vaults, until builds anyone can check exist [T-21] [T-67].
- An update installs only when the person chooses Update now, unless they turn on installing at a quit after a 48-hour hold, as [the desktop app's section](#the-desktop-app-100) says.
- keypaste makes no promise about resisting or announcing legal orders, or about a change of control.

## Guarantees and limits

How this version keeps the [laws](#security-laws), and what it can't prevent. The laws are what keypaste promises. The details here can change in a later version, and the [changelog](CHANGELOG.md) says when they do. [THREATS](THREATS.md) has each one's detail and tests. **v0.3.0** marks what the published CLI and bridge `v0.3.0` do, which later versions keep. **1.0.0** marks what the published 1.0.0 added, which includes the whole desktop app. **1.0.1** marks what the published 1.0.1 added. **1.0.2** marks what the published 1.0.2 added. **Next extension** marks what keypaste 1.0.1 or 1.0.2 does on its side but takes effect only with the browser extension's next store version. **Unreleased** marks what is in the source on `main` after 1.0.2, headed for the next release. A line with no mark holds from `v0.3.0` on, or, under a heading with a mark, from that heading's version on.

### What agents may do

- A value is released only on your answer, a grant you gave or a rule you set. A grant is an approval that ends, such as an Always allow until the vault locks. A rule is a standing setting: per-category Ask, Allow or Block, Ask by default, with each Allow confirmed in the app (1.0.0), or a `policy.toml` rule (v0.3.0) [T-12] [T-15]. Unreleased: a rule is Without asking, Asks or Never for a place, from everything down to one item, for all agents or one. Every value asks until you set something, except a key you marked not secret.
- A rule that can't be read or checked denies. An unsealed rules file reads as the defaults, which ask about every value, and an unreadable one refuses every request [T-15]. Unreleased: while a rules file is ignored, keypaste asks about every value it doesn't block, until you start the rules over in the app. Until then no change writes over a file it ignores or can't read; a terminal can only disconnect an agent or, once you allow it in the app, start the rules over. A vault at a new path keeps only what its earlier rules block, until you say in the app that it moved, which keeps what you allowed too. A file with a newer format version than the build's is not read, which refuses every request [T-15].
- Unreleased: a field's type decides what leaves keypaste on every path that reads a value: an agent's request, listing and `run`, `kp://` references, `{S:}` placeholders, auto-type, share links, a project's export and `.env` copy, and `keypaste get` and `show --reveal`. For an agent every type asks by default, and reading a Private key, a Passkey or a one-time code's setup key is Never by default. A key you marked not secret is read without asking and logged, unless you added Asks for its place. A Private key that is a project's variable never goes to an agent's `run`, and is written to a project folder's `.env` that you have keypaste keep up to date. A field with no type, or a type the build doesn't know, counts as Secret until you confirm one [T-8] [T-13].
- Unreleased: each type's release form holds whatever rule decides: a one-time code gives only its current code, and a Private key and a Passkey give nothing, unless a rule for that kind of value, set in the app, lets the stored value leave; a rule for a place alone and an Always allow that doesn't name it never do. The one other way out is a project folder's `.env` that you have keypaste keep up to date, which holds a Private key as stored; a Passkey never goes there [T-8] [T-92].
- Unreleased: a rule names what an agent may do (use, read, see, or add and change), where, and for all agents or one. The more exact place wins, and of two for one place the stricter; a Never for all agents holds unless the agent's own rule is for the same place or one inside it. Rules are set in the app only. Each prompt and log line names the field's type and what it gives [T-12] [T-41].
- Unreleased: a field whose type changed to one that gives more anywhere but this computer's app, on another device, in another program or by a merge, is still decided by the type this computer last recorded, until you confirm the change in the app, where the field's row says so with a button to confirm it [T-86].
- Unreleased: a reference gives its source's value in the source's form. An agent's request is decided by what is set for the field it asked for, for each reference on the way and for the source, and the strictest answer holds; the agent must be able to see all of them; the prompt and the log line name both fields. A missing source, a loop, more than 10 steps or a reference by title, text or path is refused, never given as its text, and a linked set refuses a reference. An agent's request, a run or a share link whose value reaches another item only through a placeholder, such as `{S:NAME}` or `{PASSWORD}` reaching a reference, is refused [T-8] [T-88].
- One approval releases one field (v0.3.0), or one field or attachment (1.0.0).
- A linked set of up to four fields is allowed together in a prompt that names every field, asked every time, and logged one line per field. No rule releases a set today (1.0.0) [T-56]. Unreleased: how many is a setting in the app, one to six, for all agents or one of them, and the prompt shows each name whole and says how many values are asked for when not all of them are in view.
- The agents' `run` tool gets a whole stage's values for a child process, logged by the app before they leave, and is asked every time (1.0.0). Unreleased: it asks, runs or is refused as the rules for its keys say, and an Always allow can cover it [T-30] [T-35]. A command that opens the vault itself with the master password, such as `get`, `show --reveal` or `project export --reveal`, is the person's own act and unlogged, a known limit [T-30].
- Copy as .env in the app puts a stage's values on the clipboard, all or none, through the countdown that clears it and with the secret markers; a protected stage asks first (1.0.0) [T-19] [T-66].
- Always allow is a grant by default: it covers what its second step shows, for the agent that asked unless you choose all agents, and ends when the vault locks unless you choose another end there. It is offered only to a bridge with a name (`--client-label`), for commands that use keys, for reading one value and for saving a key it was given, never for a linked set, a replaced value or an item change. A Never still wins, and each release under it is logged. The strip at the window's foot names the agent while one until the lock holds, and ends it; you change or remove any on the agent's page (unreleased) [T-3] [T-14] [T-73].
- Unreleased: an agent connected in a vault, or one without a name, sees the title, group, tags and website of the items in your projects, and of others once you add them under Can see. A username's value asks like any other [T-4].
- Unreleased: an agent with a name gets nothing from a vault until it is connected there. Where all agents get more there than a new one does, connecting says what, and the agent asks each time, whatever all agents get later, unless you pick the same for it; that choice is saved together with the connection. Disconnect ends what it gets in every vault, a locked one at its next unlock. What is Never is refused without asking. A bridge without a name can't be connected: it sees what all agents see, within a narrower `--expose` where its setup has one, is asked about every value but that of a key marked not secret, even where all agents get it without asking, and never runs a command [T-4].
- Unreleased: every agent with a name is offered `run`, and each command asks, runs or is refused as the rules for its keys say; a bridge without a name never runs one. A terminal can only disconnect an agent or, once you allow it in the app, start a vault's rules over [T-3] [T-41].
- A search names up to 25 items at once for the bridge, with their origins and the links among them (1.0.0). A username can be shown only if the agent may read it without asking. Unreleased: an agent sees up to 5 items at a time for text or site searches and up to 25 for a search by project alone. Both count the remaining matches. An overview lists projects and up to 25 other items [T-55].
- An agent may ask you to save a value at a place it names, and never receives that value (1.0.0) [T-54].
- An agent may hand over a value it holds, such as a key it just created, for you to save. Unreleased: the card says which key it is for and that the agent sent it. keypaste refuses if saving is Never or, for a replacement, if replacing is Never. For a key without a value, it asks unless you chose Without asking or Always allow. Replacing a value asks every time, and the old value goes to the item's history, which keeps as many versions as the vault is set to, ten by default. The field is marked as supplied by that agent, which Details shows with a reminder to rotate it until the value changes, the log names the origin and never the value, and the agent gets no value back (1.0.1) [T-54] [T-79].
- A variable two items in a stage hold with different values is yours to pick: an agent's run that needs it waits on keypaste's prompt. Unreleased: Allow once settles that one run, Always allow keeps the pick for that agent until you remove it, and a pick you make in Projects settles every run. Equal values resolve silently and an agent never picks (1.0.1) [T-13].
- An agent may ask for a value by what it is for, a project's variable or an item's field. One the vault holds is asked for as a request for that field is. One it doesn't hold you type in keypaste's own prompt, and the agent isn't shown it: a save and another stage's value are asked every time, never under a grant or a rule. A value you typed is afterwards decided as any other key is. A production value is never offered to another stage, nor another stage's to production. A refusal ends that one request and holds the agent's next one for a missing value back for a minute. Each request, answer, save and link the app answers is logged before the reply, naming where the value came from and never the value (1.0.1) [T-54] [T-77] [T-78].
- An agent may ask you to move an item it sees whole to Trash or mark it expired, and to delete for good only an item it created through an approved save. Each asks unless your rules say Without asking or Never for it; marking an item expired asks every time. It may add or remove the item's `needs-update` tag without asking. A Never on changing items refuses both of these too, and no Always allow covers a change. Each change's line is written before the vault is saved, and a change whose line can't be written isn't made (1.0.0) [T-57].
- Every answered request is logged before the reply, and a release that can't be logged is refused (v0.3.0) [T-6]. In the unreleased version, the app records a cancellation while an agent waits for an unlock. The bridge records it if the app fails to answer or confirms it could not write the line. If the app confirms a write in progress but the bridge gets no final answer, the bridge denies the request without claiming a record [T-6] [T-81].
- Titles and reasons are sanitized, and the reason is shown as the agent's (v0.3.0) [T-1] [T-2].
- One prompt at a time across every vault open in the app (1.0.0). A prompt expires after 45 seconds, and a refusal holds the next for 60 seconds (v0.3.0) [T-11]. Unreleased: every request that asks you, an agent's, a terminal edit's or a browser's, waits in one line of at most twelve, three per asker, and the rest are refused as busy. Each card's 45 seconds start when it first shows, and a card arms again each time it is shown. An agent's card you have begun to answer, by typing, Generate or Always allow, stays past them until you finish, the vault locks or the agent gives up, and so does one that asks for a value while no other request waits; the agent is still told in time that you haven't answered. An agent's card closes when the agent gives up. A terminal's or browser's card whose asker gave up, or that ran out, stays saying "Expired, nothing was given" until you dismiss it or lock. An agent's request that ran out can be opened again from the app for an hour; the list names what is asked and never a value, and a lock ends every one. A card opens with nothing focused, and Return and Space answer nothing until you click or Tab to a button. A card's window title never names a vault, item or agent [T-2] [T-11] [T-43].
- No agent request can make a password prompt appear (v0.3.0), except, unreleased, keypaste's own unlock card, which asks only for the vault's master password and only inside keypaste [T-7]. 1.0.2: a request to a locked vault waits up to 45 seconds in Waiting to unlock. The password field, Touch ID and Windows Hello sleep until you press Unlock [T-7] [T-81]. Unreleased: the request puts up keypaste's unlock card instead, in the corner where its menu bar or tray icon is. The card takes no key until a second has passed with none typed, then takes the master password into keypaste, and its field is disabled whenever the keyboard is elsewhere; Touch ID and Windows Hello ask only when you press them there [T-7].
- 1.0.2: with keypaste closed, a request starts the app installed beside the `keypaste` that asked, never one found on `PATH`. The app opens at its unlock, asleep, and the request waits there; unreleased, with its window hidden and the unlock card up. A start opens no vault and asks for no password. After an uninstall nothing is started until you open keypaste yourself, and a copy started during one writes nothing [T-39] [T-81].
- Unreleased: Help › Uninstall keypaste…, and `keypaste uninstall` once you answer it, also remove keypaste itself and what keypaste wrote in its own folder, where the way it was installed allows it. Vaults, their backups, key files and any file keypaste doesn't know stay, wherever they are, and nothing is reached through a link. A name counts as keypaste's only in the case keypaste writes it, and in a folder you named, a file under the sign-in's name goes only if it reads as keypaste's sign-in [T-24].
- The bridge holds no vault and makes no network request (v0.3.0) [T-9]. 1.0.2: starting the app for a request is a local program start, with no secret in it.
- The local pipe admits only the current user (v0.3.0) [T-10].
- Each vault has one approver; CLI edits go to it and wait for you (1.0.0) [T-29] [T-43]. Unreleased: each command asks you once, and the terminal learns whether what it names exists only if you allow it [T-43].
- Agent rules hold only while sealed, each vault's apart under its own key; otherwise every value is asked (1.0.0) [T-15].
- A tool Connect sets up reaches the local account's vaults, as the bridge reads them at each start, through one bridge that asks each vault's own approver (1.0.0). Unreleased: it gets nothing in one until you connect it there [T-4] [T-63].

**Limits**

- An agent's name is its own claim and unauthenticated, so whoever starts a bridge gets what an Allow gives, even under another agent's name. The prompt and the log name the agent as it names itself, which keypaste can't check [T-3] [T-14] [T-36].
- A rule covers the vault's current contents, so a new field or tag changes what an Allow releases [T-13].
- Nobody reads the reason behind an unasked release, and timing reveals what is released without asking [T-12] [T-17].
- Unreleased: keypaste 1.0.2 and earlier don't know field types. A device still running one releases a typed one-time code's setup key, a Private key and a Passkey under its old rules, and writes fields the upgrade converts again at the next unlock here; update every device that uses the vault [T-8] [T-86].
- Unreleased: a field guessed as a type you can be shown whose value is in fact secret, such as a date or a plain-looking address used as a password, shows on screen until you correct its type; an agent still asks for it. A key you marked not secret stays so whatever value it holds later, and agents read it without asking [T-13].
- A run's command is the runner's claim, and a run can leak values its scrubber misses [T-30] [T-35].
- A CLI command that opens the vault itself writes no log line: `get`, `show --reveal` and `project export --reveal`. It is the person's own act and a known limit until logging ships [T-30].
- A token bundle made before 1.0.1 still can't be revoked, and opens with its token in 1.0.0's CLI; rotate its values [T-32].
- There is no prompt limit across items [T-11].
- Nothing recalls a client's copies or revokes a credential at its issuer [T-12].

### Browser fill (1.0.0)

- keypaste answers only its own extension's three builds, under its own host name, and never writes KeePassXC's [T-48] [T-49] [T-60].
- A browser pairs only once you confirm, in keypaste, the code its extension shows. One pairing request is asked at a time, and a refusal holds the next back for a minute up to an hour [T-48].
- One pairing per browser serves every vault unlocked on this computer. keypaste keeps only a hash of the extension's key, and the pairing counts only while an unlocked vault's seal holds it [T-50].
- Nothing is asked of keypaste as a page loads, with one exception, unreleased and for the next extension: when a page shows a one-time code box, the extension asks once, again after a vault locks or unlocks, and again when you return to a page that was told no, whether a login for that page's own site may have a one-time code. The answer is yes, no or can't say, with no name, number or value, and isn't logged. Clicking keypaste's key icon in a login field lists the page's logins from every open vault by title, with no password. Next extension: a trusted click in the login field itself opens the same list, and autofocus or a page script's event never does [T-59].
- A login fills only when you pick it in that list, at once, and every fill is logged with the page's origin before it leaves keypaste. Next extension: a login's one-time code fills the same way, and a pick fills only the fields the page shows, so a page with a username field and no password field gets no password. Unreleased, for the next extension: where the page asks only for an email, the pick fills the login's email in its username's place, if its Email field holds one address and its username isn't an email itself; the list never carries an email [T-59].
- Next extension: after a fill, the next click on keypaste's key icon, or press of its fill shortcut, within two minutes on a page of the same site fills the part left with no list, once each: the password after the username, and the item's one-time code; after a picked one-time code, the username and password follow the same way. keypaste decides it, not the extension: it checks the pairing, the item, the registrable domain and scheme, the two minutes and the parts left, and logs it as continuing your pick. The extension keeps what may continue for the tab it filled, and forgets it when that tab closes or leaves the site [T-59].
- A pick counts only from a trusted click or key on a list the page hasn't faded, filtered or covered. The extension takes the site from the browser's tab, never from the page [T-59].
- An item matches a page only on its own host or a subdomain, with the same scheme and port, within one registrable domain, by its website or a further one in a `KP2A_URL` field; unreleased, KeePassDX's `URL_1`, `URL_2` … fields match the same way, and an Android app's package name never does. Next extension: an item's own switch, off by default, widens it to any page on its registrable domain, and a reviewed library lists sites that share one sign-in [T-58] [T-70]. On an `http` page, a single-label host or a form posting to another site, the list says so before you pick [T-58].
- An item KeePassXC hides from browsers, on it or a group above it, is never listed, and a pick of it fills nothing; unreleased, nor is one Strongbox keeps out of AutoFill [T-58].
- The extension refuses a login form in a frame from another origin before keypaste is asked [T-58]. Next extension: an `https` frame of the page's own site, the same registrable domain and scheme, fills as the page does, with its own logins. A sign-in frame from another site, in an `https` page, is offered only its own site's logins, never the page's, and only when keypaste knows it as that page's sign-in frame or you trusted it in keypaste's own window, which asks only when one of your logins is for the frame's site; Settings › Browser lists each trust and removes it. A trust is kept only once its log line is written, as a pairing is. The extension still refuses a sandboxed frame, or a frame of another origin that is not `https`, before keypaste is asked [T-80].
- A release carries one item's username, password, title and UUID, and nothing else. Next extension: of the username and password, only those the page shows, with the login's email in the username's place, never beside it, where the page asks only for an email (unreleased); a code fill carries only the item's current one-time code, never its seed [T-60].
- Next extension: a browser may ask keypaste for a generated password, preset by the page's `passwordrules`, `maxlength` and `pattern` and by the library's rules for the site; it stays in the generator's history, and once filled on a sign-up page it is kept as a draft login until you save it or cancel. You may choose its length and characters, or a passphrase, within what the site takes; those tries stay in keypaste's memory, and only the one you apply or copy is written to the history and logged [T-70] [T-71].
- Next extension: the page's list may ask keypaste to come forward with one of the page's logins shown. keypaste shows only a login that matches the page, at most one every 3 seconds, in a window that leaves the keyboard with the browser until you click. The browser hears only whether it is shown [T-59].
- Next extension: a save or update is made on your answer in the extension's bar in the page (Save, Not now, Never for this site; Update, Not now), except that a new login may save by itself after you sent it and the page showed that it worked, with a notice and Undo. Replacing a password always asks. keypaste refuses to save by itself a login with no username, one whose username an open vault already has anywhere on that site's domain, or one that would change a draft login. You can turn saving by itself off in the extension. When several logins match, the bar opens keypaste's own window, which lists them by title, username, last change and folder to update one or save a new login. The old password goes to the item's history, which keeps as many versions as the vault is set to, ten by default. Undo follows, proposals are limited in rate, those that save by themselves included, and each write is logged with the page's origin before the vault is saved, as `saved-unasked` when nobody was asked [T-68].
- Next extension: a password typed into a site's sign-in or sign-up form reaches the extension's background, and leaves it only for keypaste, when the person saves it or a new login saves by itself; sites set to Never are not offered. keypaste keeps those sites in the clear in its own folder, in no vault and never in the activity log; a paired browser can read the list and add to it while a vault is unlocked, and only you remove a site, in Settings [T-24] [T-68].
- Next extension: a paired browser's request to a locked vault waits in Waiting to unlock for up to 45 seconds. keypaste asks the master password, Touch ID or Windows Hello at once, on its unlock card over the browser or in its own window. After the unlock it finishes that request alone, under the rules above, and hands back to the browser. The master password is never typed into the browser [T-69].
- Next extension: with keypaste closed, that request starts the app installed beside the relay, at its unlock. A browser not paired yet can start it too, by your press on Open keypaste in the extension, and is told only yes or no. Yes means keypaste runs, is starting or is being uninstalled, or a browser started it in the last 30 seconds. Pairing and its code stay as they are. Any other request starts nothing [T-81].
- Next extension: the library of sites that share one sign-in and of sites' password rules is Apple's password-manager-resources (MIT), pinned, reviewed before each update ships and bundled with keypaste, never fetched while it runs [T-70].
- Checked in real Chrome, Edge, Brave, Firefox and LibreWolf on Windows, macOS and Linux with keypaste's test build (8.3a3).

**Limits**

- Whoever holds a pairing's key can list the login titles of any site it names, in the next extension with which of them keep a one-time code, and get any login listed there by claiming a pick on that site. Anything that can start keypaste as the browser can put a pairing confirmation in front of you at any time, with a code that differs from your browser's [T-48] [T-50] [T-59].
- Unreleased, for the next extension: a site can learn whether you may have a one-time code for it. While keypaste is unlocked, a code box on its pages gets keypaste's icon if one of your logins for it may have one and none if none does, and a page can show such a box at any time, with no click of yours. Where you keep none, the icon is there while a vault is locked or keypaste is closed and gone while all are unlocked, so a site with a code box can tell whether a vault is locked even when you keep nothing for that site. That keypaste is there, its icon in any field already shows, but that icon is the same to the page whether or not a vault is locked. A site learns nothing about other sites. Whoever holds a pairing's key can ask the same about any site, with no log line to show it; keypaste answers at most 60 such questions per pairing in 10 minutes, counted until it quits, and then says it can't say [T-59].
- A filled password belongs to the page and the extension, whose scripts or updates can send it anywhere [T-60].
- A page that fools you into picking from a list it didn't tamper with, or a compromised page of the site itself, gets the login picked on it. Whoever controls a subdomain of an item's site has its login listed there [T-58] [T-59].
- Next extension: for two minutes after a fill, any page of the item's site gets the part left with one click on the key icon and no list. That it is the same tab is the extension's word, which keypaste can't check [T-59].
- Next extension: the page around a trusted sign-in frame, or one keypaste knows, can draw over the frame, and a trust covers every page of both hosts [T-80].
- Next extension: a widened match lists the login on every page of the registrable domain, and the library on every site it groups with the item's; a site there that is compromised or changes hands gets the login you pick on it [T-58] [T-70].
- Next extension: a page can draw a lookalike of keypaste's bar but can't save anything without keypaste. A compromised extension, or whoever holds a pairing's key, can claim your answer and save or update a login on a site it names. Undo refuses if the login has changed since. Undoing an update also requires the previous version in the item's history. That you sent a login which saves by itself, and that you left this on, is also the extension's word, so a compromised one can add new logins with no answer of yours; the log says `saved-unasked` [T-68]. A saved password is whatever the form held when the extension read it [T-68].
- Next extension: whoever holds a pairing's key can put keypaste's unlock in front of you, and a page can draw a fake unlock asking for the master password, which keypaste never asks in a page [T-69].

### What unlocks a vault

- A master password. 1.0.0: also a key file, with or without a password, in every KeePass form; keypaste never creates a key file that is any file at all [T-27] [T-28].
- 1.0.0: a YubiKey slot in the desktop app [T-37], and Windows Hello on Windows or Touch ID on a Mac after a lock [T-44]. 1.0.2: uninstalling keypaste deletes its Windows Hello key and any Touch ID keys a crash left [T-44]. Unreleased: Touch ID and Windows Hello are off for each vault on each computer until you turn them on, and a setting keypaste can't read is off [T-44]. Where one is on and asks after the master password, to be kept for after the next lock, the vault stays locked to its window, agents, terminals and browsers until you answer, then opens once for all of them, whatever the answer [T-44].
- New vaults are KDBX4 with Argon2d at 2 iterations, 64 MiB and parallelism 2, pinned in `src/Keypaste.Core/KdbxFormat.cs` rather than taken from KeePassLib's defaults. keypaste writes no cryptography of its own and reaches the format only through `src/Keypaste.Core/Internal/`.
- Unreleased: a vault an earlier keypaste used is upgraded once to the current format version, after you agree in the app or a terminal, or unasked where no one can be asked or no keypaste saved it before; the save that upgrades it first keeps a copy of the file as it was, `<vault>.kdbx.backups/<vault>.<time>.kept.kdbx`, for four weeks. A command that can't write the vault refuses rather than open it unconverted, except that one that only reads opens a vault marked read-only with the upgrade made in memory [T-90]. A vault with a newer format version than the build's is refused.
- 1.0.0: unlocking warns, and still opens the vault, when the file has a lower save count than the copy this computer's keypaste last opened or saved, as putting an older copy back leaves it. keypaste's own restore doesn't warn [T-26].
- Unreleased: the website icons keypaste saves between unlocks are encrypted with AES-256-GCM under a random key kept in the vault, so without the open vault the file names no website [T-24].
- Unreleased: a vault whose file is marked read-only is never replaced, by the app, a lock, the command line, an agent, a browser or a restore, though replacing a file needs only its folder's permission. That covers a file no account may write, Finder's Locked box, Windows' read-only attribute, a file made immutable on Linux or macOS, and a folder or disk that can't be written; keypaste reads the mark just before it replaces the file, so running as an administrator or root doesn't get past it. Such a vault opens to read, and values are released from it under the same rules: whatever opening it would have converted and saved, such as the type of a field another program added, is worked out in memory instead, so its answers are the ones the same file gives when it can be saved [T-90].

**Limits**

- A copy whose count isn't lower, a vault keypaste hasn't saved yet, a first open on a computer and a deleted home record go unnoticed [T-26].
- While a vault is read-only, an Always allow kept as a rule can't be taken away or tightened, nor a folder's allow or a browser's pairing, since each change is counted in the vault: it goes on releasing until the vault locks, and again after the next unlock. Disconnect the tool or lock the vault to stop it, and make the file writable to take it away. An Always allow held only until the lock can still be ended (unreleased) [T-90].
- A read-only mark keeps keypaste from the file, not any other program, and a mark put on in the instant between keypaste's last look and the replacement is too late. A file you may not write but another account may, as in a shared folder, is saved as before where the folder allows it (unreleased) [T-90].
- A copied vault can be guessed offline without limit [T-20].
- After a password or key file change, older copies and backups still open with the old credentials; delete them.
- A lost key file or YubiKey can't be recovered [T-27] [T-37].
- Whoever passes Windows Hello as you, PIN included, whose fingerprint is enrolled in Touch ID, or who knows your Mac's login password can reopen the vault while the app runs [T-44].

### The desktop app (1.0.0)

- Secret fields show automation only their length, and a secret being edited only its field's name [T-22]. The unreleased editor keeps only the positions of a selection. It publishes no selected text and keeps no undo history. Copy in a protected editor is limited to a visible password or Secret field in a saved item’s Edit and always takes its whole current value [T-22]. 1.0.1: a value shows only by its eye, one at a time, until you hide it, leave its item, the window loses focus or the vault locks [T-25]. Unreleased: a revealed value is also hidden once Settings' Hide a revealed value after passes, a minute by default and at most five [T-25]. A click on a value selects it. An empty editable field asks before entering Edit. Edit, ⌘E or Return opens every field of the item and shows its secret values while you change them, since they are your own; the window losing focus, a menu, minimizing or hiding the window, or Hide a revealed value after with no key or click in the edit, masks them and leaves the edit open, Save or Cancel masks them again, a lock drops the edit, zeroing the secret values you typed and discarding the rest, and only Save stores the edited fields. Explicit Copy can send a visible password draft to the clearing clipboard [T-22]. On Windows 10 version 2004 and later, Hide keypaste from screen capture asks Windows to exclude each keypaste window from supported screenshots, recordings and screen sharing [T-25].
- Unreleased: Every value of a project is hidden, and protected in the vault file, unless you mark its key 'not secret' in the app; nothing in keypaste marks a key by itself. [T-13]
- 1.0.1: a field you add starts Secret, protected in the file, until it has a name; then it starts Secret when its name contains, in any case, key, token, secret, pass, pwd, pin, cvv, seed, mnemonic, passphrase, auth, credential, private, cert or otp, unless it is one of the template fields keypaste knows hold no secret, and Text otherwise. A Text field is stored unprotected and shown in the clear; type any field that holds a secret as Secret. A field keypaste did not type, such as one KeePassXC added or re-added, shows masked unless keypaste's templates write it for a value that is not secret [T-25]. Unreleased: a field without a type is given one keypaste guesses from its name, value and protected flag, safe-first: a protected or secret-looking value is never guessed a type shown in the clear, and the guess stays marked until you confirm it. In a field you add, a value typed masked stays masked and protected whatever you name the field, until you choose a type that shows it. Secret, Certificate and Private key start hidden. An item's notes and a field you made a Note are readable on screen until you hide them with Starts hidden in Type and rules, a password or key kept in one included, and agents are asked for a Note either way; nothing else hides one, not another app's protection of it, nor 1.0.2 having masked it. A field keypaste only guessed is a Note, such as several lines another program added, starts hidden, and the app's search doesn't read it, until you choose Note for it; one whose name keypaste knows holds no secret is shown. A one-time code shows its current code and hides its setup key. A Private key shows only its kind and fingerprint, with no Copy or Reveal, and a Certificate's Save a copy writes only its certificates, never a private key pasted with them. A type change in the app that gives agents more, a looser type chosen in Type and rules or at Save included, takes effect only after a sheet naming what it allows [T-25] [T-86].
- 1.0.1: every generated password is kept in the vault's generator history as a protected value that the item list, search, agents and browsers never show, until you delete it [T-71]. Next extension: the ones you only try in the browser's popup are the exception, as they are never saved.
- Copies clear after 15 seconds by default if nothing was copied since, as `keypaste get` does; unreleased, Settings' Clear copied values after sets the app's time from 5 seconds to a minute, never off [T-19]. Unreleased, the app and `keypaste get` ask the system whether their copy is still there and read nothing to find out; when the system can't say, they clear, and a `get` whose clear fails says so and exits 2 [T-19].
- 1.0.1: your own copy of an item's value is counted in the file, as the item's KeePass last access time and usage count, which an agent's release or a browser fill never moves. Only a copy after the item's last change counts. It is written with the next save, or by one save at lock or quit, never a save per copy; a lock with uses pending refuses requests and hides values at once, and drops the key once that save has read its file back, or after at most 10 seconds when an unlock or a quit goes on without it [T-72].
- Several vaults can be open at once, each with its own claim and pipe. The idle lock, `Ctrl/Cmd+L`, Lock in the menu bar or tray and quitting lock them all; unreleased, so do the computer going to sleep and its screen locking, each a setting on by default, where the system tells keypaste; a Linux desktop may not report its screen lock, and keypaste can't tell. A vault being unlocked as a lock arrives stays locked, its key in memory until that unlock ends; one waiting only for Touch ID or Windows Hello after its password has its key wiped at once [T-44]. Every lock, `keypaste lock` included, refuses the window, agents, terminals and browsers at once; only the save already under way may finish, even one waiting for another vault's save, on a copy nothing else can read, before the key is dropped, after 10 seconds at most. A change of the same vault still waiting for its turn is not saved, and keypaste names it to you at that vault's next unlock and tells the program that asked. Closing the window into the menu bar or tray locks none: they stay unlocked and keep answering agents until one of those, or `keypaste lock` [T-23] [T-29].
- The idle lock comes after 30 minutes by default, and at most 8 hours [T-23].
- 1.0.1: a lock, or a merge of another program's save, refuses new reads of the open vault at once and closes it when the reads already under way finish, after at most one second [T-23].
- The search shortcut, ⌃⌘K or Alt+Shift+K until changed, is registered through the system's own hot key or key grab, which hands keypaste that chord alone and reads no other key. It only brings forward the window with its search, the unlock screen or a waiting prompt, which comes with nothing focused and disarmed. The search names items by title, username and folder or vault, and by the field or attachment it was found by. It reads the names of an item's fields and attachments and the values its page shows unmasked, and never a value that starts hidden, so finding an item never confirms one. A field the file protects starts hidden, whatever its type, except a note, an item's own or a field the person made a Note: a search reads it unless the person hid it, and if another app replaces its text, the new text shows and is found too. A result names the field and never its value. The terminal's `ls` searches names, usernames, tags and web addresses (`ShownSearchTests`). An agent's search can show a username only where the agent may read it without asking [T-55]. The app copies only at the person's key through the same clearing copy, and a lock ends it; the window keeps its fixed title. Recent searches are kept in memory for the vault they ran in, only when the search found an item, never written to a file, and any lock forgets them (unreleased) [T-7] [T-11] [T-19].
- Notifications carry fixed words only [T-51].
- Crash reports are sent until you turn off Settings › About › Diagnostics › Send crash reports, which, unreleased, is on by default, hold no value, name or path, and never come from the CLI or bridge [T-9]. [PRIVACY](PRIVACY.md#crash-reports) lists what a report holds.
- The app asks dl.keypaste.com for a new version 10 seconds after it opens and once a day, sending only the running version, until you turn off Settings › About › Check for updates automatically, which is on by default, and downloads a release it finds (1.0.2); the bridge never asks, and the CLI asks only when you run `keypaste update` (1.0.2) [T-9] [T-67]. 1.0.1: [what keypaste sends](docs/network.md) lists every request keypaste can make, what starts it and what stops it; with the update check and crash reports off, keypaste sends nothing unless you ask, except, unreleased, the registered name of a website on screen, to icons.notinferred.com for its icon, saved so that an unlock doesn't ask again, and a vault or key file path that is a web address is refused [T-9]. Unreleased: with Offline mode on in Settings › General, the app, the CLI and the bridge send nothing over the internet even when you ask, and a request under way as it is turned on is ended [T-9].
- An update installs when you choose Update now, or when you quit keypaste 48 hours after it found the update, while Settings › About › Install updates automatically is on, which, unreleased, it is not by default; never a version older than or the same as the running one, and never a prerelease to a release. It comes only from dl.keypaste.com, must match the release's published SHA-256, and on macOS must be notarized and signed with the running app's Developer ID team, on Windows signed by the running program's publisher. A failed check or an interrupted download changes nothing, and updating never needs the vault [T-67].
- Each save keeps the last five copies in `<vault>.backups`, plus the newest of each of the last seven days and four weeks, restorable from the unlock screen [T-26]. The app takes its copy at the first save after each unlock, unless a whole one was taken in the last 15 minutes, so the saves of an editing stretch, one per Save (unreleased), never push the earlier copies out. Deleting moves an item to Trash; v0.3.0 deletes permanently.
- A save is refused, and replaces nothing, when the new file drops an item without recording a deletion or differs from the open vault, a hardware-key vault's included. The backup and the new file are flushed to the drive (on macOS with `F_FULLFSYNC`) before the rename that puts the file in place, and the save says so when the system won't flush the vault's folder after the rename.

**Limits**

- Screen capture and onlookers can read a revealed value [T-25]. Unreleased: notes nobody hid are on screen whenever their item is open, with any password or key written in them [T-25]. Unreleased: Edit can expose every secret of one item at once, and a `.env` pasted into a new field every value in it. A capture can still include the window if Windows refuses exclusion or the capture method ignores it. The setting is unavailable on macOS, Linux and Windows before Windows 10 version 2004 [T-25].
- A closed window is not a locked vault: until a lock, anyone at the computer can open the window again from the Dock, the menu bar or the tray [T-23].
- Clipboard managers can ignore keypaste's markers [T-19].
- `recent.toml` shows where vaults and key files are [T-24].
- On Linux an update's only check is its checksum, which comes from the same origin as the AppImage [T-67]; unreleased, a `.deb` or `.rpm` from keypaste's repository is checked by your system against keypaste's repository key [T-67].
- An earlier master password and write access to the directory roll the vault back [T-26]; keep backups off the disk too.

### Memory

**Limits**

- There is no in-memory secrecy. Immutable strings, swap, dumps and any process running as you can expose values, resolving a request reads passwords into memory, and keypaste can't defend a compromised local account [T-18].
- v0.3.0 keeps an approved value for its `--max-ttl`; 1.0.0 keeps none [T-18].

### Plaintext and file limits

- An agent's run passes values only in the child's environment and writes no environment file, which `verify-approval-e2e.sh` checks (1.0.0) [T-30].
- Unreleased: a File variable reaches a run as a path to content keypaste serves from its memory while the run lasts, never the file's content on disk (law 4): on Linux a memfd set to 0400 and sealed, at `/proc/<keypaste's pid>/fd/N`; on macOS a FIFO, mode 0600, in a folder of its own, mode 0700, refilled for each open; on Windows a named pipe with a random name that only the current user may open, from this computer only, and that no other process can already hold. Serving stops and the path goes when the run ends [T-87].

**Limits**

- A command an agent started before a lock, or before the app closed, isn't stopped by either: it runs until it ends or reaches its time limit, 120 seconds unless the agent asked for another and at most 600. It keeps its values until then, and process inspection and logs can expose them.
- Unreleased: a File variable's path is gone when the run ends, and on macOS and Windows a tool that seeks in its file, needs its size or maps it can't read it; such a tool needs the person's own export, `keypaste get <item> --attachment <name> -o <file>`, which writes it to disk. A served file's memory can be swapped like keypaste's own. A macOS run folder left by a keypaste that was killed holds an empty FIFO and no content, and the next run that serves a file removes it [T-87].
- `project set <project> KEY=value` puts the value in shell history; the command warns (v0.3.0).
- A variable's earlier values go to the item's encrypted history, which keeps as many versions as the vault is set to, ten by default.
- `project export --reveal`, `--dotenv` before 1.0.1, writes plaintext, owner-only except on Windows, where the file inherits directory permissions (v0.3.0).
- `get --attachment`, `attachment save` in 1.0.0, writes an attachment unencrypted to a file keypaste can't take back (1.0.0).
- Deleting a file doesn't erase storage; rotate credentials that were committed or shared.
- A share link opens for anyone holding it unless it was made with a passphrase, and only a long one, such as a generated one, protects an intercepted link. The terminal makes one unless told not to; the app leaves it to you and starts without one (unreleased) [T-33].
- A share link opens only in keypaste, which decrypts it on this computer; keypaste.com's page never shows a value, and a link from another host is fetched only once you agree to that host (1.0.0) [T-33].
- A sign-in link confirms only a sign-in this computer asked for (1.0.0) [T-62].
- Unreleased: a project folder's `.env` that you have keypaste keep up to date holds its values unencrypted, and any program running as you, an agent among them, reads it without asking [T-92].
- Importing a `.env` keeps no copy of the file. One that 1.0.1 or 1.0.2 kept inside the vault's encryption is never shown or restored and is deleted 7 days after its import; backups and synced copies keep it until they roll over [T-64].

### Audit

- The log is hash-chained and appended to. `keypaste log verify --expect <hash>` checks it against an anchor you kept (v0.3.0) [T-5].
- Only the vault's approver rewrites it: lookups older than 30 days fold into one summary line per agent or browser pairing per day, and days past the period you keep it for (a year by default) are removed whole. Every other line keeps its bytes, and a line signed with the vault's key seals the result (1.0.0) [T-5].
- Everything up to the vault's anchor is protected. Each save of the vault keeps the hash of the log's latest line in the vault, and any edit, removal, reordering, signature taken off or cut before that line is caught. A save moves the anchor only while the log still reaches the last one with its chain intact. The app checks at unlock and says so in a notice; after a failed check the anchor stays until you choose Keep this log in Activity or run `keypaste log verify --checkpoints --accept`, which also checks it without the app (unreleased) [T-5].
- Each line written while the vault it names is unlocked, by the app or a command that unlocked it, carries a signature from that vault's audit key, which Activity and `keypaste log verify --checkpoints` check. A line naming no vault or a locked one, the bridge's own line when the app did not answer, and a line keypaste 1.0.0 writes are unsigned by design, since none of their writers holds the key; so is the first pairing's line on a vault keypaste has never saved, which is written before the save that gives the vault its key (1.0.1); a line that cannot be signed is refused. The owner signs a line at each unlock and lock, so lines written after keypaste stopped without locking are shown as such. A compaction signs only its own vault's lines. 1.0.0's checkpoints still verify (unreleased) [T-5].
- Each line written for a connection names the program on it, its process id, executable path and code signature state, as advice that refuses nothing (1.0.0) [T-10].
- Item titles are sanitized. A reason is kept as a 200-character excerpt, its length and its hash (v0.3.0) [T-2]. `v0.1.0` records the request argument, which can be an opaque handle.

**Limits**

- Lines written since the vault's last save can be rewritten, stripped of their signatures or cut by anyone who can write the file, and whoever holds the unlocked vault can sign anything [T-5].
- A browser fill's line names the site, as its origin, where each item was filled or refused (1.0.0), and so does each save or update's (unreleased).
- Kept forever, the log grows until archived ([archiving it](docs/audit-log.md#archiving-it)), and it can hold sensitive text agents wrote.

[T-1]: THREATS.md#t-1--prompt-injection-through-item-names
[T-2]: THREATS.md#t-2--prompt-injection-through-the-agents-stated-reason
[T-3]: THREATS.md#t-3--confused-deputy-a-malicious-or-impersonating-client
[T-4]: THREATS.md#t-4--over-exposure-of-the-listing-surface
[T-5]: THREATS.md#t-5--audit-log-tampering
[T-6]: THREATS.md#t-6--unlogged-access
[T-7]: THREATS.md#t-7--where-the-master-password-is-typed
[T-9]: THREATS.md#t-9--exfiltration-and-telemetry
[T-10]: THREATS.md#t-10--the-approver-channel
[T-11]: THREATS.md#t-11--prompt-fatigue-and-clicking-yes-to-make-it-stop
[T-12]: THREATS.md#t-12--a-standing-approval-used-under-a-reason-nobody-read
[T-13]: THREATS.md#t-13--an-allow-covers-a-kind-of-value-not-the-values-you-pictured
[T-14]: THREATS.md#t-14--an-allow-is-a-standing-grant-to-anything-that-can-reach-the-owner
[T-15]: THREATS.md#t-15--agent-rules-are-a-file-any-program-of-the-persons-can-write
[T-17]: THREATS.md#t-17--a-timing-oracle-over-allow
[T-18]: THREATS.md#t-18--memory-dumping
[T-19]: THREATS.md#t-19--clipboard-scraping
[T-20]: THREATS.md#t-20--a-stolen-vault-file
[T-21]: THREATS.md#t-21--the-released-binary-is-not-the-source-you-read
[T-22]: THREATS.md#t-22--the-desktop-apps-accessibility-layer-as-a-read-path
[T-23]: THREATS.md#t-23--what-auto-lock-is-for-and-what-it-is-not
[T-24]: THREATS.md#t-24--recenttoml-tells-anything-that-can-read-keypaste-where-your-vaults-are
[T-25]: THREATS.md#t-25--a-value-on-screen-because-somebody-asked-to-see-it
[T-26]: THREATS.md#t-26--restoring-a-backup-while-the-app-is-locked
[T-27]: THREATS.md#t-27--naming-a-keyfile-tells-the-machine-where-the-second-factor-is
[T-28]: THREATS.md#t-28--a-keyfile-that-is-any-file-at-all-is-one-edit-from-losing-the-vault
[T-29]: THREATS.md#t-29--which-app-has-a-vault-open
[T-30]: THREATS.md#t-30--a-run-asks-the-session-for-a-whole-stages-values
[T-32]: THREATS.md#t-32--a-scoped-token-is-a-bearer-credential
[T-33]: THREATS.md#t-33--whoever-holds-a-share-link-can-open-it
[T-62]: THREATS.md#t-62--a-share-token-is-a-bearer-for-making-links
[T-64]: THREATS.md#t-64--moving-a-folders-env-into-keypaste-could-lose-or-leave-its-values
[T-66]: THREATS.md#t-66--copy-as-env-puts-a-whole-stage-on-the-clipboard
[T-35]: THREATS.md#t-35--a-run-keeps-values-out-of-the-result-not-out-of-the-agents-reach
[T-36]: THREATS.md#t-36--an-agents-settings-bind-only-the-bridge-that-names-them
[T-37]: THREATS.md#t-37--a-yubikey-protects-a-copied-vault-not-an-unlocked-one-and-a-lost-key-locks-it
[T-39]: THREATS.md#t-39--the-terminals-keypaste-is-whatever-its-path-entry-or-link-names
[T-8]: THREATS.md#t-8--only-the-requested-field-leaves-and-only-on-one-path
[T-41]: THREATS.md#t-41--an-agent-asks-for-more-access
[T-43]: THREATS.md#t-43--a-terminal-asks-the-owner-to-change-the-vault
[T-44]: THREATS.md#t-44--quick-unlock-stands-in-for-the-master-password-after-a-lock
[T-48]: THREATS.md#t-48--the-browser-relay-holds-released-passwords-in-plaintext-and-anything-can-start-it-or-ask-to-pair
[T-49]: THREATS.md#t-49--another-program-answers-keypastes-host-name
[T-50]: THREATS.md#t-50--a-pairing-is-a-bearer-key
[T-51]: THREATS.md#t-51--a-notification-is-read-by-more-than-the-person
[T-54]: THREATS.md#t-54--an-agent-asks-the-person-to-save-a-value
[T-55]: THREATS.md#t-55--a-search-maps-the-persons-infrastructure
[T-56]: THREATS.md#t-56--a-linked-set-rides-one-approval
[T-57]: THREATS.md#t-57--an-agent-changes-an-item
[T-58]: THREATS.md#t-58--a-page-that-is-not-the-items-site
[T-59]: THREATS.md#t-59--keypaste-believes-the-extension-about-which-page-asks-and-whether-the-person-picked
[T-60]: THREATS.md#t-60--the-extension-someone-elses-code-receives-passwords
[T-63]: THREATS.md#t-63--all-vaults-reaches-vaults-added-later
[T-67]: THREATS.md#t-67--an-update-replaces-the-app
[T-68]: THREATS.md#t-68--a-page-or-the-extension-proposes-a-save-or-an-update
[T-69]: THREATS.md#t-69--an-unlock-a-browser-asked-for-finishes-its-request
[T-70]: THREATS.md#t-70--a-library-update-changes-which-sites-share-a-login
[T-71]: THREATS.md#t-71--generated-passwords-and-drafts-kept-in-the-vault
[T-72]: THREATS.md#t-72--the-vault-records-when-and-how-often-each-item-was-copied
[T-73]: THREATS.md#t-73--another-bridge-under-the-same-label-gets-an-always-allow-within-the-unlock
[T-77]: THREATS.md#t-77--an-agent-fishes-for-values-through-missing-value-asks
[T-78]: THREATS.md#t-78--a-value-reused-across-stages
[T-79]: THREATS.md#t-79--an-agent-plants-a-value-it-supplies
[T-80]: THREATS.md#t-80--a-sign-in-frame-of-another-site
[T-81]: THREATS.md#t-81--a-same-user-program-brings-keypaste-forward-and-writes-rows-on-its-unlock-screen
[T-86]: THREATS.md#t-86--a-fields-type-changed-outside-this-computers-app
[T-87]: THREATS.md#t-87--a-file-variable-served-to-a-run
[T-88]: THREATS.md#t-88--a-reference-reaches-another-items-value
[T-90]: THREATS.md#t-90--keypaste-replaces-a-file-the-person-marked-read-only
[T-92]: THREATS.md#t-92--a-kept-env-is-readable-by-anything-running-as-you
