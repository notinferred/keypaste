# What can go wrong

<a name="assumptions-and-scope"></a>

**Deny unexpected requests. Replace exposed secrets at their source.** Locking can't erase copies. Programs running as you can bypass [keypaste's protections](docs/security-model.md). [Restrict your AI tool](docs/developers/sandbox-your-ai-tool.md).

[Approvals](#approvals) · [Permissions](#permissions) · [Changes](#changes) · [Commands](#commands) · [Screen and memory](#screen-and-memory) · [Vaults](#vaults) · [Browser](#browser) · [Sharing](#sharing) · [Activity](#activity) · [Updates](#updates)

<a name="a-request-looks-familiar"></a>

## Approvals

<a name="t-3"></a><a name="t-3--confused-deputy-a-malicious-or-impersonating-client"></a><a name="t-36"></a><a name="t-36--an-agents-settings-bind-only-the-bridge-that-names-them"></a><a name="t-1"></a><a name="t-1--prompt-injection-through-item-names"></a><a name="t-2"></a><a name="t-2--prompt-injection-through-the-agents-stated-reason"></a><a name="t-11"></a><a name="t-11--prompt-fatigue-and-clicking-yes-to-make-it-stop"></a><a name="t-85"></a><a name="t-85--an-agent-forces-a-deliberate-choice"></a>Check the task. Tools choose their names and vaults. A signature says who made the program, never whether the request is yours: another program running as you can give a signed tool its words. [Which program a setting is for](docs/policy.md#which-program-a-setting-is-for) says who gets what you allow. Item names and reasons can mislead. Set what a tool keeps asking for to **Never**.

<a name="t-7"></a><a name="t-7--where-the-master-password-is-typed"></a><a name="t-81"></a><a name="t-81--a-same-user-program-brings-keypaste-forward-and-writes-rows-on-its-unlock-screen"></a>A tool can open the unlock screen. Check the vault before pressing **Unlock**. <a name="t-43"></a><a name="t-43--a-terminal-asks-the-owner-to-change-the-vault"></a><a name="t-56"></a><a name="t-56--a-linked-set-rides-one-approval"></a>Check terminal edits. Releasing a linked set requires approval of the whole list.

<a name="a-tool-learns-more-than-you-expected"></a>

## Permissions

<a name="t-4"></a><a name="t-4--over-exposure-of-the-listing-surface"></a><a name="t-55"></a><a name="t-55--a-search-maps-the-persons-infrastructure"></a>Limit **[Scope](docs/policy.md#scope)**. Searches can reveal titles, groups, field names, project and environment tags, site origins and usernames readable without asking. Where a tool may save new keys without asking, a card where it expected none hints that the name is taken.

<a name="t-12"></a><a name="t-12--a-standing-approval-used-under-a-reason-nobody-read"></a><a name="t-17"></a><a name="t-17--a-timing-oracle-over-allow"></a><a name="t-14"></a><a name="t-14--an-allow-is-a-standing-grant-to-anything-that-can-reach-the-owner"></a><a name="t-73"></a><a name="t-73--another-bridge-under-the-same-label-gets-an-always-allow-within-the-unlock"></a><a name="t-82"></a><a name="t-82--a-timed-grant-is-only-as-good-as-the-clock"></a>**Without asking** skips review. A program that speaks through your tool gets what the tool gets. <a name="t-41"></a><a name="t-41--an-agent-asks-for-more-access"></a><a name="t-63"></a><a name="t-63--all-vaults-reaches-vaults-added-later"></a><a name="t-13"></a><a name="t-13--an-allow-covers-a-kind-of-value-not-the-values-you-pictured"></a>Check access to new keys and vaults. <a name="t-15"></a><a name="t-15--agent-rules-are-a-file-any-program-of-the-persons-can-write"></a>A restore can revive connections or lose restrictions, so [review tools and Never rules](docs/policy.md#where-they-are-kept) before approving.

<a name="a-tool-asks-to-save-or-change-something"></a>

## Changes

<a name="t-54"></a><a name="t-54--an-agent-asks-the-person-to-save-a-value"></a><a name="t-77"></a><a name="t-77--an-agent-fishes-for-values-through-missing-value-asks"></a><a name="t-79"></a><a name="t-79--an-agent-plants-a-value-it-supplies"></a>Tools can invent missing keys and later read your entries if allowed. <a name="t-86"></a><a name="t-86--a-fields-type-changed-outside-this-computers-app"></a><a name="t-8"></a><a name="t-8--only-the-requested-field-leaves-and-only-on-one-path"></a><a name="t-88"></a><a name="t-88--a-reference-reaches-another-items-value"></a><a name="t-31"></a><a name="t-31--a-committed-reference-file-chooses-what-a-run-injects"></a>Check imported types, references and placeholders for other secrets. <a name="t-57"></a><a name="t-57--an-agent-changes-an-item"></a><a name="t-83"></a><a name="t-83--a-rotation-left-half-done"></a>Review deletion permissions. Rotate keys at the service.

<a name="a-command-gets-your-keys"></a>

## Commands

<a name="t-30"></a><a name="t-30--a-run-asks-the-session-for-a-whole-stages-values"></a><a name="t-34"></a><a name="t-34--a-runs-request-is-the-runners-claim"></a><a name="t-35"></a><a name="t-35--a-run-keeps-values-out-of-the-result-not-out-of-the-agents-reach"></a><a name="t-87"></a><a name="t-87--a-file-variable-served-to-a-run"></a>Check the reported command, folder and scripts. keypaste [marks commands that look revealing](docs/policy.md#running-commands), but misses scripts, renamed programs and some code written inside them. Grants can cover other commands. Even with filtered output, commands can send keys anywhere.

<a name="t-38"></a><a name="t-38--one-secret-shared-by-two-stages"></a><a name="t-78"></a><a name="t-78--a-value-reused-across-stages"></a><a name="t-92"></a><a name="t-92--a-kept-env-is-readable-by-anything-running-as-you"></a><a name="t-64"></a><a name="t-64--moving-a-folders-env-into-keypaste-could-lose-or-leave-its-values"></a><a name="t-91"></a><a name="t-91--a-value-printed-in-a-terminal-stays-in-its-scrollback"></a>Separate production keys. Check imports, backups, Git and logs. [Automatic `.env` files](docs/env-file.md) can expose private keys after lock.

<a name="someone-can-see-your-computer"></a>

## Screen and memory

<a name="t-23"></a><a name="t-23--what-auto-lock-is-for-and-what-it-is-not"></a><a name="t-44"></a><a name="t-44--quick-unlock-stands-in-for-the-master-password-after-a-lock"></a><a name="t-22"></a><a name="t-22--the-desktop-apps-accessibility-layer-as-a-read-path"></a><a name="t-25"></a><a name="t-25--a-value-on-screen-because-somebody-asked-to-see-it"></a>**Lock explicitly.** Closing can hide an unlocked vault. Quit to end quick unlock.

<a name="t-19"></a><a name="t-19--clipboard-scraping"></a><a name="t-66"></a><a name="t-66--copy-as-env-puts-a-whole-stage-on-the-clipboard"></a>Clipboard history can keep copies. A crash, forced quit or power loss can prevent clearing. <a name="t-18"></a><a name="t-18--memory-dumping"></a>The app can resolve fields before run approval, and [some launches](src/Keypaste.Desktop/DiagnosticsRelaunch.cs#L30-L38) leave .NET's diagnostics port open.

<a name="a-vault-is-lost-or-replaced"></a>

## Vaults

<a name="t-20"></a><a name="t-20--a-stolen-vault-file"></a><a name="t-27"></a><a name="t-27--naming-a-keyfile-tells-the-machine-where-the-second-factor-is"></a><a name="t-28"></a><a name="t-28--a-keyfile-that-is-any-file-at-all-is-one-edit-from-losing-the-vault"></a><a name="t-37"></a><a name="t-37--a-yubikey-protects-a-copied-vault-not-an-unlocked-one-and-a-lost-key-locks-it"></a>Stolen vaults allow offline guesses. Use a strong, unique master password. Back up key files separately. <a name="t-26"></a><a name="t-26--restoring-a-backup-while-the-app-is-locked"></a><a name="t-29"></a><a name="t-29--which-app-has-a-vault-open"></a>Other editors can overwrite changes. Old passwords still open old copies.

<a name="t-90"></a><a name="t-90--keypaste-replaces-a-file-the-person-marked-read-only"></a>On macOS and Linux, removing only your write permission can still let keypaste replace the file through its folder. Saved permissions can work again after unlocking a read-only vault, even if you can't change them.

<a name="a-browser-asks-for-a-login"></a>

## Browser

<a name="t-48"></a><a name="t-48--the-browser-relay-holds-released-passwords-in-plaintext-and-anything-can-start-it-or-ask-to-pair"></a><a name="t-50"></a><a name="t-50--a-pairing-is-a-bearer-key"></a><a name="t-49"></a><a name="t-49--another-program-answers-keypastes-host-name"></a>Compare pairing codes. Stop if the relay registration changes. <a name="t-58"></a><a name="t-58--a-page-that-is-not-the-items-site"></a><a name="t-70"></a><a name="t-70--a-library-update-changes-which-sites-share-a-login"></a><a name="t-80"></a><a name="t-80--a-sign-in-frame-of-another-site"></a><a name="t-59"></a><a name="t-59--keypaste-believes-the-extension-about-which-page-asks-and-whether-the-person-picked"></a><a name="t-60"></a><a name="t-60--the-extension-someone-elses-code-receives-passwords"></a>Check [domains and embedded frames](docs/browser-fill.md). Pages can read filled passwords. <a name="t-69"></a><a name="t-69--an-unlock-a-browser-asked-for-finishes-its-request"></a><a name="t-68"></a><a name="t-68--a-page-or-the-extension-proposes-a-save-or-an-update"></a>Unlocking can resume requests. Review automatic saves.

<a name="a-share-link-gets-forwarded"></a>

## Sharing

<a name="t-33"></a><a name="t-33--whoever-holds-a-share-link-can-open-it"></a>Anyone can open an unprotected link. After downloading a share, anyone can guess passphrases offline even after revocation, so send a long, unique one separately.

<a name="t-62"></a><a name="t-62--a-share-token-is-a-bearer-for-making-links"></a>Uninstalling offline can leave you signed in at the service, so [sign out everywhere](docs/share-links.md#your-keypaste-account) if unsure.

<a name="the-log-looks-reassuring"></a>

## Activity

<a name="t-10"></a><a name="t-10--the-approver-channel"></a><a name="t-16"></a><a name="t-16--the-audit-vocabulary-is-the-only-evidence-a-person-was-involved"></a><a name="t-53"></a><a name="t-53--what-two-items-of-one-name-did-is-recorded-under-the-name-they-share"></a>Check item IDs and who decided. <a name="t-6"></a><a name="t-6--unlogged-access"></a>Direct commands can list names unlogged. A recorded change can fail to save, and interrupted waits can leave missing or duplicate refusals.

<a name="t-5"></a><a name="t-5--audit-log-tampering"></a>Anyone with write access can remove entries since the last verified checkpoint. [Verify against a separately saved hash](docs/audit-log.md#check-it-has-not-been-edited) (T-5).

<a name="installing-and-updating"></a>

## Updates

<a name="t-39"></a><a name="t-39--the-terminals-keypaste-is-whatever-its-path-entry-or-link-names"></a><a name="t-40"></a><a name="t-40--setup-edits-another-programs-configuration-file-and-starts-its-command"></a>On a shared Mac, check who can replace the app behind `/usr/local/bin/keypaste` before entering your master password.

<a name="t-9"></a><a name="t-9--exfiltration-and-telemetry"></a>Crash reports are on by default. [Offline mode](docs/network.md#offline-mode) stops keypaste's requests. <a name="t-21"></a><a name="t-21--the-released-binary-is-not-the-source-you-read"></a><a name="t-67"></a><a name="t-67--an-update-replaces-the-app"></a>Compromised updates can read vaults. [Check the signed record](docs/verify-a-download.md).

<details>
<summary>What else to check</summary>

- **Grants.** Response times can reveal rules. Grants can survive locking or last longer after clock changes. **All agents** affects other tools. **All vaults** adds vaults on restart. Unconnected tools can still ask. Ignored rules can mean more prompts.
- **Keys.** Verify supplied keys at the service. Project rules cover additions. **Not secret** can expose replacements across environments. Reused project names can reveal other secrets. Authorized agents can permanently delete items they created. Test replacements before revoking old keys.
- **Copies.** Environments can share keys. Programs running as you can copy files served from memory. Synced folders, shell history and memory dumps can retain secrets.
- <a name="t-24"></a><a name="t-24--recenttoml-tells-anything-that-can-read-keypaste-where-your-vaults-are"></a><a name="t-51"></a><a name="t-51--a-notification-is-read-by-more-than-the-person"></a><a name="t-72"></a><a name="t-72--the-vault-records-when-and-how-often-each-item-was-copied"></a><a name="t-71"></a><a name="t-71--generated-passwords-and-drafts-kept-in-the-vault"></a>**Computer.** Recent paths, notifications and copy counts reveal activity. Masking limits accessibility readouts. Screen sharing can expose edits. Clipboard sync can keep an entire environment. History, drafts and backups can retain generated passwords. Keep a spare hardware key. Editing a key file can lock you out.
- **Browser.** Someone with a copied profile key can impersonate your browser. The relay handles passwords in memory. keypaste trusts the extension to report clicks. Sites can imitate save prompts. Related domains can change. Another click within two minutes can continue a login.
- **Sharing.** Stolen sessions allow sharing as you. You depend on the service to identify senders and recipients. Opening can spend a view before checking the passphrase.
- **Records.** A logged reply can be lost. Names can repeat. Check whether a rule or person decided. The local connection checks your computer account. Programs running as you can impersonate tools.
- **Installation.** Check which copy runs. [Setup](docs/mcp-setup.md) can start tools and back up tokens. Requests reveal IP addresses, versions or domains. An attacker can replace both an AppImage and its checksum. Signing identifies the build without proving the code safe.

</details>

[Report a problem privately](SECURITY.md#report-a-problem) · <a name="t-32--a-scoped-token-is-a-bearer-credential"></a><a name="t-42--a-launch-pass-is-a-bearer-for-one-run"></a><a name="t-52--a-culture-changes-what-a-rule-means"></a><a name="t-65--a-terminal-allowed-to-load-a-stage-keeps-loading-it"></a><a name="t-75--a-former-holder-of-the-vault-keeps-the-seal-key"></a><a name="t-76--a-sealed-file-copied-to-another-folder"></a><a name="t-84--a-program-installed-beside-keypaste"></a>[Earlier threat descriptions](https://github.com/notinferred/keypaste/blob/7865bc34e7f96919a4fb12fbfa55864f1a02cc91/THREATS.md)
