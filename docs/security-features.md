# Security features

What keypaste adds to your agents.

An agent gets a value only when you, or a rule you set, say so. Each feature below says what you get, and its limits link to the [threat model](../THREATS.md), which says what each threat leaves open. [SECURITY](../SECURITY.md#security-laws)'s laws are the guarantees every feature keeps.

## Agents

### Approval prompts

A request waits for your answer in keypaste's own window, which opens with nothing focused (Return and Space do nothing until you click or Tab, and Escape denies) and boxes the agent's reason as its words; an Always allow ends when the vault locks, by default, and moving, expiring or deleting an item, and a terminal's edits, are asked every time.

New in 1.0.1: opening with nothing focused, and an Always allow that ends at the lock.

Unreleased: every request that asks you waits in one line of at most twelve, three per asker, one card at a time, and each card's time starts when it first shows; the shell hook never waits.

**Limits →** A sanitized reason can still persuade, and twelve items can mean twelve cards in a row: [T-2](../THREATS.md#t-2--prompt-injection-through-the-agents-stated-reason), [T-11](../THREATS.md#t-11--prompt-fatigue-and-clicking-yes-to-make-it-stop), [T-14](../THREATS.md#t-14--an-allow-is-a-standing-grant-to-anything-that-can-reach-the-owner), [T-43](../THREATS.md#t-43--a-terminal-asks-the-owner-to-change-the-vault), [T-57](../THREATS.md#t-57--an-agent-changes-an-item), [T-73](../THREATS.md#t-73--another-bridge-under-the-same-label-gets-an-always-allow-within-the-unlock).

### Agent rules

Each field type is Ask, Allow or Block, for every agent or one, in every vault or one, and in every project or one: text, URLs, emails, dates and checkboxes are given and logged by default, secrets and the rest asked, and a private key, a passkey or a one-time code's setup key blocked; the rules file counts only while your vault seals it, and only you, in the app, can loosen a rule.

New in 1.1.0: rules by field type, in place of rules by category and the usernames switch.

**Limits →** Agent names aren't verified, so an Allow serves anything using that name: [T-3](../THREATS.md#t-3--confused-deputy-a-malicious-or-impersonating-client), [T-12](../THREATS.md#t-12--a-standing-approval-used-under-a-reason-nobody-read), [T-13](../THREATS.md#t-13--an-allow-covers-a-kind-of-value-not-the-values-you-pictured), [T-15](../THREATS.md#t-15--agent-rules-are-a-file-any-program-of-the-persons-can-write), [T-36](../THREATS.md#t-36--an-agents-settings-bind-only-the-bridge-that-names-them), [T-41](../THREATS.md#t-41--an-agent-asks-for-more-access), [T-63](../THREATS.md#t-63--all-vaults-reaches-vaults-added-later).

### What agents see

Agents search titles, groups, tags and websites and see each field's name and type, never a value, and item text is cleaned before an agent reads it.

**Limits →** Plain-language instructions in a title survive cleaning: [T-1](../THREATS.md#t-1--prompt-injection-through-item-names), [T-4](../THREATS.md#t-4--over-exposure-of-the-listing-surface), [T-55](../THREATS.md#t-55--a-search-maps-the-persons-infrastructure).

### One field per release

A release carries one field, in the form its type allows, such as a one-time code's current code only, or a linked set of up to four that you allowed whole; a reference gives its source's value under its source's type and rule.

**Limits →** A variable holding `{PASSWORD}` carries that password under its own name: [T-8](../THREATS.md#t-8--only-the-requested-field-leaves-and-only-on-one-path), [T-53](../THREATS.md#t-53--what-two-items-of-one-name-did-is-recorded-under-the-name-they-share), [T-56](../THREATS.md#t-56--a-linked-set-rides-one-approval).

### Values stay out of the chat

A value the agent lacks you type in keypaste, never in the conversation, and it goes into one command (Use once) or your vault without the agent seeing it, while a key the agent hands over is shown to you masked before you save it and marked as supplied by that agent.

New in 1.0.1.

**Limits →** The command it goes into can send it anywhere: [T-54](../THREATS.md#t-54--an-agent-asks-the-person-to-save-a-value), [T-77](../THREATS.md#t-77--an-agent-fishes-for-values-through-missing-value-asks), [T-79](../THREATS.md#t-79--an-agent-plants-a-value-it-supplies).

## Projects and folders

### Protected stages

A stage named `prod`, `production`, `prod-…` or `production-…` is asked every time, whatever the rules say, never load into a shell, and never share values with another stage.

**Limits →** A stage is protected only by its name: [T-38](../THREATS.md#t-38--one-secret-shared-by-two-stages), [T-66](../THREATS.md#t-66--copy-as-env-puts-a-whole-stage-on-the-clipboard), [T-78](../THREATS.md#t-78--a-value-reused-across-stages).

### References, not values

`.env.keypaste` holds `kp://` references, so it can be committed, and moving a `.env` into keypaste is checked first and can be undone for 7 days.

**Limits →** Deleting `.env` doesn't remove it from git history or backups: [T-64](../THREATS.md#t-64--moving-a-folders-env-into-keypaste-could-lose-or-leave-its-values), [T-74](../THREATS.md#t-74--the-original-env-kept-so-a-conversion-can-be-undone).

### Sealed project files

A folder's `.env.keypaste` is used only while your vault's seal holds and only once you chose Allow this folder on this computer, and a changed file is shown to you before you seal it again.

New in 1.0.1.

**Limits →** Anyone who ever held the vault can seal a file until you rotate the seal key: [T-31](../THREATS.md#t-31--a-committed-reference-file-chooses-what-a-run-injects), [T-75](../THREATS.md#t-75--a-former-holder-of-the-vault-keeps-the-seal-key), [T-76](../THREATS.md#t-76--a-sealed-file-copied-to-another-folder).

### Runs asked every time

`keypaste run` and an agent's run put values into one command's environment after you allow it and scrub them from its output, and the shell hook loads a stage only into a terminal you allowed, until the vault locks.

**Limits →** An approved command can still leak a value its scrubber misses: [T-30](../THREATS.md#t-30--a-run-asks-the-session-for-a-whole-stages-values), [T-34](../THREATS.md#t-34--a-runs-request-is-the-runners-claim), [T-35](../THREATS.md#t-35--a-run-keeps-values-out-of-the-result-not-out-of-the-agents-reach), [T-42](../THREATS.md#t-42--a-launch-pass-is-a-bearer-for-one-run), [T-65](../THREATS.md#t-65--a-terminal-allowed-to-load-a-stage-keeps-loading-it).

## Your vault

### Tamper-evident audit log

Each request is written, before keypaste answers, to a hash-chained log that `keypaste log verify` checks, and a request that can't be logged is refused.

**Limits →** It is tamper-evident only up to the vault's last save: [T-5](../THREATS.md#t-5--audit-log-tampering), [T-6](../THREATS.md#t-6--unlogged-access), [T-16](../THREATS.md#t-16--the-audit-vocabulary-is-the-only-evidence-a-person-was-involved).

### Your master password stays in keypaste

You type your master password only into keypaste or a command you ran. No request can open a password prompt. A request to a locked vault waits on its unlock screen, and the field sleeps until you press Unlock.

**Limits →** A program running as you can bring the unlock screen forward and put its own words on it: [T-7](../THREATS.md#t-7--where-the-master-password-is-typed), [T-10](../THREATS.md#t-10--the-approver-channel), [T-81](../THREATS.md#t-81--a-same-user-program-brings-keypaste-forward-and-writes-rows-on-its-unlock-screen).

### Locks and clears on its own

The vault locks when idle and can't be set never to; unreleased, it also locks when the computer sleeps or its screen locks. Copies clear after 15 seconds and stay out of clipboard history, and a value shows only while you reveal it; unreleased, Settings sets how long a copy stays and hides a revealed value after a minute, or the time you choose.

**Limits →** Nothing stops another program reading the clipboard during those seconds: [T-19](../THREATS.md#t-19--clipboard-scraping), [T-23](../THREATS.md#t-23--what-auto-lock-is-for-and-what-it-is-not), [T-25](../THREATS.md#t-25--a-value-on-screen-because-somebody-asked-to-see-it), [T-44](../THREATS.md#t-44--quick-unlock-stands-in-for-the-master-password-after-a-lock).

### A standard KeePass file

Your vault is KDBX4, encrypted with Argon2 and checked on every save with a backup kept, and a key file or YubiKey can add a second factor.

**Limits →** A copied vault is only as strong as its passphrase: [T-20](../THREATS.md#t-20--a-stolen-vault-file), [T-26](../THREATS.md#t-26--restoring-a-backup-while-the-app-is-locked), [T-37](../THREATS.md#t-37--a-yubikey-protects-a-copied-vault-not-an-unlocked-one-and-a-lost-key-locks-it).

## Browser

### Pick-to-fill

A browser gets one login, only when you pick it in keypaste's own list, only on that login's site, and only through keypaste's paired extension.

**Limits →** keypaste takes the extension's word about which page asks and that you picked: [T-48](../THREATS.md#t-48--the-browser-relay-holds-released-passwords-in-plaintext-and-anything-can-start-it-or-ask-to-pair), [T-58](../THREATS.md#t-58--a-page-that-is-not-the-items-site), [T-59](../THREATS.md#t-59--keypaste-believes-the-extension-about-which-page-asks-and-whether-the-person-picked), [T-60](../THREATS.md#t-60--the-extension-someone-elses-code-receives-passwords), [T-68](../THREATS.md#t-68--a-page-or-the-extension-proposes-a-save-or-an-update), [T-69](../THREATS.md#t-69--an-unlock-a-browser-asked-for-finishes-its-request), [T-80](../THREATS.md#t-80--a-sign-in-frame-of-another-site).

## Sharing and updates

### Encrypted share links

A link is encrypted on your computer, opens a set number of times, expires, and is sealed with a passphrase you send separately.

**Limits →** Who sent and opened a link is keypaste.com's word, not signed: [T-33](../THREATS.md#t-33--whoever-holds-a-share-link-can-open-it), [T-62](../THREATS.md#t-62--a-share-token-is-a-bearer-for-making-links).

### Verifiable downloads and updates

Every release has checksums and a build attestation, and the updater installs only a newer, signed version: when you choose Update now, or, if you turn it on, at a quit 48 hours after it found the version.

**Limits →** Builds aren't reproducible, and Linux binaries are unsigned: [T-9](../THREATS.md#t-9--exfiltration-and-telemetry), [T-21](../THREATS.md#t-21--the-released-binary-is-not-the-source-you-read), [T-67](../THREATS.md#t-67--an-update-replaces-the-app).

## What's yours to do

keypaste can't control an agent's shell. An agent's commands run as you, so unconfined they could rewrite the AI tool's configuration, replace the `keypaste` it starts, or read another program's environment.

- Turn on your AI tool's sandbox, and don't use modes that skip it ([Sandbox your AI tool](developers/sandbox-your-ai-tool.md)).
- Treat a released value as the AI tool's, and its model provider's. Rotate a credential at its provider when that matters; locking keypaste doesn't take a value back.
- Read an agent's reason as a claim, and allow only what you expected.

## Next steps

- [How approvals work](developers/how-approvals-work.md)
- [Set what each agent gets](developers/set-what-each-agent-gets.md)
- [KeePass and AI agents](keepass-and-agents.md)
