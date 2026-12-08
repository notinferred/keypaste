# Security policy

How to report a problem, which versions are supported, how to verify a download, the laws every keypaste feature keeps, and each guarantee and its limits. [Security features](docs/security-features.md) explains what each feature gives you in plain terms.

## Reporting a vulnerability

- **Where:** Email <security@keypaste.com>. Don't use public issues, discussions or pull requests. GitHub private vulnerability reporting is off.
- **What to include:** The affected version or commit, a description, reproduction steps or a proof of concept, and the expected impact. Any language is welcome, and so are anonymous reports.
- **In scope:** This repository, its build and release pipeline, dependencies on the secret path, and keypaste.com's signup endpoint, because it stores email addresses. The endpoint's source is in the site's own repository.
- **Out of scope:** Static site content and third-party deployments.
- **Dependencies:** Report a dependency's vulnerability both upstream and here, since neither report reaches the other and vendored patches are merged by hand. [KeePassLib's UPSTREAM.md](third_party/KeePassLib/UPSTREAM.md) and [BouncyCastle Twofish's](third_party/KeePassLib/bouncycastle-twofish/UPSTREAM.md) record their provenance and local changes.
- **Priority and credit:** Security reports get the highest priority. Credit in the advisory and changelog is your choice. There is no bug bounty.
- **Disclosure:** Every security-relevant fix is disclosed, and a breach or serious shipped bug gets prompt, full disclosure of the incident, the exposure and the changes ([law 10](#security-laws)).

| Response | Target |
|---|---|
| Acknowledgement | Within 72 hours |
| Initial assessment | Within 7 days |
| Fix or mitigation plan | Communicated when available, with a timeline |
| Coordinated disclosure | Up to 90 days, shortened by agreement or active exploitation |

## Supported versions

The published release is 1.0.1, for the desktop app, the CLI and the MCP bridge. [RELEASE](docs/RELEASE.md) records distribution status.

| Version | Supported | Status |
|---|---|---|
| `main` | Yes | Fixes land here first |
| `1.0.x` | Yes | Current release line |
| `0.3.x` | Yes | Previous release line |
| `0.2.x` | No | Superseded; affected by the defects below |
| `0.1.x` | No | Superseded; affected by the defects below |

- **No long-term support before 1.0:** Fixes go to `main` and the next release.
- **Old downloads keep their defects:** Published archives never change.

**If you installed `v0.1.0`, `v0.2.0` or 1.0.0, replace it with the current release, 1.0.1** ([changelog](CHANGELOG.md#101)). These are the recorded defects of the superseded versions:

| Defect | In | Fixed in |
|---|---|---|
| env export can delete your vault by writing over it | `v0.1.0` | `v0.2.0` |
| env rm and env set can act on the wrong entry when a path is ambiguous | `v0.1.0` | `v0.2.0` |
| get can return the wrong password | `v0.1.0` | `v0.2.0` |
| env pull can delete an edit it never imported | `v0.1.0` | `v0.2.0` |
| moving the clock back can revive an expired approval | `v0.1.0` | `v0.2.0` |
| an approved credential too large to send costs you every other grant | `v0.1.0` | `v0.2.0` |
| listing a large vault costs you every other grant | `v0.1.0` | `v0.2.0` |
| an agent can queue approval prompts | `v0.1.0` | `v0.2.0` |
| entry names can render unescaped | `v0.1.0` | `v0.2.0` |
| saving while another program saves the same vault can undo its change, with no history entry | `v0.1.0`, `v0.2.0` | `v0.3.0` |
| on Windows 11 24H2 and Windows Server 2025, a save can fail when another keypaste or KeePass program is saving at the same time; nothing is lost | `v0.1.0`, `v0.2.0` | `v0.3.0` |
| an agent asking for entry names on a loaded machine can be told to start keypaste agent for a process that is already running; nothing is lost | `v0.2.0` | `v0.3.0` |
| an agent can get a KeePass 2 HOTP seed (`HmacOtp-*` fields), on request or without asking under a custom fields Allow; reset that token at its issuer | `v1.0.0` | `v1.0.1` |

## Verifying a release

Each version's downloads at `https://dl.keypaste.com/v<version>/` include:

- `SHA256SUMS`, a `.sha256` file per asset, and the corresponding source.
- From `v0.3.0`, a manifest, `keypaste-<version>-manifest.json`, and an attestation bundle, `keypaste-<version>-provenance.sigstore.jsonl`. `v0.2.0` and earlier have neither.
- In a version that publishes the desktop packages, a second manifest and bundle, `keypaste-app-<version>-manifest.json` and `keypaste-app-<version>-provenance.sigstore.jsonl`.

How releases are signed and tested:

- **Up to `v0.3.0`:** The binaries are unsigned and un-notarized, so Gatekeeper and SmartScreen may warn. [Install](docs/install.md) shows the macOS quarantine workaround, and its install blocks keep quarantine in place.
- **From 1.0.0:** The Windows programs and MSI are signed with keypaste's Authenticode identity, and the macOS code is signed with its Developer ID and notarized, with the disk image's ticket stapled. Linux binaries stay unsigned. SmartScreen may still warn while the identity builds reputation.
- **Release tests:** `release.yml` tests the NativeAOT binaries it uploads, including KeePassXC compatibility in both directions.
- **Release gate:** A tag is published only once the tag's own `ci.yml` run is green, including the real AI tools and the signed desktop packages it publishes; only advisory jobs and the jobs a tag's run skips by design are excepted. That run tests an ordinary build of the same commit.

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

- **Other assets:** Substitute any other asset name. An MSI or AppImage is checked the same way against the app's bundle, and the signer workflow is still `release.yml`, which attests what it publishes rather than what compiled it.
- **What fails:** A changed byte, another repository or another workflow fails the check.
- **Offline:** The command fetches Sigstore's public trust root. Run `gh attestation trusted-root > trusted_root.jsonl` on a connected machine, then add `--custom-trusted-root trusted_root.jsonl`.
- **Without `--bundle`:** `gh` fetches the attestation from GitHub and needs `gh auth login`.
- **A whole release:** [verify-provenance.sh](scripts/verify-provenance.sh) `<version>` downloads it and checks the manifest and every asset; `--component app` does the same for the desktop packages.
- **What it proves:** An attestation shows which repository, workflow, tag and commit produced the bytes. It doesn't show that the source is safe, that the build is reproducible (it isn't) or that the release workflow was uncompromised [T-21].
- **Running only code you have read:** [Build from source](docs/install.md#building-from-source). Dependencies are pinned by content hash in `packages.lock.json`.

## Security laws

These laws stand above every other rule of keypaste's and change only by the founder's dated re-ratification.

1. The vault master key never leaves the local process, including through telemetry or an encrypted server backup. There are no exceptions.
2. Agents never get the vault. Each release contains one credential with one scope, or a linked set the person approves whole in one prompt, following explicit human approval or a pre-approved policy the human wrote, of which a category's Allow the human confirmed on this computer is one. A set is never released by a rule alone. Default is deny.
   - **Browsers:** A browser gets one login at a time, and only at the person's pick in keypaste's own in-page list, drawn apart from the page, which lists names and no password, and that pick is their answer; a login's one-time code fills the same way. Unreleased: of that login, a browser gets only the parts its page shows; the parts left, its password or its current one-time code but never the code's seed, may follow once each on the person's next click on keypaste's key icon, or press of its fill shortcut, within two minutes on the same site, which keypaste checks, and in the same tab, which only the extension can check; and a sign-in frame from another site is offered only its own site's logins, and only when keypaste knows it as that page's sign-in frame or the person trusted it in keypaste. A browser may also ask keypaste to generate a password at the person's click, and to save a new login or update a login's password, which keypaste makes only on the person's answer in the extension's bar in the page or in keypaste's own window; a generated password the person fills is kept as a draft login until they save it or cancel.
   - **Values typed for an agent:** A value the person types for an agent is never shown to it: it goes only into one command the person approves in its own prompt, or into the vault, and once saved, that agent is asked about every time it asks for it.
3. Every agent request for a value, a command, a save or a change to an item, and every login or one-time code released to a browser and every login saved or updated from one, with the page's origin, is recorded as its own line in a local, human-readable log before keypaste answers, recording who or what asked for which item, when, and whether it was granted or denied; nothing rewrites a line.
   - **Lookups:** An agent's or a browser's lookups of names, a listing or a search, keep their own lines for 30 days and are then folded into one sealed summary line per agent or browser pairing per day.
   - **Retention:** The person sets how long the log is kept, one year by default; older lines are removed only as whole days, behind a sealed line recording what was removed.
4. Keypaste never writes secrets to disk unencrypted, except a key file the person asks keypaste to create, an attachment the person asks it to save and a file the person explicitly asks to export, such as `project export --reveal` (Unreleased; `--dotenv` before it), each written once where they choose. Injection uses process environment memory only.
5. For the app, the CLI, the MCP bridge and the browser extension: analytics and telemetry never include secret content or entry names. Only opt-in anonymous usage counts are permitted, and the desktop app's crash reports once the person turns them on in Settings, a yes of its own apart from accepting the terms of use, until they turn them off; a report holds no exception message, secret content, entry or vault name, file path or value. keypaste.com's visit counting is described in [PRIVACY](PRIVACY.md#the-website) (founder, 2026-11-28).
6. Use the KDBX4 specification (Argon2; AES-256, ChaCha20 or Twofish, the ciphers KeePassXC writes) through mature audited libraries. Never write custom cryptography or modify the format.
7. Fail closed: every error path in the bridge denies access.
8. The code is open source under AGPL-3.0 and stays open: the desktop app, the CLI, the bridge, the browser relay, the browser extension, which keeps the GPL-3.0 of the KeePassXC-Browser it is forked from, and all code that encrypts or handles vault data. keypaste's hosted services and separately sold add-ons may be closed. Auditable code establishes trust in an unknown founder.
9. Dependencies are minimized and pinned. Every new dependency on the secret path is justified in one line beside the package in `Directory.Packages.props`.
10. Provide a security policy, a private vulnerability-reporting contact and honest responses. Disclose breaches and serious shipped bugs promptly and fully.
11. The bridge and the browser relay never open a vault; each forwards requests to the process holding it.
12. A save never replaces a vault without keeping a backup and reading the new file back successfully.
13. The trust boundary is the person's OS account: other processes running as the same user are outside keypaste's protection, as [THREATS](THREATS.md#assumptions-and-scope) says.
14. Every release opens every earlier release's vaults, and KeePassXC 2.7 or later opens what keypaste writes.

## Guarantees and limits

What keypaste holds to under the [laws](#security-laws), and what it can't prevent. [THREATS](THREATS.md) has each one's detail and tests. A mark says from which version a line holds:

- **v0.3.0:** what the published CLI and bridge `v0.3.0` do, which later versions keep.
- **1.0.0:** what the published 1.0.0 added, which includes the whole desktop app.
- **Unreleased:** what is in the source on `main` after 1.0.0, headed for the next release.
- **No mark:** from `v0.3.0` on, or, under a heading with a mark, from that heading's version on.

### Agent access

- **What releases a value:** A value is released only on your answer, an Always allow you gave, or a rule you set: per-category Ask, Allow or Block, Ask by default, with each Allow confirmed in the app (1.0.0), or a `policy.toml` rule (v0.3.0) [T-12] [T-15].
- **Agent rules** hold only while sealed, each vault's apart under its own key; otherwise every value is asked (1.0.0) [T-15].
- **One approval, one value:** One approval releases one field (v0.3.0), or one field or attachment (1.0.0).
- **A linked set** of up to four fields is allowed together, asked every time, and logged one line per field (1.0.0) [T-56].
- **Always allow** (Unreleased) [T-3] [T-14] [T-73]:
  - An Always allow releases that field to that agent unasked only until the vault locks, by default: it is held in memory only, never on disk, and ends at that vault's lock, at quit and at any change to that agent's rules, never by a clock.
  - Agents › Every agent can make a new one last until you remove it, and one kept before keeps lasting until removed.
  - It is offered only to a bridge with a name (`--client-label`) and never for a protected item, a protected stage, a linked set or a run; a Block still wins, and each release under it and each end is logged.
  - The setting is kept in the vault, for each computer, never in a file another program can write.
  - Any 1.0.0 session (the app or 1.0.0's `keypaste approve`) keeps every Always allow it is given until removed.
- **What agents see unasked:** Agents see an item's title, group, tags and website unasked, and its username unless Every agent hides it (1.0.0) [T-4].
- **`--expose`:** An agent sees only what its bridge's `--expose` reaches (v0.3.0) [T-4]. `setup` no longer takes `--expose`, so a kind of value is kept from agents by Block; a narrower `--expose` an earlier `setup` wrote holds until `setup` is run again (Unreleased) [T-4].
- **A search** names at most 25 items it reaches, with their origins, the usernames Every agent shows and the links among them, never a value (1.0.0) [T-55].
- **Runs:** `keypaste run` from a terminal, while the app has the vault unlocked, and the `run` tool get a whole stage's values for a child process, asked every time and logged by the app. With the vault open in no app, with its standard input piped, or with `--no-session`, `keypaste run` opens the vault itself with the master password, unlogged as in v0.3.0, so a password piped to it is read and never left for the child (1.0.0) [T-30] [T-35].
- **Running commands:** An agent may ask to run commands only while its own page, or else Every agent, turns run on, and a bridge without a name never may; a change from a terminal that would give an agent more, such as a run turned on, a Block made Ask, or an agent removed whose own rules are stricter, holds only once you allow it in the app, and each run is still asked (Unreleased) [T-3] [T-41].
- **Copy as .env** in the app puts a stage's values on the clipboard, all or none, through the countdown that clears it and with the secret markers; a protected stage asks first (1.0.0) [T-19] [T-66].
- **The shell hook** loads a project's stage into an interactive terminal in the project's folder only through the app, after you allow that terminal, and reloads it there unasked only until the vault locks. A protected stage never loads, a terminal an AI agent's markers name gets nothing, and every load is logged before it is released (1.0.0) [T-65]. The hook never parses a folder's `.env.keypaste`: it sends the file's bytes, at most 32 KiB, to the app, which checks them (Unreleased) [T-65].
- **Project files** (Unreleased) [T-31] [T-76]:
  - A folder's `.env.keypaste` is used by `keypaste run` and the shell hook only once its seal, under its project's seal key, holds and you allowed that folder on this computer; before the seal holds nothing in the file but its format version, key ID and project ID is read.
  - A changed or unsealed file is never used as it is: the app shows it against the copy last verified here and seals it only when you choose Seal again, which it offers only when it could show every line whole; `keypaste project use` prints the whole comparison and asks.
  - A file without a project line is never used. A file you name with `run --env-file` runs as you named it.
- **Two values for one variable:** A variable two items in a stage hold with different values is yours to pick: a run that needs it, an agent's, `keypaste run`'s or the shell hook's, waits on keypaste's prompt, and the pick is kept for that stage until you change it in Projects. Equal values resolve silently and an agent never picks (Unreleased) [T-13].
- **Asking for a value by purpose** (Unreleased) [T-54] [T-77] [T-78]:
  - An agent may ask for a value by what it is for, a project's variable or an item's field. One the vault holds is asked for as a request for that field is.
  - One it doesn't hold you type in keypaste's own prompt, and the agent isn't shown it: Use once, offered only through a bridge started with `--allow-run`, puts it into the one command that agent starts next for that project and stage, within 2 minutes, which can use it as it likes, and keeps nothing; a save, a link and another stage's value are asked every time, never under an Always allow; a value you type and save is asked about every time the agent it was typed for asks for it, never released to it under an Always allow or a rule, until you change it; and a protected stage's value is never offered to another stage, nor another stage's to it.
  - A request naming a site the vault holds a login for says so in the prompt.
  - A name you deny is refused without asking, for that agent, for every `keypaste run` or for that terminal, until the vault locks or you choose Let it ask again in Activity.
  - `keypaste run` and the shell hook ask the same prompt for a variable their folder's file names and the stage lacks; with no app, `run` asks in your terminal with hidden input, only when its input is a terminal.
  - Each request, answer, save and link the app answers is logged before the reply, naming where the value came from and never the value.
- **An agent may ask you to save a value** at a place it names, and never receives that value (1.0.0) [T-54].
- **Handing over a value:** An agent may hand over a value it holds, such as a key it just created, for you to save. You see it masked with Reveal and choose where it goes, every time and never under a rule or an Always allow; a replace needs its own confirmation and keeps the old value in the item's history. The field is marked as supplied by that agent, which Details shows with a reminder to rotate it until the value changes, the log names the origin and never the value, and the agent gets no value back (Unreleased) [T-54] [T-79].
- **Changing items:** An agent may ask you to move an item it sees whole to Trash or mark it expired, and to delete for good only an item it created through an approved save. Each is asked every time and made only once you allow it. It may add or remove the item's `needs-update` tag without asking. Each change's line is written before the vault is saved, and a change whose line can't be written isn't made (1.0.0) [T-57].
- **Every answered request is logged before the reply**, and a release that can't be logged is refused (v0.3.0) [T-6].
- **Titles and reasons are sanitized**, and the reason is shown as the agent's (v0.3.0) [T-1] [T-2].
- **Prompt pacing:** One prompt at a time across every vault open in the app (1.0.0). A prompt expires after 45 seconds, and a refusal holds the next for 60 seconds (v0.3.0) [T-11].
- **No agent request can make a password prompt appear** (v0.3.0) [T-7].
- **The bridge** holds no vault and makes no network request (v0.3.0) [T-9].
- **The local pipe** admits only the current user (v0.3.0) [T-10].
- **Each vault has one approver**; CLI edits go to it and wait for you (1.0.0) [T-29] [T-43].
- **Connect:** A tool Connect sets up reaches the vaults chosen for it: All vaults, the local account's as the bridge reads them at each start, by default, or only those ticked, through one bridge that asks each vault's own approver (1.0.0) [T-4] [T-63].

**Limits**

- **Agent names** are unauthenticated, so whoever starts a bridge gets what an Allow gives, even under another agent's name. The prompt names the agent as it names itself, which keypaste can't check [T-3] [T-14] [T-36].
- **Rules follow the vault:** A rule covers the vault's current contents, so a new field or tag changes what an Allow releases [T-13].
- **Unasked releases:** Nobody reads the reason behind an unasked release, and timing reveals which categories are Allow [T-12] [T-17].
- **Runs:** A run's command is the runner's claim, and a run can leak values its scrubber misses [T-30] [T-35].
- **A token bundle made before 1.0.1** still can't be revoked, and opens with its token in 1.0.0's CLI; rotate its values [T-32].
- **There is no prompt limit** across items [T-11].
- **Released copies:** Nothing recalls a client's copies or revokes a credential at its issuer [T-12].

### Browser fill (1.0.0)

- **Own extension only:** keypaste answers only its own extension's three builds, under its own host name, and never writes KeePassXC's [T-48] [T-49] [T-60].
- **Pairing:** A browser pairs only once you confirm, in keypaste, the code its extension shows. One pairing request is asked at a time, and a refusal holds the next back for a minute up to an hour [T-48].
- **One pairing per browser** serves every vault unlocked on this computer. keypaste keeps only a hash of the extension's key, and the pairing counts only while an unlocked vault's seal holds it [T-50].
- **The list:** Nothing is asked of keypaste as a page loads. Clicking keypaste's key icon in a login field lists the page's logins from every open vault by title, with no password. Unreleased: a trusted click in the login field itself opens the same list, and autofocus or a page script's event never does [T-59].
- **A login fills only when you pick it** in that list, at once, and every fill is logged with the page's origin before it leaves keypaste. Unreleased: a login's one-time code fills the same way, and a pick fills only the fields the page shows, so a page with a username field and no password field gets no password [T-59].
- **The part left** (Unreleased) [T-59]: After a fill, the next click on keypaste's key icon, or press of its fill shortcut, within two minutes on a page of the same site fills the part left with no list, once each: the password after the username, and the item's one-time code; after a picked one-time code, the username and password follow the same way. keypaste decides it, not the extension: it checks the pairing, the item, the registrable domain and scheme, the two minutes and the parts left, and logs it as continuing your pick. The extension keeps what may continue for the tab it filled, and forgets it when that tab closes or leaves the site.
- **A pick counts only** from a trusted click or key on a list the page hasn't faded, filtered or covered. The extension takes the site from the browser's tab, never from the page [T-59].
- **Matching:** An item matches a page only on its own host or a subdomain, with the same scheme and port, within one registrable domain, by its website or a further one in a `KP2A_URL` field; unreleased, KeePassDX's `URL_1`, `URL_2` … fields match the same way, and an Android app's package name never does. Unreleased: an item's own switch, off by default, widens it to any page on its registrable domain, and a reviewed library lists sites that share one sign-in [T-58] [T-70]. On an `http` page, a single-label host or a form posting to another site, the list says so before you pick [T-58].
- **Hidden items:** An item KeePassXC hides from browsers, on it or a group above it, is never listed, and a pick of it fills nothing; unreleased, nor is one Strongbox keeps out of AutoFill [T-58].
- **Frames:** The extension refuses a login form in a frame from another origin before keypaste is asked [T-58]. Unreleased: an `https` frame of the page's own site, the same registrable domain and scheme, fills as the page does, with its own logins. A sign-in frame from another site, in an `https` page, is offered only its own site's logins, never the page's, and only when keypaste knows it as that page's sign-in frame or you trusted it in keypaste's own window, which asks only when one of your logins is for the frame's site; Settings › Browser fill lists each trust and removes it. A trust is kept only once its log line is written, as a pairing is. The extension still refuses a sandboxed frame, or a frame of another origin that is not `https`, before keypaste is asked [T-80].
- **What a release carries:** A release carries one item's username, password, title and UUID, and nothing else. Unreleased: of the username and password, only those the page shows; a code fill carries only the item's current one-time code, never its seed [T-60].
- **Generated passwords** (Unreleased) [T-70] [T-71]: A browser may ask keypaste for a generated password, preset by the page's `passwordrules`, `maxlength` and `pattern` and by the library's rules for the site; it stays in the generator's history, and once filled on a sign-up page it is kept as a draft login until you save it or cancel.
- **Saving and updating** (Unreleased) [T-68]: A save or update is made only on your answer in the extension's bar in the page (Save, Not now, Never for this site; Update, Not now). When several logins match, the bar opens keypaste's own window, which lists them by title, username, last change and folder to update one or save a new login. The old password stays in the item's history, Undo follows, proposals are limited in rate, and each write is logged with the page's origin before the vault is saved.
- **Typed passwords** (Unreleased): A password typed into a site's sign-in or sign-up form reaches the extension's background, and leaves it only for keypaste, when the person saves it; sites set to Never are not offered.
- **Unlocking from a browser** (Unreleased) [T-69]: A paired browser's request to a locked vault opens one keypaste unlock centered on the desktop, by master password, Touch ID or Windows Hello, which then finishes that request alone, under the rules above, and hands back to the browser. The master password is never typed into the browser.
- **Shared sign-in library** (Unreleased) [T-70]: The library of sites that share one sign-in and of sites' password rules is Apple's password-manager-resources (MIT), pinned, reviewed before each update ships and bundled with keypaste, never fetched while it runs.
- **Tested browsers:** Checked in real Chrome, Edge, Brave, Firefox and LibreWolf on Windows, macOS and Linux with keypaste's test build (8.3a3).

**Limits**

- **A pairing's key:** Whoever holds a pairing's key can list the login titles of any site it names, and get any login listed there by claiming a pick on that site. Anything that can start keypaste as the browser can put a pairing confirmation in front of you at any time, with a code that differs from your browser's [T-48] [T-50] [T-59].
- **After a fill:** A filled password belongs to the page and the extension, whose scripts or updates can send it anywhere [T-60].
- **Fooled picks and subdomains:** A page that fools you into picking from a list it didn't tamper with, or a compromised page of the site itself, gets the login picked on it. Whoever controls a subdomain of an item's site has its login listed there [T-58] [T-59].
- **The part left** (Unreleased) [T-59]: For two minutes after a fill, any page of the item's site gets the part left with one click on the key icon and no list. That it is the same tab is the extension's word, which keypaste can't check.
- **Sign-in frames** (Unreleased) [T-80]: The page around a trusted sign-in frame, or one keypaste knows, can draw over the frame, and a trust covers every page of both hosts.
- **Widened matches** (Unreleased) [T-58] [T-70]: A widened match lists the login on every page of the registrable domain, and the library on every site it groups with the item's; a site there that is compromised or changes hands gets the login you pick on it.
- **Saving and updating** (Unreleased) [T-68]: A page can draw a lookalike of keypaste's bar but can't save anything without keypaste. A compromised extension, or whoever holds a pairing's key, can claim your answer and save or update a login on a site it names, which history and Undo reverse once noticed. A saved password is whatever the form held when the extension read it.
- **Unlock prompts** (Unreleased) [T-69]: Whoever holds a pairing's key can put keypaste's unlock in front of you, and a page can draw a fake unlock asking for the master password, which keypaste never asks in a page.

### What unlocks a vault

- **Master password and key file:** A master password. 1.0.0: also a key file, with or without a password, in every KeePass form; keypaste never creates a key file that is any file at all [T-27] [T-28].
- **Hardware and quick unlock** (1.0.0): A YubiKey slot in the desktop app [T-37], and Windows Hello on Windows or Touch ID on a Mac after a lock [T-44].
- **Format and settings:** New vaults are KDBX4 with Argon2d at 2 iterations, 64 MiB and parallelism 2, pinned in `src/Keypaste.Core/KdbxFormat.cs` rather than taken from KeePassLib's defaults. keypaste writes no cryptography of its own and reaches the format only through `src/Keypaste.Core/Internal/`.
- **Rollback warning** (1.0.0) [T-26]: Unlocking warns, and still opens the vault, when the file has a lower save count than the copy this computer's keypaste last opened or saved, as putting an older copy back leaves it. keypaste's own restore doesn't warn.

**Limits**

- **Undetected rollbacks:** A copy whose count isn't lower, a vault keypaste hasn't saved yet, a first open on a computer and a deleted home record go unnoticed [T-26].
- **A copied vault can be guessed offline** without limit [T-20].
- **Old credentials:** After a password or key file change, older copies and backups still open with the old credentials; delete them.
- **A lost key file or YubiKey can't be recovered** [T-27] [T-37].
- **Quick unlock:** Whoever passes Windows Hello as you, PIN included, whose fingerprint is enrolled in Touch ID, or who knows your Mac's login password can reopen the vault while the app runs [T-44].

### The desktop app (1.0.0)

- **Secret fields show automation only their length** [T-22].
- **Revealing** (Unreleased) [T-25]: A value shows only by its eye, one at a time, until you hide it, leave its item, the window loses focus or the vault locks.
- **New fields** (Unreleased) [T-25]: A field you add starts Hidden, protected in the file, until it has a name; then it starts Hidden when its name contains, in any case, key, token, secret, pass, pwd, pin, cvv, seed, mnemonic, passphrase, auth, credential, private, cert or otp, unless it is one of the template fields keypaste knows hold no secret, and Text otherwise. A Text field is stored unprotected and shown in the clear; set Hidden on any field that holds a secret. A field keypaste did not type, such as one KeePassXC added or re-added, shows masked unless keypaste's templates write it for a value that is not secret.
- **Generator history** (Unreleased) [T-71]: Every generated password is kept in the vault's generator history as a protected value that the item list, search, agents and browsers never show, until you delete it.
- **Copies clear after 15 seconds** if unchanged, as `keypaste get` does [T-19].
- **Use counts** (Unreleased) [T-72]: Your own copy of an item's value is counted in the file, as the item's KeePass last access time and usage count, which an agent's release or a browser fill never moves. Only a copy after the item's last change counts. It is written with the next save, or by one save at lock or quit, never a save per copy; a lock with uses pending refuses requests and hides values at once, and drops the key once that save has read its file back, or after at most 10 seconds when an unlock or a quit goes on without it.
- **Several vaults** can be open at once, each with its own claim and pipe. The idle lock, `Ctrl/Cmd+L`, Lock in the menu bar or tray and quitting lock them all. Closing the window into the menu bar or tray locks none: they stay unlocked and keep answering agents until one of those, or `keypaste lock` [T-23] [T-29].
- **The idle lock** comes after 30 minutes by default, and at most 8 hours [T-23].
- **Locking mid-read** (Unreleased) [T-23]: A lock, or a merge of another program's save, refuses new reads of the open vault at once and closes it when the reads already under way finish, after at most one second.
- **The search shortcut**, ⌃⌘K or Alt+Shift+K until changed, is registered through the system's own hot key or key grab, which hands keypaste that chord alone and reads no other key. It only brings forward the window with its search, the unlock screen or a waiting prompt, which comes with nothing focused and disarmed. The search names items by title, username and folder or vault, copies only at the person's key through the same clearing copy, and a lock ends it; the window keeps its fixed title. Recent searches are kept in memory for the vault they ran in, only when the search found an item, never written to a file, and any lock forgets them (unreleased) [T-7] [T-11] [T-19].
- **Notifications** carry fixed words only [T-51].
- **Crash reports** are sent only after you agree, hold no value, name or path, and never come from the CLI or bridge [T-9]. [PRIVACY](PRIVACY.md#crash-reports) lists what a report holds.
- **Update check:** The app asks dl.keypaste.com for a new version 10 seconds after it opens and once a day, sending only the running version, until you turn off Settings › General › Check for updates automatically, which is on by default; the CLI and the bridge never ask [T-9] [T-67].
- **Network requests** (Unreleased) [T-9]: [What keypaste sends](docs/network.md) lists every request keypaste can make, what starts it and what stops it; with the update check and crash reports off, keypaste sends nothing unless you ask, and a vault or key file path that is a web address is refused.
- **Installing updates:** An update installs only when you choose Update, never a version older than or the same as the running one, and never a prerelease to a release. It comes only from dl.keypaste.com, must match the release's published SHA-256, and on macOS must be notarized and signed with the running app's Developer ID team, on Windows signed by the running program's publisher. A failed check or an interrupted download changes nothing, and updating never needs the vault [T-67].
- **Backups:** Each save keeps the last five copies in `<vault>.backups`, plus the newest of each of the last seven days and four weeks, restorable from the unlock screen [T-26].
- **Trash:** Deleting moves an item to Trash; v0.3.0 deletes permanently.
- **Safe saves:** A save is refused, and replaces nothing, when the new file drops an item without recording a deletion or differs from the open vault, a hardware-key vault's included. The backup and the new file are flushed to the drive (on macOS with `F_FULLFSYNC`) before the rename that puts the file in place, and the save says so when the system won't flush the vault's folder after the rename.

**Limits**

- **Screen capture and onlookers can read a revealed value** [T-25].
- **A closed window** is not a locked vault: until a lock, anyone at the computer can open the window again from the Dock, the menu bar or the tray [T-23].
- **Clipboard managers** can ignore keypaste's markers [T-19].
- **Recent files:** `recent.toml` shows where vaults and key files are [T-24].
- **Linux updates:** On Linux an update's only check is its checksum, which comes from the same origin as the AppImage [T-67].
- **Rollback:** An earlier master password and write access to the directory roll the vault back [T-26]; keep backups off the disk too.

### Memory

**Limits**

- **There is no in-memory secrecy.** Immutable strings, swap, dumps and any process running as you can expose values, resolving a request reads passwords into memory, and keypaste can't defend a compromised local account [T-18].
- **Held values:** v0.3.0 keeps an approved value for its `--max-ttl`; 1.0.0 keeps none [T-18].

### Plaintext and file limits

- **Runs:** `keypaste run` passes values only in the child's environment and writes no environment file, which `verify-run-injection.sh` checks (v0.3.0) [T-30].
- **The shell hook** passes values only to the shell's memory: no file, no here-document, tracing off while it runs and nothing in history, which `verify-shell-hook.sh` checks in real zsh and bash. PowerShell sets each value from JSON data and runs none of it. It never loads a name that changes how the shell runs, such as `PATH`, `PROMPT_COMMAND` or `LD_PRELOAD` (1.0.0) [T-65].
- **Share links open in keypaste:** A share link opens only in keypaste, which decrypts it on this computer; keypaste.com's page never shows a value, and a link from another host is fetched only once you agree to that host (1.0.0) [T-33].
- **Sign-in links:** A sign-in link confirms only a sign-in this computer asked for (1.0.0) [T-62].

**Limits**

- **Child processes:** The child keeps those values after a lock, and process inspection and logs can expose them.
- **Loaded terminals:** A terminal the hook loaded keeps the values until its next prompt after a lock, and everything it starts inherits them and keeps them; stripping them from AI agents' tools is best effort (1.0.0) [T-65].
- **Shell history:** `project set <project> KEY=value` puts the value in shell history; the command warns (v0.3.0).
- **A variable's earlier values**, up to ten, stay in the vault's encrypted history.
- **Exports:** `project export --reveal`, `--dotenv` before 1.0.1, writes plaintext, owner-only except on Windows, where the file inherits directory permissions (v0.3.0).
- **Saved attachments:** `get --attachment`, `attachment save` in 1.0.0, writes an attachment unencrypted to a file keypaste can't take back (1.0.0).
- **Deleting a file doesn't erase storage**; rotate credentials that were committed or shared.
- **Share links are bearer links:** A share link opens for anyone holding it, and only a generated passphrase protects an intercepted link (1.0.0) [T-33].
- **Reference files:** A file you name with `run --env-file` chooses what a run injects, and so does a folder's file sealed by anyone who holds or held the vault, until Rotate seal key [T-31] [T-75].
- **Copied sealed files:** A sealed file copied into another folder asks again there, but a same-user process holding the unlocked vault can seal any folder's allow (Unreleased) [T-76].
- **Undoing an import:** Undoing Import and convert to references uses the original `.env`, values included, kept for up to 7 days inside the vault's encryption and never in a file; backups and synced copies keep it until they roll over [T-74].

### Audit

- **Hash chain:** The log is hash-chained and appended to. `keypaste log verify --expect <hash>` checks it against an anchor you kept (v0.3.0) [T-5].
- **Compaction:** Only the vault's approver rewrites it: lookups older than 30 days fold into one summary line per agent or browser pairing per day, and days past the period you keep it for (a year by default) are removed whole. Every other line keeps its bytes, and a line signed with the vault's key seals the result (1.0.0) [T-5].
- **Anchor in the vault** (unreleased) [T-5]: Everything up to the vault's anchor is protected. Each save of the vault keeps the hash of the log's latest line in the vault, and any edit, removal, reordering, signature taken off or cut before that line is caught. A save moves the anchor only while the log still reaches the last one with its chain intact. The app checks at unlock and says so in a notice; after a failed check the anchor stays until you choose Keep this log in Activity or run `keypaste log verify --checkpoints --accept`, which also checks it without the app.
- **Signed lines** (unreleased) [T-5]:
  - Each line written while the vault it names is unlocked, by the app or a command that unlocked it, carries a signature from that vault's audit key, which Activity and `keypaste log verify --checkpoints` check.
  - A line naming no vault or a locked one, the bridge's own line when the app did not answer, and a line keypaste 1.0.0 writes are unsigned by design, since none of their writers holds the key; so is the first pairing's line on a vault keypaste has never saved, which is written before the save that gives the vault its key; a line that cannot be signed is refused.
  - The owner signs a line at each unlock and lock, so lines written after keypaste stopped without locking are shown as such. A compaction signs only its own vault's lines. 1.0.0's checkpoints still verify.
- **Connection details:** Each line written for a connection names the program on it, its process id, executable path and code signature state, as advice that refuses nothing (1.0.0) [T-10].
- **Reasons and titles:** Item titles are sanitized. A reason is kept as a 200-character excerpt, its length and its hash (v0.3.0) [T-2]. `v0.1.0` records the request argument, which can be an opaque handle.

**Limits**

- **Since the last save:** Lines written since the vault's last save can be rewritten, stripped of their signatures or cut by anyone who can write the file, and whoever holds the unlocked vault can sign anything [T-5].
- **Sites in the log:** A browser fill's line names the site, as its origin, where each item was filled or refused (1.0.0), and so does each save or update's (unreleased).
- **Growth and content:** Kept forever, the log grows until archived ([archiving it](docs/audit-log.md#archiving-it)), and it can hold sensitive text agents wrote.

[T-1]: THREATS.md#t-1--prompt-injection-through-entry-names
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
[T-31]: THREATS.md#t-31--a-committed-reference-file-chooses-what-a-run-injects
[T-32]: THREATS.md#t-32--a-scoped-token-is-a-bearer-credential
[T-33]: THREATS.md#t-33--whoever-holds-a-share-link-can-open-it
[T-35]: THREATS.md#t-35--a-run-keeps-values-out-of-the-result-not-out-of-the-agents-reach
[T-36]: THREATS.md#t-36--an-agents-settings-bind-only-the-bridge-that-names-them
[T-37]: THREATS.md#t-37--a-yubikey-protects-a-copied-vault-not-an-unlocked-one-and-a-lost-key-locks-it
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
[T-62]: THREATS.md#t-62--a-share-token-is-a-bearer-for-making-links
[T-63]: THREATS.md#t-63--all-vaults-reaches-vaults-added-later
[T-66]: THREATS.md#t-66--copy-as-env-puts-a-whole-stage-on-the-clipboard
[T-67]: THREATS.md#t-67--an-update-replaces-the-app
[T-68]: THREATS.md#t-68--a-page-or-the-extension-proposes-a-save-or-an-update
[T-69]: THREATS.md#t-69--an-unlock-a-browser-asked-for-finishes-its-request
[T-70]: THREATS.md#t-70--a-library-update-changes-which-sites-share-a-login
[T-71]: THREATS.md#t-71--generated-passwords-and-drafts-kept-in-the-vault
[T-72]: THREATS.md#t-72--the-vault-records-when-and-how-often-each-item-was-copied
[T-73]: THREATS.md#t-73--another-bridge-under-the-same-label-gets-an-always-allow-within-the-unlock
[T-74]: THREATS.md#t-74--the-original-env-kept-so-a-conversion-can-be-undone
[T-75]: THREATS.md#t-75--a-former-holder-of-the-vault-keeps-the-seal-key
[T-76]: THREATS.md#t-76--a-sealed-file-copied-to-another-folder
[T-77]: THREATS.md#t-77--an-agent-fishes-for-values-through-missing-value-asks
[T-78]: THREATS.md#t-78--a-value-reused-across-stages
[T-79]: THREATS.md#t-79--an-agent-plants-a-value-it-supplies
[T-80]: THREATS.md#t-80--a-sign-in-frame-of-another-site
