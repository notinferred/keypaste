# Security features

What keypaste adds to your agents.

A request for a value asks you unless a setting answers it. An agent can read a project key you marked not secret unless a stricter setting applies. Each feature below says what you get, and its limits link to the [threat model](../THREATS.md), which says what each threat leaves open. [SECURITY](../SECURITY.md#security-laws)'s laws are the guarantees every feature keeps.

## Agents

### Approval prompts

A request waits for your answer in keypaste's own window, which opens with nothing focused (Return and Space do nothing until you click or Tab, and Escape denies) and boxes the agent's reason as its words; an Always allow ends when the vault locks, by default, and a terminal's edits are asked every time.

New in 1.0.1: opening with nothing focused, and an Always allow that ends at the lock.

In 1.1.0 the app shows one card at a time. It takes up to twelve requests, three from each source. Each card gets 45 seconds from when it first appears. You can answer an agent later in [Waiting for you](approvals.md).

**Limits →** A sanitized reason can still persuade, and twelve items can mean twelve cards in a row: [T-2](../THREATS.md#t-2--prompt-injection-through-the-agents-stated-reason), [T-11](../THREATS.md#t-11--prompt-fatigue-and-clicking-yes-to-make-it-stop), [T-14](../THREATS.md#t-14--an-allow-is-a-standing-grant-to-anything-that-can-reach-the-owner), [T-43](../THREATS.md#t-43--a-terminal-asks-the-owner-to-change-the-vault), [T-57](../THREATS.md#t-57--an-agent-changes-an-item), [T-73](../THREATS.md#t-73--another-bridge-under-the-same-label-gets-an-always-allow-within-the-unlock).

### Agent rules

Set rules for all agents or for one. You can apply them to the whole vault, a project, an environment, a folder or an item. Reading even plain text asks by default. Private keys, passkeys and one-time code setup keys start at Never. Only a rule for that kind of value can allow access. A project key you mark not secret can be read without asking unless a stricter rule applies.

In 1.1.0 these [settings](policy.md) replace rules by category and the usernames switch.

**Limits →** Agent names aren't verified, so an Allow serves anything using that name: [T-3](../THREATS.md#t-3--confused-deputy-a-malicious-or-impersonating-client), [T-12](../THREATS.md#t-12--a-standing-approval-used-under-a-reason-nobody-read), [T-13](../THREATS.md#t-13--an-allow-covers-a-kind-of-value-not-the-values-you-pictured), [T-15](../THREATS.md#t-15--agent-rules-are-a-file-any-program-of-the-persons-can-write), [T-36](../THREATS.md#t-36--an-agents-settings-bind-only-the-bridge-that-names-them), [T-41](../THREATS.md#t-41--an-agent-asks-for-more-access), [T-63](../THREATS.md#t-63--all-vaults-reaches-vaults-added-later).

### What agents see

Agents search titles, groups, projects, stages, hosts and field names. A search can match and show a username only if the agent may read it without asking. Item text is cleaned before an agent reads it.

**Limits →** Plain-language instructions in a title survive cleaning: [T-1](../THREATS.md#t-1--prompt-injection-through-item-names), [T-4](../THREATS.md#t-4--over-exposure-of-the-listing-surface), [T-55](../THREATS.md#t-55--a-search-maps-the-persons-infrastructure).

### Fields an agent can request

An agent can ask for one field or a linked set. Several fields always ask together, up to four by default and at most six. A reference follows the stricter settings for the two fields. A [command](#commands-with-your-keys) can receive a whole stage's values.

**Limits →** A variable holding `{PASSWORD}` carries that password under its own name: [T-8](../THREATS.md#t-8--only-the-requested-field-leaves-and-only-on-one-path), [T-53](../THREATS.md#t-53--what-two-items-of-one-name-did-is-recorded-under-the-name-they-share), [T-56](../THREATS.md#t-56--a-linked-set-rides-one-approval).

### Values you type in keypaste

Type a missing value in keypaste. It goes into your vault. The reply tells the agent where you saved it and leaves out the value. Your settings decide whether the agent can get it later. A command you allow can show it to the agent. If the agent supplies a key, keypaste saves it only as you allow and marks where it came from.

New in 1.0.1.

**Limits →** The command it goes into can send it anywhere: [T-54](../THREATS.md#t-54--an-agent-asks-the-person-to-save-a-value), [T-77](../THREATS.md#t-77--an-agent-fishes-for-values-through-missing-value-asks), [T-79](../THREATS.md#t-79--an-agent-plants-a-value-it-supplies).

## Projects and folders

### Protected stages

A stage named `prod`, `production`, `prod-…` or `production-…` asks as any other until you set it apart, has a row of its own in Agents, and never shares values with another stage.

**Limits →** A stage is protected only by its name: [T-38](../THREATS.md#t-38--one-secret-shared-by-two-stages), [T-66](../THREATS.md#t-66--copy-as-env-puts-a-whole-stage-on-the-clipboard), [T-78](../THREATS.md#t-78--a-value-reused-across-stages).

### References, not values

A `kp://` reference names a value and never holds it, and importing a `.env` is checked first.

**Limits →** Deleting `.env` doesn't remove it from git history or backups: [T-64](../THREATS.md#t-64--moving-a-folders-env-into-keypaste-could-lose-or-leave-its-values).

### Commands with your keys

An agent can ask to run one command with keys in its environment. Your rules decide whether it needs to ask you. keypaste tries to remove the values from the output it returns.

**Limits →** An approved command can still leak a value its scrubber misses: [T-30](../THREATS.md#t-30--a-run-asks-the-session-for-a-whole-stages-values), [T-34](../THREATS.md#t-34--a-runs-request-is-the-runners-claim), [T-35](../THREATS.md#t-35--a-run-keeps-values-out-of-the-result-not-out-of-the-agents-reach).

## Your vault

### Tamper-evident audit log

Each request is written, before keypaste answers, to a hash-chained log that `keypaste log verify` checks, and a request that can't be logged is refused.

**Limits →** It is tamper-evident only up to the vault's last save: [T-5](../THREATS.md#t-5--audit-log-tampering), [T-6](../THREATS.md#t-6--unlogged-access), [T-16](../THREATS.md#t-16--the-audit-vocabulary-is-the-only-evidence-a-person-was-involved).

### Your master password stays in keypaste

You type your master password only into keypaste or a command you ran. No request can open a password prompt. A request to a locked vault waits on its unlock screen, and the field sleeps until you press Unlock.

**Limits →** A program running as you can bring the unlock screen forward and put its own words on it: [T-7](../THREATS.md#t-7--where-the-master-password-is-typed), [T-10](../THREATS.md#t-10--the-approver-channel), [T-81](../THREATS.md#t-81--a-same-user-program-brings-keypaste-forward-and-writes-rows-on-its-unlock-screen).

### Locks and clears on its own

The vault locks when idle. You can't turn the idle lock off. In 1.1.0 it also locks by default when the computer sleeps or the screen locks. On Linux the desktop must report the screen lock. Protected copies clear after 15 seconds by default. keypaste asks clipboard managers to skip them. A revealed value hides again after a minute. You can change both times in Settings › Locking and privacy.

**Limits →** Nothing stops another program reading the clipboard during those seconds: [T-19](../THREATS.md#t-19--clipboard-scraping), [T-23](../THREATS.md#t-23--what-auto-lock-is-for-and-what-it-is-not), [T-25](../THREATS.md#t-25--a-value-on-screen-because-somebody-asked-to-see-it), [T-44](../THREATS.md#t-44--quick-unlock-stands-in-for-the-master-password-after-a-lock).

### A standard KeePass file

keypaste writes an encrypted KeePass file (KDBX4). New vaults use Argon2d to derive the encryption key. A vault from another app can keep its original key settings. keypaste checks the file on every save and keeps a backup. A key file or YubiKey can add a second factor.

**Limits →** A copied vault is only as strong as its passphrase: [T-20](../THREATS.md#t-20--a-stolen-vault-file), [T-26](../THREATS.md#t-26--restoring-a-backup-while-the-app-is-locked), [T-37](../THREATS.md#t-37--a-yubikey-protects-a-copied-vault-not-an-unlocked-one-and-a-lost-key-locks-it).

## Browser

### Pick-to-fill

Click in a login field to choose from the list. With extension 1.1.0, the icon, shortcut or browser menu can [fill the only match](browser-fill.md#3-fill-a-login) directly. Only visible fields fill. On the same site you can [continue a sign-in](browser-fill.md#5-a-sign-in-split-across-pages) for two minutes after each fill.

**Limits →** keypaste takes the extension's word about which page asks and which fill you requested. See [T-48](../THREATS.md#t-48--the-browser-relay-holds-released-passwords-in-plaintext-and-anything-can-start-it-or-ask-to-pair), [T-58](../THREATS.md#t-58--a-page-that-is-not-the-items-site), [T-59](../THREATS.md#t-59--keypaste-believes-the-extension-about-which-page-asks-and-whether-the-person-picked), [T-60](../THREATS.md#t-60--the-extension-someone-elses-code-receives-passwords), [T-68](../THREATS.md#t-68--a-page-or-the-extension-proposes-a-save-or-an-update), [T-69](../THREATS.md#t-69--an-unlock-a-browser-asked-for-finishes-its-request), [T-80](../THREATS.md#t-80--a-sign-in-frame-of-another-site).

## Sharing and updates

### Encrypted share links

keypaste encrypts the item on your computer. The link expires and has a view limit. The app starts without a passphrase. The command generates one by default. Send the passphrase separately from the link.

**Limits →** Who sent and opened a link is keypaste.com's word, not signed: [T-33](../THREATS.md#t-33--whoever-holds-a-share-link-can-open-it), [T-62](../THREATS.md#t-62--a-share-token-is-a-bearer-for-making-links).

### Verifiable downloads and updates

Every release has checksums and a build attestation. The updater checks the download's checksum. On macOS and Windows it also checks the signer. It installs a newer version when you choose Update now or, if you turn on automatic installation, when you quit at least 48 hours after it found the update.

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
