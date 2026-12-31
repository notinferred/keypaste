# Security features

What keypaste adds to your agents.

A request for a value asks you unless a setting answers it. An agent can read a project key you marked not secret unless a stricter setting applies. Each feature below says what you get, and its limits link to the [threat model](../THREATS.md), which says what each threat leaves open. The [security model](security-model.md) explains where these protections stop.

## Agents

### Approval prompts

A request waits for your answer in keypaste's own window, which opens with nothing focused (Return and Space do nothing until you click or Tab, and Escape denies) and boxes the agent's reason as its words; an Always allow ends when the vault locks, by default, and a terminal's edits are asked every time.

New in 1.0.1: opening with nothing focused, and an Always allow that ends at the lock.

In 1.1.0 the app shows one card at a time. It takes up to twelve requests, three from each source. Each card gets 45 seconds from when it first appears. You can answer an agent later in [Waiting for you](approvals.md).

**Limits →** A sanitized reason can still persuade, and twelve items can mean twelve cards in a row: [T-2](../THREATS.md#t-2), [T-11](../THREATS.md#t-11), [T-14](../THREATS.md#t-14), [T-43](../THREATS.md#t-43), [T-57](../THREATS.md#t-57), [T-73](../THREATS.md#t-73).

### Agent rules

Set rules for all agents or for one. You can apply them to the whole vault, a project, an environment, a folder or an item. Reading even plain text asks by default. Private keys, passkeys and one-time code setup keys start at Never. Only a rule for that kind of value can allow access. A project key you mark not secret can be read without asking unless a stricter rule applies.

In 1.1.0 these [settings](policy.md) replace rules by category and the usernames switch.

**Limits →** an Allow is for the maker's program, or for one run where no maker can be checked, or for any program using the name where you chose that, and not for what speaks through it: [T-3](../THREATS.md#t-3), [T-12](../THREATS.md#t-12), [T-13](../THREATS.md#t-13), [T-15](../THREATS.md#t-15), [T-36](../THREATS.md#t-36), [T-41](../THREATS.md#t-41), [T-63](../THREATS.md#t-63).

### What agents see

Agents search titles, groups, projects, stages, hosts and field names. A search can match and show a username only if the agent may read it without asking. Item text is cleaned before an agent reads it.

**Limits →** Plain-language instructions in a title survive cleaning: [T-1](../THREATS.md#t-1), [T-4](../THREATS.md#t-4), [T-55](../THREATS.md#t-55).

### Fields an agent can request

An agent can ask for one field or a linked set. A set needs your approval of the whole list, up to four by default and at most six for named agents. A reference follows the stricter settings for the two fields. A [command](#commands-with-your-keys) can receive a whole stage's values.

**Limits →** A variable holding `{PASSWORD}` carries that password under its own name: [T-8](../THREATS.md#t-8), [T-53](../THREATS.md#t-53), [T-56](../THREATS.md#t-56).

### Values you type in keypaste

Type a missing value in keypaste. It goes into your vault. The reply tells the agent where you saved it and leaves out the value. Your settings decide whether the agent can get it later. A command you allow can show it to the agent. If the agent supplies a key, keypaste saves it only as you allow and marks where it came from.

New in 1.0.1.

**Limits →** The command it goes into can send it anywhere: [T-54](../THREATS.md#t-54), [T-77](../THREATS.md#t-77), [T-79](../THREATS.md#t-79).

## Projects and folders

### Protected stages

A stage named `prod`, `production`, `prod-…` or `production-…` asks as any other until you set it apart, has a row of its own in Agents, and never shares values with another stage.

**Limits →** A stage is protected only by its name: [T-38](../THREATS.md#t-38), [T-66](../THREATS.md#t-66), [T-78](../THREATS.md#t-78).

### References, not values

A `kp://` reference names a value and never holds it, and importing a `.env` is checked first.

**Limits →** Deleting `.env` doesn't remove it from git history or backups: [T-64](../THREATS.md#t-64).

### Commands with your keys

An agent can ask to run one command with keys in its environment. Your rules decide whether it needs to ask you. keypaste tries to remove the values from the output it returns.

**Limits →** An approved command can still leak a value its scrubber misses: [T-30](../THREATS.md#t-30), [T-34](../THREATS.md#t-34), [T-35](../THREATS.md#t-35).

## Your vault

### Tamper-evident audit log

The app logs requests before giving agents or browsers item names or credentials. Direct commands that only list names, and some browser checks, can leave no record. [Interrupted waits or failed writes](audit-log.md#limits-of-the-log) can leave a refusal missing or duplicated.

**Limits →** The vault's last verified checkpoint can't detect a cut after it. See [T-5](../THREATS.md#t-5), [T-6](../THREATS.md#t-6), [T-16](../THREATS.md#t-16).

### Your master password stays in keypaste

You type your master password only into keypaste or a command you ran. An agent can bring up the unlock screen, but its password field takes no input until you press Unlock.

**Limits →** A program running as you can bring the unlock screen forward and put its own words on it: [T-7](../THREATS.md#t-7), [T-10](../THREATS.md#t-10), [T-81](../THREATS.md#t-81).

### Locks and clears on its own

The vault locks when idle. You can't turn the idle lock off. In 1.1.0 it also locks by default when the computer sleeps or the screen locks. On Linux the desktop must report the screen lock. By default keypaste tries to clear protected copies after 15 seconds. keypaste asks clipboard managers to skip them. A revealed value hides again after a minute. You can change both times in Settings › Locking and privacy.

**Limits →** Nothing stops another program reading the clipboard during those seconds: [T-19](../THREATS.md#t-19), [T-23](../THREATS.md#t-23), [T-25](../THREATS.md#t-25), [T-44](../THREATS.md#t-44).

### A standard KeePass file

keypaste writes an encrypted KeePass file (KDBX4). New vaults use Argon2d to derive the encryption key. A vault from another app can keep its original key settings. keypaste reopens the encrypted bytes in memory before saving. Several edits can share a backup. A key file or YubiKey can add a second factor.

**Limits →** A copied vault is only as strong as its passphrase: [T-20](../THREATS.md#t-20), [T-26](../THREATS.md#t-26), [T-37](../THREATS.md#t-37).

## Browser

### Pick-to-fill

Click in a login field to choose from the list. With extension 1.1.0, the icon, shortcut or browser menu can [fill the only match](browser-fill.md#3-fill-a-login) directly. Only visible fields fill. On the same site you can [continue a sign-in](browser-fill.md#5-a-sign-in-split-across-pages) for two minutes after each fill.

**Limits →** keypaste takes the extension's word about which page asks and which fill you requested. See [T-48](../THREATS.md#t-48), [T-58](../THREATS.md#t-58), [T-59](../THREATS.md#t-59), [T-60](../THREATS.md#t-60), [T-68](../THREATS.md#t-68), [T-69](../THREATS.md#t-69), [T-80](../THREATS.md#t-80).

## Sharing and updates

### Encrypted share links

keypaste encrypts the item on your computer. The link expires and has a view limit. The app starts without a passphrase. The command generates one by default. Send the passphrase separately from the link.

**Limits →** Who sent and opened a link is keypaste.com's word, not signed: [T-33](../THREATS.md#t-33), [T-62](../THREATS.md#t-62).

### Verifiable downloads and updates

Every release has checksums and a build attestation. The updater checks the download's checksum. On macOS and Windows it also checks the signer. It installs a newer version when you choose Update now or, if you turn on automatic installation, when you quit at least 48 hours after it found the update.

**Limits →** Builds aren't reproducible, and Linux binaries are unsigned: [T-9](../THREATS.md#t-9), [T-21](../THREATS.md#t-21), [T-67](../THREATS.md#t-67).

## What's yours to do

keypaste can't control an agent's shell. An agent's commands run as you, so unconfined they could rewrite the AI tool's configuration, replace the `keypaste` it starts, or read another program's environment.

- Turn on your AI tool's sandbox, and don't use modes that skip it ([Sandbox your AI tool](developers/sandbox-your-ai-tool.md)).
- Treat a released value as the AI tool's, and its model provider's. Rotate a credential at its provider when that matters; locking keypaste doesn't take a value back.
- Read an agent's reason as a claim, and allow only what you expected.

## Next steps

- [How approvals work](developers/how-approvals-work.md)
- [Set what each agent gets](developers/set-what-each-agent-gets.md)
- [KeePass and AI agents](keepass-and-agents.md)
