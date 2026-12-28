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

Up to `v0.3.0`, the binaries are unsigned and un-notarized, so Gatekeeper and SmartScreen may warn. From 1.0.0, the Windows programs and MSI are signed with keypaste's Authenticode identity, and the macOS code is signed with its Developer ID and notarized, with the disk image's ticket stapled; Linux binaries stay unsigned. 1.0.2: keypaste's apt and dnf repository is signed with keypaste's repository key, and the system checks each `.deb` or `.rpm` against it ([RELEASE](docs/RELEASE.md#linux-repository)). SmartScreen may still warn while the identity builds reputation.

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
- A share link's encrypted item is available until the last view, expiry or cancellation. The service deletes it on cancellation, after the last view or at cleanup after expiry. The record of the link lasts 30 days from creation, even after the link stops working. It holds the sender's account and email, the time of each open and, for a signed-in opener, their account and email. The sender can see the times and those email addresses. The service sees each opener's IP address. Cleanup runs every 30 minutes [T-33].
- Confirming deletion locks the account, signs out every computer and stops its links opening at once. Unless cancelled, deletion takes place within seven days of the lock. It removes the account, its links and their records. On other links it removes the opener's account and email but leaves the time of the open. A separate record keeps the reference number and dates for 24 months after deletion, without an account or email. Backups may hold earlier copies until they expire [T-33].
- The update channel is a trust point. Whoever publishes an update can ship code that reads future vaults, until builds anyone can check exist [T-21] [T-67].
- An update installs only when the person chooses Update now, unless they turn on installing at a quit after a 48-hour hold, as [the desktop app's section](#the-desktop-app-100) says.
- keypaste makes no promise about resisting or announcing legal orders, or about a change of control.

## Guarantees and limits

How this version keeps the [laws](#security-laws), and what it can't prevent. The laws are what keypaste promises. The details here can change in a later version, and the [changelog](CHANGELOG.md) says when they do. [THREATS](THREATS.md) has each one's detail and tests.

Version numbers from **v0.3.0** through **1.1.0** show when a change reached the command and bridge. The desktop app starts at **1.0.0**. An unmarked line starts with its heading's version or, without one, `v0.3.0`. The browser extension ships separately. [Browser fill](#browser-fill-100) describes extension 1.1.0 with app 1.1.0.

### What agents may do

- A value is released only on your answer, a grant you gave or a rule you set. A grant ends, for example when the vault locks. In 1.1.0 a rule says Without asking, Asks or Never for a place, from everything down to one item, for all agents or one. These settings replace the rules by category [T-12] [T-15].
- An unreadable rules file refuses every request. In 1.1.0, while a rules file is ignored, keypaste asks about every value it doesn't block, until you start the rules over in the app. Until then no change writes over a file it ignores or can't read; a terminal can only disconnect an agent or, once you allow it in the app, start the rules over. A vault at a new path keeps only what its earlier rules block, until you say in the app that it moved, which keeps what you allowed too. A file with a newer format version than the build's is not read, which refuses every request [T-15].
- 1.1.0: a field's type decides what leaves keypaste on every path that reads a value: an agent's request, listing and `run`, `kp://` references, `{S:}` placeholders, auto-type, share links, a project's export and `.env` copy, and `keypaste get` and `show --reveal`. For an agent every type asks by default, and reading a Private key, a Passkey or a one-time code's setup key is Never by default. A key you marked not secret is read without asking and logged, unless you added Asks for its place. A Private key that is a project's variable never goes to an agent's `run`, and is written to a project folder's `.env` that you have keypaste keep up to date. A field with no type, or a type the build doesn't know, counts as Secret until you confirm one [T-8] [T-13].
- 1.1.0: each type's release form holds whatever rule decides: a one-time code gives only its current code, and a Private key and a Passkey give nothing, unless a rule for that kind of value, set in the app, lets the stored value leave; a rule for a place alone and an Always allow that doesn't name it never do. The one other way out is a project folder's `.env` that you have keypaste keep up to date, which holds a Private key as stored; a Passkey never goes there [T-8] [T-92].
- 1.1.0: a rule names what an agent may do (use, read, see, or add and change), where, and for all agents or one. The more exact place wins, and of two for one place the stricter; a Never for all agents holds unless the agent's own rule is for the same place or one inside it. Rules are set in the app only. Each prompt and log line names the field's type and what it gives [T-12] [T-41].
- 1.1.0: a field whose type changed to one that gives more anywhere but this computer's app, on another device, in another program or by a merge, is still decided by the type this computer last recorded, until you confirm the change in the app, where the field's row says so with a button to confirm it [T-86].
- 1.1.0: a reference gives its source's value in the source's form. An agent's request is decided by what is set for the field it asked for, for each reference on the way and for the source, and the strictest answer holds; the agent must be able to see all of them; the prompt and the log line name both fields. A missing source, a loop, more than 10 steps or a reference by title, text or path is refused, never given as its text, and a linked set refuses a reference. An agent's request, a run or a share link whose value reaches another item only through a placeholder, such as `{S:NAME}` or `{PASSWORD}` reaching a reference, is refused [T-8] [T-88].
- A request can name one field or attachment, a linked set or the values a command needs.
- A linked set always asks. You allow all of it or none. The prompt names every field and the log records each separately. In 1.1.0 the limit is four values by default. You can choose one to six for all agents or for one [T-56].
- The agent's `run` tool gives a command the values it needs, up to a whole stage. The app logs them by name before they leave. In 1.1.0 the rules for the keys decide whether to ask, allow or refuse the command. Always allow can cover it [T-30] [T-35]. A command that opens the vault itself with the master password, such as `get`, `show --reveal` or `project export --reveal`, is unlogged [T-30].
- Copy as .env in the app puts a stage's values on the clipboard, all or none, through the countdown that clears it and with the secret markers; a protected stage asks first (1.0.0) [T-19] [T-66].
- Always allow is a grant by default: it covers what its second step shows, for the agent that asked unless you choose all agents, and ends when the vault locks unless you choose another end there. It is offered only to a bridge with a name (`--client-label`), for commands that use keys, for reading one value and for saving a key it was given, never for a linked set, a replaced value or an item change. A Never still wins, and each release under it is logged. The strip at the window's foot names the agent while one until the lock holds, and ends it; you change or remove any on the agent's page (1.1.0) [T-3] [T-14] [T-73].
- 1.1.0: an agent connected in a vault, or one without a name, sees the title, group, tags and website of the items in your projects, and of others once you add them under Can see. A username's value asks like any other [T-4].
- In 1.1.0 a named agent needs a connection in each vault. Connect lists any extra access All agents would give it. Unless you choose that access, it asks each time, even if you later give All agents more. Never still blocks a request. Disconnect ends access across vaults. A locked vault applies the change on its next unlock [T-4].
- An unnamed bridge sees what All agents sees, limited by any narrower `--expose` in its setup. It can't connect as a named agent or run a command. Where All agents allows a value without asking, the unnamed bridge still asks unless you marked the key not secret [T-4].
- 1.1.0: every agent with a name is offered `run`, and each command asks, runs or is refused as the rules for its keys say; a bridge without a name never runs one. A terminal can only disconnect an agent or, once you allow it in the app, start a vault's rules over [T-3] [T-41].
- In 1.1.0 an agent sees up to 5 items at a time for text or site searches and up to 25 for a search by project alone. Both count the remaining matches. An overview lists projects and up to 25 other items [T-55].
- An agent can ask you to save a value. keypaste leaves the value out of the reply. A command you allow can show it to the agent. A later request follows your settings [T-54].
- An agent may hand over a value it holds, such as a key it just created, for you to save. 1.1.0: the card says which key it is for and that the agent sent it. keypaste refuses if saving is Never or, for a replacement, if replacing is Never. For a key without a value, it asks unless you chose Without asking or Always allow. Every replacement needs your answer. The old value stays in the item's history within the vault's [limits on size and number of versions](docs/desktop.md#restore-an-earlier-version). The field is marked as supplied by that agent, which Details shows with a reminder to rotate it until the value changes, the log names the origin and never the value, and the agent gets no value back (1.0.1) [T-54] [T-79].
- A variable two items in a stage hold with different values is yours to pick: an agent's run that needs it waits on keypaste's prompt. 1.1.0: Allow once settles that one run, Always allow keeps the pick for that agent until you remove it, and a pick you make in Projects settles every run. Equal values resolve silently and an agent never picks (1.0.1) [T-13].
- An agent may ask for a value by what it is for, a project's variable or an item's field. One the vault holds is asked for as a request for that field is. One it doesn't hold you type in keypaste's own prompt, and the agent isn't shown it: a save and another stage's value are asked every time, never under a grant or a rule. A value you typed is afterwards decided as any other key is. A production value is never offered to another stage, nor another stage's to production. A refusal ends that one request and holds the agent's next one for a missing value back for a minute. Each request, answer, save and link the app answers is logged before the reply, naming where the value came from and never the value (1.0.1) [T-54] [T-77] [T-78].
- An agent may ask you to move an item it sees whole to Trash or mark it expired, and to delete for good only an item it created through an approved save. Each asks unless your rules say Without asking or Never for it; marking an item expired asks every time. It may add or remove the item's `needs-update` tag without asking. A Never on changing items refuses both of these too, and no Always allow covers a change. Each change's line is written before the vault is saved, and a change whose line can't be written isn't made (1.0.0) [T-57].
- Every answered request is logged before the reply, and a release that can't be logged is refused (v0.3.0) [T-6]. In 1.1.0, the app records a cancellation while an agent waits for an unlock. The bridge records it if the app fails to answer or confirms it could not write the line. If the app confirms a write in progress but the bridge gets no final answer, the bridge denies the request without claiming a record [T-6] [T-81].
- Titles and reasons are sanitized, and the reason is shown as the agent's (v0.3.0) [T-1] [T-2].
- The app shows one approval prompt at a time across all vaults. A refusal holds the next request from that source for 60 seconds [T-11]. In 1.1.0 the app accepts up to twelve requests from agents, terminals and browsers, at most three from each source. It tells the rest it's busy. Each card gets 45 seconds from its first appearance. It starts with no button selected. Return and Space give no answer until you click or Tab to a button. The window title names no vault, item or agent [T-2] [T-43].
- In 1.1.0 a card you've started answering stays open while you finish. So does a card asking for a value if no other request is waiting. The agent still hears that you haven't answered. A cancelled agent request closes its card. An expired browser or terminal card stays until you dismiss it or lock. Waiting for you lists unanswered agent requests without their values. You can reopen one for up to an hour from its first request. Locking ends the wait [T-11].
- An agent's request to a locked vault waits up to 45 seconds for you to unlock it. In 1.1.0 keypaste shows its unlock card near the menu bar or tray icon. It uses the main window if you're already working there or the vault needs a YubiKey or a key file you must choose. The card accepts a master password only inside keypaste, with the keyboard in its field, after a second with nothing typed. For an agent's request, Touch ID and Windows Hello wait for you to press them [T-7] [T-81].
- With keypaste closed, a request starts the app installed beside the `keypaste` that asked, never one found on `PATH` (1.0.2). In 1.1.0 the main window stays hidden when the unlock card opens. Starting the app opens no vault by itself. After an uninstall nothing is started until you open keypaste yourself, and a copy started during one writes nothing [T-39] [T-81].
- 1.1.0: Help › Uninstall keypaste…, and `keypaste uninstall` once you answer it, also remove keypaste itself and what keypaste wrote in its own folder, where the way it was installed allows it. Vaults, their backups, key files and any file keypaste doesn't know stay, wherever they are, and nothing is reached through a link. A name counts as keypaste's only in the case keypaste writes it, and in a folder you named, a file under the sign-in's name goes only if it reads as keypaste's sign-in [T-24].
- The bridge holds no vault and makes no network request (v0.3.0) [T-9]. 1.0.2: starting the app for a request is a local program start, with no secret in it.
- The local pipe admits only the current user (v0.3.0) [T-10].
- Each vault has one approver; CLI edits go to it and wait for you (1.0.0) [T-29] [T-43]. 1.1.0: each command asks you once, and the terminal learns whether what it names exists only if you allow it [T-43].
- Agent rules hold only while sealed, each vault's apart under its own key; otherwise every value is asked (1.0.0) [T-15].
- A tool Connect sets up reaches the local account's vaults, as the bridge reads them at each start, through one bridge that asks each vault's own approver (1.0.0). 1.1.0: it gets nothing in one until you connect it there [T-4] [T-63].

**Limits**

- An agent's name is its own claim and unauthenticated, so whoever starts a bridge gets what an Allow gives, even under another agent's name. The prompt and the log name the agent as it names itself, which keypaste can't check [T-3] [T-14] [T-36].
- A rule covers the vault's current contents, so a new field or tag changes what an Allow releases [T-13].
- Nobody reads the reason behind an unasked release, and timing reveals what is released without asking [T-12] [T-17].
- Update every computer that uses the vault before upgrading it. Versions through 1.0.2 apply their earlier rules to private keys, passkeys and one-time code setup keys. If an older version saves changes, 1.1.0 converts those fields again at the next unlock [T-8] [T-86].
- A field keypaste takes for plain text can show a secret on screen. Check the type and correct it if needed. Reading it asks by default. A project key marked not secret keeps that setting when its value changes. Agents can read it without asking unless a stricter rule applies [T-13].
- A run's command is the runner's claim, and a run can leak values its scrubber misses [T-30] [T-35].
- A CLI command that opens the vault itself writes no log line: `get`, `show --reveal` and `project export --reveal`. It is the person's own act and a known limit until logging ships [T-30].
- A token bundle made before 1.0.1 still can't be revoked, and opens with its token in 1.0.0's CLI; rotate its values [T-32].
- There is no prompt limit across items [T-11].
- Nothing recalls a client's copies or revokes a credential at its issuer [T-12].

### Browser fill (1.0.0)

- keypaste answers only its own extension's three builds, under its own host name, and never writes KeePassXC's [T-48] [T-49] [T-60].
- A browser pairs only once you confirm, in keypaste, the code its extension shows. One pairing request is asked at a time, and a refusal holds the next back for a minute up to an hour [T-48].
- One pairing per browser serves every vault unlocked on this computer. keypaste keeps only a hash of the extension's key, and the pairing counts only while an unlocked vault's seal holds it [T-50].
- Loading a page requests no login names or passwords. Click in a login field to see keypaste's list of matches from unlocked vaults, without passwords. Focus alone leaves the list closed. You can also choose a login in the toolbar popup [T-59].
- The field icon, fill shortcut or **Fill login** in the browser menu can pick the sole match from keypaste's list without displaying it. The extension must recognise the field. There must be no warning or frame from another site. All vaults must stay unlocked throughout the request. The [log](docs/audit-log.md#what-a-line-holds) records both a visible choice and a direct fill as `picked` [T-59].
- The extension fills only the fields the page shows. A username field alone gets no password. The icon, shortcut or matching browser menu command can [continue a sign-in](docs/browser-fill.md#5-a-sign-in-split-across-pages) within two minutes of each fill. Each part fills once. keypaste checks the pairing, item, site, scheme, time and parts left [T-59].
- A list choice, a fill from the field icon or an answer on the save bar needs a genuine press. The control must stay in view and still for half a second. Chromium also checks for anything drawn over it [T-59] [T-68].
- A login normally matches its host and subdomains within one registrable domain, with the same scheme and port. Other addresses in `KP2A_URL` fields and, since 1.0.1, KeePassDX's numbered `URL_` fields count too. Android package names do not. Matching can extend to the whole domain or to sites that share a sign-in [T-58] [T-70]. The extension warns about `http` pages, single-label hosts and forms posting to another site [T-58].
- keypaste leaves out items hidden from browser fill in KeePassXC, including by a parent group. It also honours Strongbox's exclusion from AutoFill (1.0.1) [T-58].
- The extension gets the page and frame addresses from the browser. An HTTPS frame on the same site gets its own matching logins. A frame from another site needs HTTPS on both sites and a sign-in relationship keypaste knows or you approve. Only a matching login can prompt that question. Settings › Browser lists those approvals and lets you remove them. Each needs a log entry. The extension refuses sandboxed frames [T-80].
- keypaste logs each fill with the page's origin before it leaves. A login fill gives the item's title and ID and the username, password or both. If the username isn't an email, an email-only field can get the login's one email address in its place. A code field gets only the current code. The setup key stays in keypaste [T-59] [T-60].
- The generator uses the site's rules. You can try lengths, character sets or a passphrase. Only Apply or Copy adds the value to generator history and records the action. Applying a password on a sign-up form can create a draft login [T-70] [T-71].
- After a new save or a fill the page didn't take, the extension can open the login in keypaste. It must match the site. keypaste shows at most one every three seconds. The reply carries no login details. A refusal can include a reason. The browser keeps the keyboard until you click in keypaste [T-59].
- Password updates always ask. If several logins match, you choose in keypaste's window. Both the app and extension check usernames and passwords for references, placeholders and characters the vault can't store. Each write needs a log entry with the page's origin. Undoing an update needs the old password in the item's [history](docs/desktop.md#restore-an-earlier-version) [T-68].
- A new login can save automatically after the page confirms success. You can turn this off. A missing username, a possible match in an open vault or a conflicting draft still needs your answer. An automatic save counts toward the limits on saves and is logged as `saved-unasked` [T-68].
- **Never save on this site** stops offers and automatic saves across paired browsers on this computer. keypaste keeps the list in the clear outside the vault and the activity log. While a vault is unlocked, a paired browser can read it and add sites. Remove sites in Settings › Browser [T-24] [T-68].
- A paired browser's request can wait up to 45 seconds for an unlock. Use keypaste's card or window. Touch ID or Windows Hello can ask at once. Only the waiting request resumes. Unlocking to see a list gives no password. Opening or unlocking keypaste from a save offer can finish a new save after the extension checks for matches again [T-69].
- If keypaste is closed, a paired browser's unlock request starts the app installed beside the relay. Before pairing, **Open keypaste** on the setup page or in the toolbar popup can start it too. The reply says only yes or no. Pairing still needs matching codes [T-81].
- Since 1.0.1 the library of sites that share one sign-in and of sites' password rules is Apple's password-manager-resources (MIT), pinned, reviewed before each update ships and bundled with keypaste, never fetched while it runs [T-70].
- Checked in real Chrome, Edge, Brave, Firefox and LibreWolf on Windows, macOS and Linux with keypaste's test build (8.3a3).

**Limits**

- keypaste relies on the paired extension to identify the site and report the fill you requested. It can see which matching logins may have a code. Pair only when you started it and the codes match [T-48] [T-50] [T-59].
- A page with a code field can learn whether you may have a code for its site. When no open vault has one, the icon can also reveal whether a vault is locked. The check returns no names or values. It leaves no log entry. keypaste answers at most 60 such checks per pairing in 10 minutes, counted until it quits [T-59].
- A filled password belongs to the page and the extension, whose scripts or updates can send it anywhere [T-60].
- A page you fill gets the login. Whoever controls a subdomain of an item's site can have its login listed there [T-58] [T-59].
- For two minutes after a fill, another matching page on the same site can receive the next part at your request. The extension limits this to the same tab and forgets it when the tab closes or leaves the site. keypaste can't check the tab [T-59].
- The page around a trusted sign-in frame, or one keypaste knows, can draw over the frame, and a trust covers every page of both hosts [T-80].
- A wider match lists the login across the registrable domain. A shared sign-in lists it on every site the library groups together. A site that changes hands or is compromised gets the login you fill there [T-58] [T-70].
- A page can imitate the save bar. keypaste relies on the extension to report your answer, the form's contents, the automatic saving setting and whether sign-in succeeded. A submitted password can wait in memory for two minutes even if keypaste locks. Undo needs an unchanged login [T-60] [T-68].
- A paired browser can bring up the unlock card. After you press Unlock, the extension helps keep typing out of the page. On Windows the card can take the keyboard. Wait for the password box in keypaste to have the keyboard before you type [T-69].

### What unlocks a vault

- A master password. 1.0.0: also a key file, with or without a password, in every KeePass form; keypaste never creates a key file that is any file at all [T-27] [T-28].
- 1.0.0: a YubiKey slot in the desktop app [T-37], and Windows Hello on Windows or Touch ID on a Mac after a lock [T-44]. 1.0.2: uninstalling keypaste deletes its Windows Hello key and any Touch ID keys a crash left [T-44]. 1.1.0: Touch ID and Windows Hello are off for each vault on each computer until you turn them on, and a setting keypaste can't read is off [T-44]. Where one is on and asks after the master password, to be kept for after the next lock, the vault stays locked to its window, agents, terminals and browsers until you answer, then opens once for all of them, whatever the answer [T-44].
- New vaults are KDBX4 with Argon2d at 2 iterations, 64 MiB and parallelism 2, pinned in `src/Keypaste.Core/KdbxFormat.cs` rather than taken from KeePassLib's defaults. keypaste writes no cryptography of its own and reaches the format only through `src/Keypaste.Core/Internal/`.
- 1.1.0: a vault an earlier keypaste used is upgraded once to the current format version, after you agree in the app or a terminal, or unasked where no one can be asked or no keypaste saved it before; the save that upgrades it first keeps a copy of the file as it was, `<vault>.kdbx.backups/<vault>.<time>.kept.kdbx`, for four weeks. A command that can't write the vault refuses rather than open it unconverted, except that one that only reads opens a vault marked read-only with the upgrade made in memory [T-90]. A vault with a newer format version than the build's is refused.
- 1.0.0: unlocking warns, and still opens the vault, when the file has a lower save count than the copy this computer's keypaste last opened or saved, as putting an older copy back leaves it. keypaste's own restore doesn't warn [T-26].
- 1.1.0: the website icons keypaste saves between unlocks are encrypted with AES-256-GCM under a random key kept in the vault, so without the open vault the file names no website [T-24].
- 1.1.0: a vault whose file is marked read-only is never replaced, by the app, a lock, the command line, an agent, a browser or a restore, though replacing a file needs only its folder's permission. That covers a file no account may write, Finder's Locked box, Windows' read-only attribute, a file made immutable on Linux or macOS, and a folder or disk that can't be written; keypaste reads the mark just before it replaces the file, so running as an administrator or root doesn't get past it. Such a vault opens to read, and values are released from it under the same rules: whatever opening it would have converted and saved, such as the type of a field another program added, is worked out in memory instead, so its answers are the ones the same file gives when it can be saved [T-90].

**Limits**

- A copy whose count isn't lower, a vault keypaste hasn't saved yet, a first open on a computer and a deleted home record go unnoticed [T-26].
- While a vault is read-only, an Always allow kept as a rule can't be taken away or tightened, nor a folder's allow or a browser's pairing, since each change is counted in the vault: it goes on releasing until the vault locks, and again after the next unlock. Disconnect the tool or lock the vault to stop it, and make the file writable to take it away. An Always allow held only until the lock can still be ended (1.1.0) [T-90].
- A read-only mark keeps keypaste from the file, not any other program, and a mark put on in the instant between keypaste's last look and the replacement is too late. A file you may not write but another account may, as in a shared folder, is saved as before where the folder allows it (1.1.0) [T-90].
- A copied vault can be guessed offline without limit [T-20].
- After a password or key file change, older copies and backups still open with the old credentials; delete them.
- A lost key file or YubiKey can't be recovered [T-27] [T-37].
- Whoever passes Windows Hello as you, PIN included, whose fingerprint is enrolled in Touch ID, or who knows your Mac's login password can reopen the vault while the app runs [T-44].

### The desktop app (1.0.0)

- Secret fields show automation only their length, and a secret being edited only its field's name [T-22]. The 1.1.0 editor keeps only the positions of a selection. It publishes no selected text and keeps no undo history. Copy in a protected editor is limited to a visible password or Secret field in a saved item’s Edit and always takes its whole current value [T-22]. 1.0.1: a value shows only by its eye, one at a time, until you hide it, leave its item, the window loses focus or the vault locks [T-25]. 1.1.0: a revealed value is also hidden once Settings' Hide a revealed value after passes, a minute by default and at most five [T-25]. A click on a value selects it. An empty editable field asks before entering Edit. Edit, ⌘E or Return opens every field of the item and shows its secret values while you change them, since they are your own; the window losing focus, a menu, minimizing or hiding the window, or Hide a revealed value after with no key or click in the edit, masks them and leaves the edit open, Save or Cancel masks them again, a lock drops the edit, zeroing the secret values you typed and discarding the rest, and only Save stores the edited fields. Explicit Copy can send a visible password draft to the clearing clipboard [T-22]. On Windows 10 version 2004 and later, Hide keypaste from screen capture asks Windows to exclude each keypaste window from supported screenshots, recordings and screen sharing [T-25].
- 1.1.0: Every value of a project is hidden, and protected in the vault file, unless you mark its key 'not secret' in the app; nothing in keypaste marks a key by itself. [T-13]
- 1.0.1: a field you add starts Secret, protected in the file, until it has a name; then it starts Secret when its name contains, in any case, key, token, secret, pass, pwd, pin, cvv, seed, mnemonic, passphrase, auth, credential, private, cert or otp, unless it is one of the template fields keypaste knows hold no secret, and Text otherwise. A Text field is stored unprotected and shown in the clear; type any field that holds a secret as Secret. A field keypaste did not type, such as one KeePassXC added or re-added, shows masked unless keypaste's templates write it for a value that is not secret [T-25]. 1.1.0: a field without a type is given one keypaste guesses from its name, value and protected flag, safe-first: a protected or secret-looking value is never guessed a type shown in the clear, and the guess stays marked until you confirm it. In a field you add, a value typed masked stays masked and protected whatever you name the field, until you choose a type that shows it. Secret, Certificate and Private key start hidden. An item's notes and a field you made a Note are readable on screen until you hide them with Starts hidden in Type and rules, a password or key kept in one included, and agents are asked for a Note either way; nothing else hides one, not another app's protection of it, nor 1.0.2 having masked it. A field keypaste only guessed is a Note, such as several lines another program added, starts hidden, and the app's search doesn't read it, until you choose Note for it; one whose name keypaste knows holds no secret is shown. A one-time code shows its current code and hides its setup key. A Private key shows only its kind and fingerprint, with no Copy or Reveal, and a Certificate's Save a copy writes only its certificates, never a private key pasted with them. A type change in the app that gives agents more, a looser type chosen in Type and rules or at Save included, takes effect only after a sheet naming what it allows [T-25] [T-86].
- The vault keeps the 100 most recent values you choose to apply or copy from the app or browser generator, unless you delete them. The item list, search, agents and browser fill omit this history [T-71].
- Protected copies clear after 15 seconds by default. In 1.1.0 Settings offers 10, 15, 30 or 60 seconds. `keypaste get` has its own `--timeout`. Both ask the system whether their copy is still there without reading the clipboard. They leave a later copy alone and clear when the system can't tell. If clearing fails, `get` says so and exits 2 [T-19].
- 1.0.1: your own copy of an item's value is counted in the file, as the item's KeePass last access time and usage count, which an agent's release or a browser fill never moves. Only a copy after the item's last change counts. It is written with the next save, or by one save at lock or quit, never a save per copy; a lock with uses pending refuses requests and hides values at once, and drops the key once that save has read its file back, or after at most 10 seconds when an unlock or a quit goes on without it [T-72].
- Several vaults can be open at once, each with its own claim and pipe. The idle lock, `Ctrl/Cmd+L`, Lock in the menu bar or tray and quitting lock them all; in 1.1.0, so do the computer going to sleep and its screen locking, each a setting on by default, where the system tells keypaste; a Linux desktop may not report its screen lock, and keypaste can't tell. A vault being unlocked as a lock arrives stays locked, its key in memory until that unlock ends; one waiting only for Touch ID or Windows Hello after its password has its key wiped at once [T-44]. Every lock, `keypaste lock` included, refuses the window, agents, terminals and browsers at once; only the save already under way may finish, even one waiting for another vault's save, on a copy nothing else can read, before the key is dropped, after 10 seconds at most. A change of the same vault still waiting for its turn is not saved, and keypaste names it to you at that vault's next unlock and tells the program that asked. Closing the window into the menu bar or tray locks none: they stay unlocked and keep answering agents until one of those, or `keypaste lock` [T-23] [T-29].
- The idle lock comes after 30 minutes by default, and at most 8 hours [T-23].
- 1.0.1: a lock, or a merge of another program's save, refuses new reads of the open vault at once and closes it when the reads already under way finish, after at most one second [T-23].
- The search shortcut, ⌃⌘K or Alt+Shift+K until changed, is registered through the system's own hot key or key grab, which hands keypaste that chord alone and reads no other key. It only brings forward the window with its search, the unlock screen or a waiting prompt, which comes with nothing focused and disarmed. The search names items by title, username and folder or vault, and by the field or attachment it was found by. It reads the names of an item's fields and attachments and the values its page shows unmasked, and never a value that starts hidden, so finding an item never confirms one. A field the file protects starts hidden, whatever its type, except a note, an item's own or a field the person made a Note: a search reads it unless the person hid it, and if another app replaces its text, the new text shows and is found too. A result names the field and never its value. The terminal's `ls` searches names, usernames, tags and web addresses (`ShownSearchTests`). An agent's search can show a username only where the agent may read it without asking [T-55]. The app copies only at the person's key through the same clearing copy, and a lock ends it; the window keeps its fixed title. Recent searches are kept in memory for the vault they ran in, only when the search found an item, never written to a file, and any lock forgets them (1.1.0) [T-7] [T-11] [T-19].
- Notifications carry fixed words only [T-51].
- Crash reports are on by default in 1.1.0. Turn them off in Settings › About › Diagnostics › Send crash reports. Reports contain no value, entry or vault name or file path. The CLI and bridge send none [T-9].
- Where the app manages its own updates, it checks dl.keypaste.com 10 seconds after opening and daily. The check sends only the running version. The app downloads an update it finds. Settings › About › Check for updates automatically turns this off. The bridge never checks. The CLI checks only when you run `keypaste update` [T-67]. In 1.1.0 the app also asks icons.notinferred.com for website icons by registered domain and saves them for later. Settings › General › Offline mode stops every internet request, including one in progress and ones you ask for. [What keypaste sends](docs/network.md) lists each request, what starts it and what stops it [T-9]. A vault or key file path that is a web address is refused.
- An update installs when you choose Update now, or when you quit keypaste 48 hours after it found the update, while Settings › About › Install updates automatically is on, off by default in 1.1.0; never a version older than or the same as the running one, and never a prerelease to a release. It comes only from dl.keypaste.com, must match the release's published SHA-256, and on macOS must be notarized and signed with the running app's Developer ID team, on Windows signed by the running program's publisher. A failed check or an interrupted download changes nothing, and updating never needs the vault [T-67].
- Each save keeps the last five copies in `<vault>.backups`, plus the newest of each of the last seven days and four weeks, restorable from the unlock screen [T-26]. The app takes its copy at the first save after each unlock, unless a whole one was taken in the last 15 minutes, so the saves of an editing stretch, one per Save (1.1.0), never push the earlier copies out. Deleting moves an item to Trash; v0.3.0 deletes permanently.
- A save is refused, and replaces nothing, when the new file drops an item without recording a deletion or differs from the open vault, a hardware-key vault's included. The backup and the new file are flushed to the drive (on macOS with `F_FULLFSYNC`) before the rename that puts the file in place, and the save says so when the system won't flush the vault's folder after the rename.

**Limits**

- Screen capture and onlookers can read a revealed value [T-25]. 1.1.0: notes nobody hid are on screen whenever their item is open, with any password or key written in them [T-25]. 1.1.0: Edit can expose every secret of one item at once, and a `.env` pasted into a new field every value in it. A capture can still include the window if Windows refuses exclusion or the capture method ignores it. The setting is unavailable on macOS, Linux and Windows before Windows 10 version 2004 [T-25].
- A closed window is not a locked vault: until a lock, anyone at the computer can open the window again from the Dock, the menu bar or the tray [T-23].
- Clipboard managers can ignore keypaste's markers [T-19].
- `recent.toml` shows where vaults and key files are [T-24].
- For an AppImage, the updater checks the checksum from the same source as the download. For a `.deb` or `.rpm` from keypaste's repository, the system checks the package against signed repository metadata (1.0.2) [T-67].
- An earlier master password and write access to the directory roll the vault back [T-26]; keep backups off the disk too.

### Memory

**Limits**

- There is no in-memory secrecy. Immutable strings, swap, dumps and any process running as you can expose values, resolving a request reads passwords into memory, and keypaste can't defend a compromised local account [T-18].
- v0.3.0 keeps an approved value for its `--max-ttl`; 1.0.0 keeps none [T-18].

### Plaintext and file limits

- An agent's run passes values only in the child's environment and writes no environment file, which `verify-approval-e2e.sh` checks (1.0.0) [T-30].
- 1.1.0: a File variable reaches a run as a path to content keypaste serves from its memory while the run lasts, never the file's content on disk (law 4): on Linux a memfd set to 0400 and sealed, at `/proc/<keypaste's pid>/fd/N`; on macOS a FIFO, mode 0600, in a folder of its own, mode 0700, refilled for each open; on Windows a named pipe with a random name that only the current user may open, from this computer only, and that no other process can already hold. Serving stops and the path goes when the run ends [T-87].

**Limits**

- A command an agent started before a lock, or before the app closed, isn't stopped by either: it runs until it ends or reaches its time limit, 120 seconds unless the agent asked for another and at most 600. It keeps its values until then, and process inspection and logs can expose them.
- 1.1.0: a File variable's path is gone when the run ends, and on macOS and Windows a tool that seeks in its file, needs its size or maps it can't read it; such a tool needs the person's own export, `keypaste get <item> --attachment <name> -o <file>`, which writes it to disk. A served file's memory can be swapped like keypaste's own. A macOS run folder left by a keypaste that was killed holds an empty FIFO and no content, and the next run that serves a file removes it [T-87].
- `project set <project> KEY=value` puts the value in shell history; the command warns (v0.3.0).
- The vault keeps a variable's earlier values in the item's encrypted history within its [history limits](docs/desktop.md#restore-an-earlier-version).
- `project export --reveal`, `--dotenv` before 1.0.1, writes plaintext, owner-only except on Windows, where the file inherits directory permissions (v0.3.0).
- `get --attachment`, `attachment save` in 1.0.0, writes an attachment unencrypted to a file keypaste can't take back (1.0.0).
- Deleting a file doesn't erase storage; rotate credentials that were committed or shared.
- A share link opens for anyone holding it unless it was made with a passphrase, and only a long one, such as a generated one, protects an intercepted link. The terminal makes one unless told not to; the app leaves it to you and starts without one (1.1.0) [T-33].
- A share link opens only in keypaste, which decrypts it on this computer; keypaste.com's page never shows a value, and a link from another host is fetched only once you agree to that host (1.0.0) [T-33].
- A sign-in link confirms only a sign-in this computer asked for (1.0.0) [T-62].
- 1.1.0: a project folder's `.env` that you have keypaste keep up to date holds its values unencrypted, and any program running as you, an agent among them, reads it without asking [T-92].
- Importing a `.env` keeps no copy of the file. One that 1.0.1 or 1.0.2 kept inside the vault's encryption is never shown or restored and is deleted 7 days after its import; backups and synced copies keep it until they roll over [T-64].

### Audit

- The log is hash-chained and appended to. `keypaste log verify --expect <hash>` checks it against an anchor you kept (v0.3.0) [T-5].
- Only the vault's approver rewrites it: lookups older than 30 days fold into one summary line per agent or browser pairing per day, and days past the period you keep it for (a year by default) are removed whole. Every other line keeps its bytes, and a line signed with the vault's key seals the result (1.0.0) [T-5].
- Everything up to the vault's anchor is protected. Each save of the vault keeps the hash of the log's latest line in the vault, and any edit, removal, reordering, signature taken off or cut before that line is caught. A save moves the anchor only while the log still reaches the last one with its chain intact. The app checks at unlock and says so in a notice; after a failed check the anchor stays until you choose Keep this log in Activity or run `keypaste log verify --checkpoints --accept`, which also checks it without the app (1.1.0) [T-5].
- Each line written while the vault it names is unlocked, by the app or a command that unlocked it, carries a signature from that vault's audit key, which Activity and `keypaste log verify --checkpoints` check. A line naming no vault or a locked one, the bridge's own line when the app did not answer, and a line keypaste 1.0.0 writes are unsigned by design, since none of their writers holds the key; so is the first pairing's line on a vault keypaste has never saved, which is written before the save that gives the vault its key (1.0.1); a line that cannot be signed is refused. The owner signs a line at each unlock and lock, so lines written after keypaste stopped without locking are shown as such. A compaction signs only its own vault's lines. 1.0.0's checkpoints still verify (1.1.0) [T-5].
- Each line written for a connection names the program on it, its process id, executable path and code signature state, as advice that refuses nothing (1.0.0) [T-10].
- Item titles are sanitized. A reason is kept as a 200-character excerpt, its length and its hash (v0.3.0) [T-2]. `v0.1.0` records the request argument, which can be an opaque handle.

**Limits**

- Lines written since the vault's last save can be rewritten, stripped of their signatures or cut by anyone who can write the file, and whoever holds the unlocked vault can sign anything [T-5].
- A browser fill's line names the site, as its origin, where each item was filled or refused (1.0.0), and so does each save or update's (1.1.0).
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
