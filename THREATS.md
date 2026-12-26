# Threat model

What keypaste protects, from whom, and what stays true after each mitigation. [SECURITY](SECURITY.md) holds the [security laws](SECURITY.md#security-laws), which govern this model, and the reporting policy. Tests name the threat they hold: `git grep -nw T-5 -- tests scripts` finds T-5's.

## Assumptions and scope

The model covers every surface that exists: the vault, the `keypaste` CLI, the bridge an AI tool starts (`keypaste mcp`), the approver, the desktop app, the browser relay and extension, share links and setup. Planned surfaces, such as an end-to-end-encrypted cloud vault and team projects, get no guarantee until they exist. A threat marked "planned surface" is written ahead of its surface; see Status under Terms.

1. **The person's OS account is the trust boundary.** A same-user process can read memory, keystrokes and files, and write any file the account owns. It is outside keypaste's protection; entries say where such a process gains something specific.
2. **Whoever starts the bridge chooses its arguments**: `--expose`, `--client-label` and the vault. They constrain a connected client, not that process (T-14).
3. **KDBX4 and Argon2 are the cryptographic boundary.** keypaste implements no cryptography of its own (security law 6).
4. **An agent's label is the agent's own claim.** keypaste names an agent in a prompt and in the log by the label it states and can't check it (T-3, T-36).
5. **A tool's sandbox is the tool's to enforce.** Where keypaste writes an AI tool's sandbox settings, with the person's consent, the tool enforces them. keypaste does not claim to contain a same-user process and never starts agents or projects on its own (security law 13). Today keypaste writes no tool's sandbox settings.

Out of scope: same-user attackers reading unlocked memory, audit records and keystrokes (T-18, T-19, T-20), and what a client does with what it was given.

## Terms

- **Approver**: the keypaste app, answering agents for each vault it has unlocked; `keypaste approve` (`keypaste agent` in `v0.3.0`) answered too until 1.0.1 removed it. The code calls it the owner. A vault is open in one app at a time (T-29).
- **Bridge**: `keypaste mcp`, which an AI tool starts. It holds no vault and forwards requests to the approver.
- **Agents' rules**: this computer's rules for each vault, in `~/.keypaste/agents/<vault>.toml`. For each category of value (password, custom field, project variable, card value, identity value, one-time code, notes, attachment) they say Ask, Allow or Block, for every agent and per agent, and whether each agent may run commands. Unreleased: they say Ask, Allow or Block for each field type, or every type, for every agent or one, in this vault or every one and in one project or every item, carry a format version of their own, and record the type this computer last saw for each field. `v0.3.0` uses a user-written `policy.toml` instead.
- **Unasked release**: a value released under an Allow, with no prompt.
- **Same-user process**: any program running as the person's own account.
- **Threat IDs** are permanent and grouped below by surface. T-45, T-46, T-47, T-61, T-74 and T-89 are retired.
- **Status**: `v0.3.0` means the published CLI and bridge have the mitigation. *1.0.0* means the published 1.0.0 has it, which includes all of the desktop app. *1.0.1* means the published 1.0.1 has it. *1.0.2* means the published 1.0.2 has it. *Next extension* means keypaste 1.0.1 or 1.0.2 has its side, which takes effect only with the browser extension's next store version. *Unreleased* means only the source on `main` after 1.0.2 has it, headed for the next release. *Planned surface* means no release has it; the entry is written ahead of the surface. [RELEASE](docs/RELEASE.md) defines the states. An entry states what is true of the build, marking in place only what no release has yet (Unreleased, Next extension); its Status line says which release has each part, and [CHANGELOG](CHANGELOG.md) records what changed in each release.

## Assets

| Asset | Threats |
|---|---|
| Secret values: passwords, custom fields, project variables, one-time codes, attachments, generated passwords | T-4, T-8, T-12 to T-14, T-18, T-19, T-25, T-30, T-31, T-35, T-38, T-56, T-64, T-65, T-66, T-71, T-73 to T-79, T-82, T-83, T-86 to T-88, T-91 |
| The master password and the vault's other factors: key file, YubiKey, the copy quick unlock keeps | T-7, T-20, T-22, T-27, T-28, T-37, T-44 |
| Item titles, sites and how items connect | T-1, T-4, T-24, T-55, T-72 |
| The person's decision at a prompt | T-2, T-11, T-41, T-56, T-81, T-85 |
| The audit log as evidence | T-5, T-6, T-16, T-53 |
| Agents' rules, and the folders this computer allowed | T-3, T-15, T-36, T-41, T-76, T-82, T-85, T-86 |
| The vault's contents and its newest state | T-26, T-29, T-43, T-54, T-57, T-79, T-90 |
| Logins released to or saved from a browser, and browser pairings | T-48 to T-50, T-58 to T-60, T-68 to T-70, T-80 |
| Share links, launch passes and the keypaste account, and the withdrawn scoped tokens | T-32 to T-34, T-42, T-62 |
| That a download is its tagged source, and an update the developer's | T-9, T-21, T-67 |
| The vault's reach for a program installed beside keypaste | T-84 |

## Adversaries

| Adversary | What it can do | Threats |
|---|---|---|
| The model, and the agent it drives | Compose requests from attacker-written context, write a request's reason, use every tool its bridge offers, and with a shell run `keypaste` itself | T-2, T-4, T-8, T-11, T-35, T-41, T-43, T-54 to T-57, T-65, T-79, T-83, T-85 |
| Anyone who can write the vault | Plant titles, fields, tags and values through a shared, synced or KeePassXC-edited copy | T-1, T-13, T-43 |
| An impersonating MCP client | Start the bridge under any name or label | T-3, T-14, T-36, T-73 |
| A same-user process | Everything in assumption 1 | T-14, T-15, T-30, T-34, T-42, T-48, T-50, T-62, T-63, T-68, T-69, T-81, T-82 |
| Another local user | Bind or pre-create the approver's pipe | T-10, T-29 |
| Someone holding a copy of the vault | Guess its password offline | T-20, T-27, T-37 |
| Someone at or watching the screen | Walk up, look, record, read notifications, scroll back in a terminal | T-23, T-25, T-51, T-91 |
| A web page | Pose as an item's site, trick a click, propose a save, draw a lookalike bar or unlock, frame another site's sign-in | T-58, T-59, T-68, T-69, T-80 |
| The supply chain | A compromised dependency, Actions runner, extension, store account, share host, download origin, bundled site library or a closed program installed beside keypaste | T-9, T-21, T-33, T-60, T-67, T-68, T-70, T-84 |
| No attacker | Edits, syncs, merges, cultures and duplicate titles | T-28, T-52, T-53, T-64 |

## Trust boundaries

| Party | Trust | Boundary |
|---|---|---|
| Person at the keyboard | Trusted | Authorizes releases. |
| `keypaste` CLI and bridge code | Trusted | Open source and auditable under security law 8. |
| Vault file | Trusted at rest | KDBX4 gives integrity and confidentiality; item text stays untrusted (T-1). |
| MCP client | Semi-trusted, unauthenticated | Starts the bridge and supplies an unverified identity (T-3). |
| Browser and keypaste's extension | Semi-trusted, unauthenticated | Start the relay under an extension identity any local process can name, and pair only once the person confirms the extension's code (T-48, T-50). |
| Model | Untrusted | Can compose requests from attacker-written context. |
| Item titles, group paths and a request's `reason` | Untrusted data | Cannot instruct keypaste (T-1, T-2). |
| Agents' rules, `agents/<vault>.toml` | Trusted only while sealed | Anything unsealed reads as the defaults, which ask about every value (T-15). |
| The person's OS account, and the KDBX and Argon2 libraries | Relied on; the libraries are mature and audited (law 6) | Correct operation, and discretion over what the account runs. The person owns the vault file. |
| Sync tools and backups the person chooses | Not relied on for secrecy | They hold an encrypted file and are relied on only for keeping it. |
| The keypaste account, today for share links (T-62) | Relied on, with limits | keypaste's service keeps the email address and token and is relied on to keep them private and to stay available. |
| An agent and its model provider, after a release | Not relied on | A released value is the recipient's. Nothing takes it back (T-12). |
| A web page after a fill | Untrusted | The page and the extension hold a filled password (T-60). |
| Share links | Mixed | The service holds ciphertext it can't read, since the link's key never reaches it. It is relied on to keep the metadata it holds private. The link holder is trusted by the sender (T-33). |
| keypaste as publisher: updates and releases | Relied on, until builds can be checked | An update could ship code that reads future vaults, so the publisher is relied on not to (T-21, T-67). |

An agent lists the item titles its bridge's `--expose` reaches and asks for a field, an attachment, a linked set (T-56), a run (T-35), a save (T-54) or an item change (T-57). The approver re-checks each request, decides it by the field's category and records it before replying. A Blocked category is refused unasked, an Allowed one released unasked, and an Ask one put to the person. No agent request can make a master-password prompt appear (T-7). A lock withdraws waiting requests but does not revoke values already delivered.

## Agent requests and prompts

### T-1 — Prompt injection through item names

**Threat.** Anyone who can write the vault puts instructions in item titles, field names or tags for the model or the person to read.

**Mitigation.** Every displayed title, field name and tag is sanitized: control, format and markup characters become spaces, titles are capped at 128 characters, and altered text is marked. Listings carry no values, wrap titles in data banners, and drop whole items past 64 KiB, saying so. keypaste never executes item text, and `project import` imports only env-named keys.

**Limit.** Plain-language instructions survive, and there is no phrase blocklist, because paraphrases bypass it. One large title can crowd others out of a listing; `keypaste ls` still works.

**Status.** `v0.3.0`; field and tag names 1.0.0.

**Protected by.** [What agents see](docs/security-features.md#what-agents-see).

### T-2 — Prompt injection through the agent's stated reason

**Threat.** The model writes `request_credential`'s free-text `reason` to persuade the person, redraw the prompt or shape the record of why a value was asked for.

**Mitigation.** A reason over 2000 characters is refused, and the prompt strips control, newline and bidi characters, shows at most 400, and labels the rest as the agent's words in a fixed box. The prompt opens with nothing focused, and Return or Space presses only the focused button; on an allow it works only a second after the prompt gained focus, so a stray keystroke answers nothing, and an allow, clicked or invoked, counts only once the prompt has had focus for 0.3 seconds (T-11). The audit line keeps a 200-character sanitized excerpt, the length and a SHA-256 of the raw text.

**Limit.** A sanitized reason can still persuade, and nothing judges whether it is honest. Sanitizing does not detect sensitive text an agent put in its arguments.

**Status.** `v0.3.0` for the terminal prompt and audit excerpt; desktop prompts 1.0.0.

**Protected by.** [Approval prompts](docs/security-features.md#approval-prompts).

### T-3 — Confused deputy: a malicious or impersonating client

**Threat.** A local process starts the bridge claiming to be another client, such as `claude-code`, to be credited as that agent and get its settings.

**Mitigation.** The client's own name authorizes nothing, and the label is the agent's own claim, which keypaste names it by in the prompt and the log; the `--client-label` that `setup` or Connect writes selects the agent's rules, and a bridge with no label gets only Every agent's rules, no Always allow of either length, until the vault locks or until removed, and no run, even while Every agent's run is on; an Always allow answered on a prompt that offered none is a refusal. No tool lets an agent change its rules. The prompt names the agent as it names itself, and the app keypaste read that name in.

**Limit.** Whoever starts the bridge chooses the label, exposure and vault, so a label is no authentication (T-14, T-36). keypaste can't check an agent's name: a same-user process can start the real tool with its own configuration or run its installed script, so the prompt marks no caller as verified.

**Status.** `v0.3.0` (the label selects `policy.toml` rules); per-agent rules, Always allow and run 1.0.0; no Verified mark, Always allow until the vault locks and Every agent's run 1.0.1.

### T-4 — Over-exposure of the listing surface

**Threat.** A connected agent tries to see or reach more items than intended: titles can reveal banks, employers and recovery accounts, and a wider view brings more values into an Allow's reach.

**Mitigation.** An agent sees only what its bridge's `--expose` reaches (`**` as `keypaste setup` and Connect register it, otherwise `tag:env:*`; `setup` takes no narrower `--expose`, and one an earlier `setup` wrote holds until `setup` is run again): titles, groups, tags, Website and, unless Every agent hides it, the username. Every other value is decided by its category, unreleased by its field type, no listing or search argument widens the view, and the approver re-checks every request. With several vaults open, a bridge reaches only the vaults its `--vault` names, or with `--all-vaults` those of the local account (T-63).

**Limit.** A wide view with a category set to Allow releases every such value unasked; `--expose "**"` reaches every item whole. A variable naming another field by placeholder carries that field out (T-8). An agent with a shell can test whether a guessed path names an item, beyond its `--expose`, by asking the app from a terminal (T-43).

**Status.** `v0.3.0` for place patterns; tag selectors, setup's `**` and the visibility switches 1.0.0; setup without `--expose` 1.0.1; the terminal's item lookup (T-43) unreleased.

**Protected by.** [What agents see](docs/security-features.md#what-agents-see).

### T-8 — Only the requested field leaves, and only on one path

**Threat.** An agent asks for more than one field, a field it should never get, or a value carrying other fields inside it.

**Mitigation.** Listing, search and credential replies are separate message kinds, and a credential reply carries one field, or the linked set the person allowed (T-56). One-time-code seeds are refused before anything is read, passkey fields are always Blocked, and `totp` releases only the current code. KeePass 2's HOTP seed fields (`HmacOtp-*`) are seeds too, refused and hidden as TOTP seeds are. Placeholders fill only from the same item's releasable fields and its unprotected fields that keypaste's templates write for values that are not secret, such as a database's Host, Port and Database, and a value past its limits is refused whole, never truncated.

Unreleased: the field's type decides, not its name. A field typed One-time code, whatever its name, gives only its current code, and a Private key or a Passkey gives nothing, unless a rule naming that type, confirmed in the app, lets the stored value leave; a rule for every type never does. Every path that reads a value now goes through the type's release form: an agent's request, listing and suggestions, a run and the shell hook, `kp://` references, `{S:}` placeholders, auto-type, the browser relay's code fill, share links, a project's export and `.env` copy, and `get` and `show --reveal`. A field with no type, or a type the build doesn't know, counts as Secret. A placeholder on an agent's request, a run or a share link never fills in another item's value through a reference, so such a value is refused (T-88).

**Limit.** A variable holding `{PASSWORD}` gives the password, under the variable's name, to whoever may get the variable. An unprotected field with one of those names that holds a secret anyway, as an imported item's may, leaves inside a variable that names it; protecting the field stops that. A run resolves references before its prompt, so a denial does not mean nothing was read (T-18). A one-time code with the password lets an agent sign in as the person within that period. A device still on keypaste 1.0.2 or earlier releases setup keys, private keys and passkeys under its old rules (T-86). A value composed from several items through placeholders has no rule yet that weighs each source, so it is refused whole rather than released under the strictest.

**Status.** `v0.3.0` for one field per release and oversized values; custom fields, codes, placeholders and attachments 1.0.0; HOTP seeds refused 1.0.1; unprotected template fields in a variable, release forms by type and refusing composed values unreleased.

**Protected by.** [One field per release](docs/security-features.md#one-field-per-release).

### T-88 — A reference reaches another item's value

**Threat.** A field whose value is a reference, KeePass's `{REF:…}` or a `kp:///` item reference, gives an agent, a run or a share link another item's value under the referring item's rule, exposure or project, so the reference carries a value past what its source allows.

**Mitigation.** A reference gives its source's value under the source's type and rule, as one credential: a one-time code's current code, a Private key nothing. An agent's request is decided as the source, through a bridge that must reach both items, in one prompt naming both fields, and the audit line names both. A reference is followed up to 10 steps; a missing source, a loop, a reference by title or text, or one naming no single item is refused, never given as its text. A linked set and a value prompt's suggestion refuse a reference, and a placeholder on an agent's request, a run or a share link never fills in a reference's source, so a value reaching another item that way is refused. keypaste writes a reference to a standard field as `{REF:<T|U|P|A|N>@I:<UUID>}`, as KeePassXC does, and to a custom field as `kp:///<group>/<title>?id=<UUID>#<field>`. A field typed Reference whose value another program replaced with a plain one is guessed again, safe-first.

**Limit.** Browser fill, auto-type, the person's own copy and show follow a reference to its source, under the source's release form, a browser fill only by the source's ID. A share link seals the source's value under the source's type, so the recipient gets that value, not a reference. Whoever can edit the vault can point a reference at another item, as they could edit the value itself.

**Status.** Unreleased.

**Protected by.** [One field per release](docs/security-features.md#one-field-per-release).

### T-11 — Prompt fatigue, and clicking yes to make it stop

**Threat.** A retrying or malicious client floods the person with prompts, or a click aimed elsewhere lands on Allow, so approval stops being a deliberate act.

**Mitigation.** One card shows at a time across every open vault. A refusal starts a 60-second cooldown for each field it covered, and a card denies after 45 seconds. On the desktop an allow, a click or a screen reader's invoke, counts only once the card has had focus for 0.3 seconds, counted from its activation: one on a card without focus, or one as it appears, only brings it forward. Unreleased for the invoke, which on Windows moves the focus to the button and so activates the card just before it runs (`CardForegroundTests`). Keys wait a second after it gains focus. The search shortcut and Show the prompt bring a waiting card forward with nothing focused, its keys disarmed for a second again. Linked sets, saves and item changes share the line and the cooldown. A refusal holds that agent's next request for a value back whatever it names, and a name the person denied is refused unasked until the vault locks (T-77). A request to a locked vault waits as a row that asks nothing, and joins the line only after the unlock; at most three rows wait per requester and twelve in all, and the rest are refused as busy.

Unreleased: every request that asks the person waits in one line, agents' requests, terminal edits, `keypaste run --session` and a paired browser's alike, at most twelve in all and three per asker, counting each agent, every terminal's edits, every `keypaste run` and every browser as one asker; the rest are refused as `BUSY`, so a looping client holds at most three places. The shell hook never waits: while any card is up its load is refused, and it asks again at the terminal's next prompt. A browser's request goes ahead of the requests that have not had their turn, since a page waits on it. The card shows its place in the line and lets the person step through it. A request's 45 seconds start on its turn, the first time its card shows, and do not pause when the person steps away, so no request is held open longer than its own window once seen, and time spent waiting behind others never counts against it. A card stepped to arms again, as one that just opened does. A screen reader's press on an allow while the card is not in front, as VoiceOver's is, whose focus does not move the window's, brings the card forward and answers nothing; a press once it is in front answers. After an answer the line's front shows. The app tells the bridge, the CLI and the browser relay each request's place as it changes, and each waits for the longest windows of the cards ahead of it and its own, plus 15 seconds, so a request far back is not given up on while one near the front of an app that stopped answering is not held for the whole line. A card whose request ran out of time or whose asker gave up stays up, stating that nothing was given, until dismissed, so the next card never appears under a click aimed at it; a lock takes it down. A card's window title names its kind of request only, never a vault, item or agent, because the system's window lists and other programs read titles; the card itself names the item's vault when several vaults are open.

Unreleased: while another program's save to a vault waits to be reloaded or merged, a request about that vault asks nothing and waits, not in the line of cards but among the rows that wait for a locked vault, whose limits it shares: three rows per requester and twelve in all, for both kinds together, the rest refused as `BUSY`. A request waits there 45 seconds in all, however often the file is saved again, and is then refused as `vault-changed`. After the reload it is decided from the start on the reloaded vault, and joins the line of cards if it asks. A request that reached a person before the reload is refused, not asked again, and so is a browser's fill or one-time code the reload overtakes. The shell hook never waits there either: it says once that it loaded nothing, and records nothing more until the vault is reloaded or saved.

**Limit.** There is no cap across different items: twelve requests can mean twelve cards in a row. The pause is Block, or turning an agent's run off ([approvals](docs/approvals.md#when-you-say-no)). Unreleased: an expired card holds the line until it is dismissed, so a request behind it can reach its wait and be refused unanswered while nobody is at the screen. A person stepping through the line starts each card's window as they reach it. A bridge, CLI or browser relay from an earlier version ignores the place it is told and gives up at its old bound.

**Status.** `v0.3.0` for one prompt at a time, `BUSY` and the cooldown; the per-agent queue and the desktop's focus rule and key arming 1.0.0; the held next request and denied names 1.0.1; "1 of 3" and rows for a locked vault 1.0.2; the one line for every asker, its arrows, the window starting on each request's turn, the place told to whoever waits, expired cards, titles that name no vault and waiting while another program's save awaits its reload unreleased, tested in `WaitingTurnTests`, `WaitingLineTests`, `LineWaitsTests`, `ApproverConnectionTests`, `PromptQueueTests`, `SessionAuthorityMergeTests` and `WaitingToUnlockTests`.

**Protected by.** [Approval prompts](docs/security-features.md#approval-prompts).

### T-53 — What two items of one name did is recorded under the name they share

**Threat.** No attacker: KeePass allows two items with one title in one group, so a release, share or audit line may not say which item it concerned.

**Mitigation.** The desktop acts on items by UUID, and share and credential lines name it. An agent's request that several visible items answer to becomes a picker showing each one's title, group, username and Website, with none picked. A run, a terminal verb or a picker over nine items is refused instead.

**Limit.** Lines written before lines named UUIDs give only the path, and count for neither item.

**Status.** 1.0.0.

**Protected by.** [One field per release](docs/security-features.md#one-field-per-release).

### T-54 — An agent asks the person to save a value

**Threat.** An agent uses `request_save` to have a value saved where it names, so the vault holds a credential the person would not keep, or a working value is replaced.

**Mitigation.** The person enters the value and saves with Save, a click once the prompt has had focus for 0.3 seconds or Return after a second, and a replace needs confirmation. The agent learns only whether and where it was saved, and the line never holds the value. A place outside the bridge's view is refused unasked (T-4).

`request_value` asks for a value by what it is for, and one the vault does not hold is typed in keypaste's prompt, where a save, a link and another stage's value are each asked every time and never covered by an Always allow; the agent is told saved, linked or used once, and a `kp://` reference when saved, never the value (T-77, T-78). `request_save` also takes a value the agent holds, such as a key it just created: the person sees it masked with Reveal, chooses where it is saved, and saves it or not, asked every time and never under a rule or an Always allow; the field records that the agent supplied it, and the agent is told only where it was saved and, for a project's variable, its reference, never the value back (T-79).

**Limit.** A persuaded person has stored the value, and the agent's later request for it meets its category's setting. A crash between the line and the save records a value the vault does not hold.

**Status.** 1.0.0; `request_value` and supplied values 1.0.1.

**Protected by.** [Values stay out of the chat](docs/security-features.md#values-stay-out-of-the-chat).

### T-77 — An agent fishes for values through missing-value asks

**Threat.** An agent, or a prompt injected into it, asks for values the vault does not hold, so the person types a secret where the agent can read it (OWASP's agentic top ten, ASI09, human-agent trust exploitation), names a variable that sounds routine to collect a real credential, or asks again and again until a tired person answers.

**Mitigation.** A value is typed only in keypaste's own prompt, never in the conversation, and never reaches the agent: Use once puts it into one command the agent then starts with the `run` tool, within 2 minutes, for that agent's name, project, stage and variable only, and keypaste keeps nothing; a save or a link writes the vault and tells the agent only that, with a reference. Use once is offered only to an agent with a name that may run commands, through a bridge started with `--allow-run`, and a run's output is scrubbed of the value as of every value it injects (T-35). The prompt leads with the agent, project, stage and variable, and sets the agent's words apart as its own; nothing in it is filled in by the agent; it opens with nothing focused, Return answers nothing until the person clicks or Tabs to a control, and then presses only the focused button, or, in the value field, Use once. Values the vault holds under other names that the request likely means, by the variable's words against item titles, field names and websites, are listed in the person's prompt by item and field, never by value, at most three, each with what its field records, typed for or supplied by an agent, and a login of a site the variable names first, saying plainly that Use this gives the agent its password; the agent's words never rank or add one. Use this releases the value once as an approved request for that field is, nothing being copied: by the item's ID, from the saved file with placeholders filled, the bridge's reach, a Block and a protected stage checked again after the click, its `request_value` line naming the item's ID and its `request_credential` line the field released. Matching reads every item whether or not anything matches, never offers a TOTP or HOTP seed, a passkey's field or anything a request may not name, skips a protected stage's items, what the bridge can't see and a category Blocked for that agent, and runs for no protected stage; the agent's reply is the same, byte for byte, whether or not anything was listed. The prompt waits on the person either way, so the time to a reply tells the agent nothing either. The category's Block refuses without a prompt. One prompt at a time, 45 seconds, a refusal holding that agent's next request for a value back 60 seconds whatever it names, and a name the person denied refused without a prompt for that agent until the vault locks, each refusal logged and none shown. `keypaste run` is one requester whatever its command and folder, so a script starting runs is held the same way: a refusal holds the next run's question back 60 seconds, and a denied name is refused unasked for every run until the vault locks. A value the person types and saves at an agent's request, through `request_value` or `request_save`, is marked on its item with that agent and the day, never the value: that agent's every later request for the field is asked, whatever an Always allow or a rule says, its prompt saying the person typed it for that agent, and when; other agents follow their rules, and a change to the value ends the mark. Activity's Let it ask again ends one such denial, for the requester its line records, never the name the requester gave itself. Every request, answer, save and link is logged before the reply, its origin `typed by the person`, never the value.

**Limit.** A person who believes the agent can still type a real secret into Use once or Save; the command the agent starts with it can send it anywhere, as any run can (T-35), and a saved value the person allows on a later prompt is the agent's like any release. The mark is bound to the agent's name, so another bridge with the same `--client-label` is asked too, and an unnamed bridge's mark covers every unnamed bridge; another agent gets the value under its own rules. A value held for Use once is bound to the agent's name, not its bridge: another bridge started with the same `--client-label`, or a same-user process speaking as it (T-3, T-73), can take it with its own run within the 2 minutes, though that run is still asked. Suggestions match words, so a login named unlike its site is not listed or marked; a person who chooses Use this on a login gives the agent that password, as an Allow once would, however plainly the row says so. An agent can ask once for each name it invents, and an unnamed bridge's refusals are held per connection. A run or the shell hook asks the same prompt for a variable its folder's file names and the stage lacks, and a script can start a run.

**Status.** 1.0.1.

**Protected by.** [Values stay out of the chat](docs/security-features.md#values-stay-out-of-the-chat).

### T-79 — An agent plants a value it supplies

**Threat.** An agent, or a prompt injected into it, hands over a value through `request_save` that the attacker chose, such as an API key on the attacker's own account, so the person's code sends its traffic and data to the attacker; or it replaces a working value with that one; or it repeats a value the person typed to it, so a secret a model has seen is kept as if it were clean.

**Mitigation.** Nothing is saved without the person: the prompt asks first, shows the value masked with Reveal so they can check it is the one they expect, names where it goes, and cannot be answered Save without showing that the value will be marked as supplied by the agent and should be rotated. Save works once the prompt is armed and only by a click or by Return or Space on a focused Save, never by a Return with nothing focused; a replace needs its own confirmation, which names the field and when its value last changed, and by whom where the vault records it, never the old value, and keeps the old value in the item's history; and the prompt is asked every time, never under a rule or an Always allow. The saved field records who supplied it and when, with a salted check of the value and never the value itself; the item marks the field as supplied by that agent, with the date, until the value changes, here or in another app, and the audit line names the origin. A clash picker opens with the value the person entered most recently chosen, judged by its item's last change, never an item whose value an agent supplied, which is often the newest change, nor one dated in the future, and with none chosen when every item holds an agent's value; nothing is focused, so a habitual Return answers nothing and Use takes a click, and it marks each item's origin (T-13). The agent is told only where the value went and, for a project's variable, its `kp://` reference, never the value back, and the tool's description tells it never to send a value the person typed.

**Limit.** A person who saves without checking keeps the attacker's value, and keypaste cannot tell whose account a key belongs to. The origin is the name the agent gave itself, which keypaste can't check (T-3). A value saved once by the person and then supplied again by the agent with the same text carries the agent's mark. The mark stops showing once the value changes, so a value an agent supplied and the person later restored by hand looks clean.

**Status.** 1.0.1.

**Protected by.** [Values stay out of the chat](docs/security-features.md#values-stay-out-of-the-chat).

### T-83 — A rotation left half done

**Threat.** An agent rotates a credential in steps: it creates a new key at the service, hands it over to be saved, and has the old one removed. A failure, a refusal or a crash between steps leaves the service holding a new key the vault lacks, or the vault holding an old key the service has revoked, so the person is locked out or an unsaved key lives only in the agent's context.

**Mitigation.** Each step is its own request: a value release follows its category's rule, and a hand-over or an item change is asked every time. A handed-over value is saved only on the person's answer and marked as supplied by that agent with a reminder to rotate it, a replace keeps the old value in the item's history, and each step is logged before it is made (T-54, T-79). Nothing deletes for good an item the agent did not create (T-57).

**Limit.** keypaste has no rotation tool and can't see the service. Nothing ties the steps together, so a half-done rotation looks like a few ordinary requests and is the person's to notice and finish. The old value in history is the way back if the service still accepts it.

**Status.** Planned surface for a rotation tool; the steps exist today as ordinary requests, 1.0.1.

**Protected by.** [Values stay out of the chat](docs/security-features.md#values-stay-out-of-the-chat).

### T-55 — A search maps the person's infrastructure

**Threat.** An agent, or its model's provider, uses `find_access` to learn which hosts, accounts, projects and references go together.

**Mitigation.** A search reaches only the bridge's `--expose`, applied to every item and both ends of every link, and a reply holds at most 25 items. An origin is the Website's scheme, host and port, never its path. Hosts and references is off by default, a referenced value is never read, and every search is recorded (T-6).

**Limit.** Under `--expose "**"`, repeated searches can name every host, username and shared project, and with hosts and references on, every `Host` field and reference. Reading references decrypts every field of each item into the approver's memory.

**Status.** 1.0.0.

**Protected by.** [What agents see](docs/security-features.md#what-agents-see).

### T-56 — A linked set rides one approval

**Threat.** An agent uses `request_linked_set` to bundle a field it should not get with ones the person expects, so one approval carries it.

**Mitigation.** A set names two to four fields of one item and of items `find_access` links to it within the view; anything else, or any Blocked or recently refused field, refuses the whole set unasked. Otherwise the person is asked every time, in a prompt naming every item and field, with only Deny and Allow once. The fields are read, sent and recorded together, or the set is refused.

**Limit.** Four fields at once may be read less carefully than one. A link says items share a site, project, account or reference, not that they belong to one task. A rule that releases a set once the person has seen its full list is permitted by law 2 and not built; a field added later would ask again.

**Status.** 1.0.0.

**Protected by.** [One field per release](docs/security-features.md#one-field-per-release).

### T-57 — An agent changes an item

**Threat.** An agent uses `request_item_change` to persuade the person to trash, expire or delete the wrong item, or toggles the `needs-update` tag to mislabel an item or hide a stale-item warning.

**Mitigation.** A move to Trash, an expiry or a delete is asked every time, never covered by a rule, and stated in keypaste's words beside the agent's reason. A delete for good is refused unless keypaste's `keypaste.agent-created` mark, or the `acaf.agent-created` one keypaste 1.0.0 wrote, shows an approved save under the asking label created the item. The `needs-update` tag changes unasked at most once a minute per item, and every change is recorded before it is saved (T-6).

**Limit.** A rule for these changes is permitted and not built; today each is asked every time. A persuaded person has made the change, and nothing undoes a delete for good. Labels are unauthenticated, so a bridge under the creating agent's label may delete what that agent created (T-3). An agent can hide a stale-item warning by removing the tag, though each change is logged and kept in the item's history.

**Status.** 1.0.0.

**Protected by.** [Approval prompts](docs/security-features.md#approval-prompts).

## Allow and rules

### T-12 — A standing approval used under a reason nobody read

**Threat.** A client asks under an Allow, for any purpose it states, for every value of that category, unreleased of that type, and for any item's Website and username.

**Mitigation.** An Allow is a rule, a standing setting that holds until the person removes it and applies only while the vault is unlocked. It takes effect only once the person confirms in the app that every value of the category will go to every agent unasked. Each unasked release is recorded as `allowed`, with the reason's excerpt and hash. A linked set and a value in a protected stage (an item tagged `prod`, `production`, `prod-…` or `production-…`) are asked every time, as no rule releases a set today (T-30, T-38, T-56). A rule that can't be read or checked denies (T-15).

**Limit.** Nobody reads the reason before an unasked release, and reasons are not judged. An untagged item follows its category's Allow, and Websites and shown usernames always leave unasked. Unreleased: Text, URL, Email, Date and Checkbox are Allow by default (law 2), so every value of those types, usernames included, leaves unasked and logged until a rule says otherwise; a rule that releases more without asking takes effect only once the person confirms it in the app. Nothing revokes a released credential at its issuer. A grant that ends by a count of uses or a length of time is permitted by the laws and not built.

**Status.** 1.0.0; `v0.3.0` releases unasked under `policy.toml` rules, recorded as `policy`.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

### T-13 — An Allow covers a kind of value, not the values you pictured

**Threat.** Something changes the vault after the person set a rule (a new field, a tag, a move, a sync or a merge), so the rule covers values the person never pictured.

**Mitigation.** A field's category comes from its standard place, the item's project tag or the item's kind, never its name, and every unasked release names its category. The kind is the one the app shows, read by one rule: once keypaste keeps an item's kind in the file, a rule's card and identity categories follow the kept kind, not an icon or a tag another app can change; until then, they follow the kind inferred from its tags, icon and fields. Changing an item's kind in keypaste asks first when it moves fields to a category agents' rules release more freely, naming the fields and the rules, and the audit log records each kind change that moves fields. On an item tagged into a project, only fields named in capitals are its variables, so a login's or card's ordinary fields never join a stage; only the project's own items, under `env/<project>`, count a lower-case name. The app warns when renaming moves items into or out of an agent's view, and a tag change made in keypaste names the stage joined.

Unreleased: the field's type decides in place of its category. A type guessed for an untyped field is safe-first: a protected or secret-looking value is never guessed a type shown in the clear, and a type shown in the clear holds only while the field keeps the value keypaste typed, so a value another program changed is decided again. A loosening type change made outside this computer's app is held to the type recorded here until confirmed (T-86).

**Limit.** A rule covers whatever values of its category exist when a request arrives. Unreleased: of its type; a value that looks plain but is secret, such as a URL carrying a token, is guessed a type released by default until the person corrects it. A pattern not ending in exactly `**` constrains the title, so `env/dev*` matches `env/devops_ROOT_TOKEN`. Nothing previews which values a rule covers, and a tag added in KeePassXC or by a merge says nothing. An item keeping no kind, such as one made in another app, takes it from its `Credit Card` or `Identity` tag, its icon, then its fields until keypaste's next save keeps it, so changing those in another app before then moves its protected fields into or out of card and identity values. Once the kind is kept, a tag or icon changed in another app no longer changes it; only Change kind in keypaste does.

A variable two items in a stage hold with different values is not refused outright; a run that needs it, an agent's, `keypaste run`'s or the shell hook's, waits on the person's pick in keypaste's prompt, which lists each item with what tells it apart, starts with none picked and takes a click on one, and the pick is kept in the project's record for that stage, so later runs use it without asking until the person changes it in Projects. Only the person picks: no tool or command lets an agent answer it, equal values resolve silently, and every pick, in the prompt, in the terminal or in Projects, is logged before the vault is saved. A tag added elsewhere that puts a second item holding the variable in the stage, with no pick yet, brings the picker up again rather than releasing either value.

**Status.** 1.0.0; `v0.3.0`'s `policy.toml` rules behave the same; the clash picker 1.0.1.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

### T-14 — An Allow is a standing grant to anything that can reach the owner

**Threat.** A same-user process starts `keypaste mcp --expose "**"` under any label or none, or speaks the pipe itself, to collect every value released unasked.

**Mitigation.** Keep categories at Ask, unreleased types, and Block what agents never need. An Always allow covers one field for one label, every run is asked (T-35), and the approver records each unasked release in its own log. A new Always allow is a grant that ends when the vault locks by default: held in the approver's memory only, it ends at that vault's lock, at quit and at any change to that agent's rules, whichever comes first, and never by a clock or a count. Agents › Every agent can make new ones a rule that lasts until removed, as every one kept before did; those stay in the rules file until removed and apply only while the vault is unlocked.

**Limit.** A person who sets a wider rule or a longer grant has chosen that exposure, and keypaste doesn't decide it for them. Such a process obtains every Allowed value except a protected stage's, and under another agent's label that agent's Allows and answers too, those lasting until the vault locks while the vault stays unlocked (T-73). The pipe admits only the account without authenticating the peer.

**Status.** 1.0.0; `v0.3.0` has the same exposure over `policy.toml`; Always allow until the vault locks 1.0.1.

**Protected by.** [Approval prompts](docs/security-features.md#approval-prompts).

### T-73 — Another bridge under the same label gets an Always allow within the unlock

**Threat.** A same-user process starts `keypaste mcp` under an agent's label while the person works with that agent, to be released the fields the person allowed that agent until the vault locks.

**Mitigation.** An Always allow until the vault locks covers one field, or one picked item, for one label, and is offered only to a labelled bridge, never for a protected item or stage, a linked set or a run. It is held in the approver's memory only, never in the rules file, and ends at that vault's lock, at quit and at any change to that agent's rules, every agent's included; locking one vault ends only that vault's. While one lasts, a strip at the app window's foot names the agent holding it, so the person sees standing access without opening Agents, and its End ends that agent's at once, leaving its saved rules, which the strip counts beside Review (unreleased). A Block and a protected item still win over it. Each release under it is logged as `until-locked` before it leaves, and each end as `until-locked-ended`, with why, which Activity shows.

**Limit.** Labels are unauthenticated (T-3), so until one of those ends, such a process gets what the person allowed under that label without a prompt, as it would under an Allow (T-14). Nothing ends it while the vault stays unlocked and the rules stay the same.

**Status.** 1.0.1.

**Protected by.** [Approval prompts](docs/security-features.md#approval-prompts).

### T-15 — Agent rules are a file any program of the person's can write

**Threat.** A same-user program writes a vault's file in `~/.keypaste/agents/`, or a synced or edited vault carries agent records, to change the agent rules.

**Mitigation.** The approver follows the file only while its seal holds: an HMAC under a key the vault keeps, which an older or copied file fails. Anything unsealed reads as the defaults (every category Ask, run off; unreleased, each type's default) and the app says so; an unreadable file refuses every request. Unreleased: the file carries its own format version, rewritten once per computer under its seal at the first open after the vault's upgrade, and a file with a newer version than the build's is not read, which refuses every request. Agent records inside a vault are ignored. A file 1.0.0 sealed keeps its seal and is written once in the current form at the next unlock, each agent's run that was off then following Every agent's, which is off, so no agent gets more.

**Limit.** The seal authenticates the process holding the unlocked vault, not the person, so a same-user process holding it or reading its memory can seal any settings. The seal does not name its vault, so a copy of the vault unlocked first could take the file.

**Status.** 1.0.0; `v0.3.0` reads an unsealed `policy.toml`, with no permission check on Windows; the 1.0.0 file's move unreleased.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

### T-86 — A field's type changed outside this computer's app

**Threat.** Another device, another program such as KeePassXC, a sync or a merge changes a field's stored type to one that gives more, such as Secret to Text or a one-time code to Secret, so agents get a value the person never let go.

**Mitigation.** Each computer records, in its sealed agents' rules, the type it last saw for each field, under a hash of the item and field so the file names neither. A request is decided by both the stored type and the recorded one, the stricter answer and the stricter release form taken apart, until the person confirms the change in this computer's app, where the field's row says agents still get it as the earlier type and offers to confirm the new one. A looser type chosen in this app is confirmed in a sheet naming what it allows before it is saved. A type shown in the clear holds only while the field keeps the value keypaste typed. Every unlock types again any field another program added without a type, and converts again anything an older keypaste or a merged copy brings back.

**Limit.** A field this computer never saw, such as one a sync brings before any unlock here, has no record and is decided by its stored type. Past 8192 records, every unrecorded field counts as at least Secret. A device on keypaste 1.0.2 or earlier knows no types and releases a one-time code's setup key, a Private key and a Passkey under its old rules; the upgrade notice, SECURITY and the changelog say to update every device first. A crash before the record is written loses what this unlock saw.

**Status.** Unreleased.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

### T-17 — A timing oracle over Allow

**Threat.** A client times unasked replies against human-delayed ones to learn which categories, unreleased which types, are set to Allow or Block.

**Mitigation.** None; a Block refusal names no category or type.

**Limit.** Unmitigated, since a delay would not hide the difference from the next prompted request. The client learns nothing it could not learn by asking.

**Status.** 1.0.0; `v0.3.0` has the same exposure.

### T-36 — An agent's settings bind only the bridge that names them

**Threat.** An agent that can edit its client's configuration (`.mcp.json`), or a same-user process running `keypaste use` or `keypaste agents`, takes or changes an agent's settings.

**Mitigation.** A label gives only what the person confirmed for it or for every agent, an unlabelled bridge runs nothing, and every run is asked (T-35). The Agents screen says rules follow the name the connection was given, and `keypaste agents` lists them.

**Limit.** Such an agent can take another agent's label, with its run, Allows and answers, or change its `--vault` or `--expose`. No setting covers `keypaste run` from an agent's own shell.

**Status.** 1.0.0; `v0.3.0` labels select `policy.toml` rules the same way.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

### T-63 — All vaults reaches vaults added later

**Threat.** A tool connected to All vaults, which Connect registers by default, reaches a vault the person adds to keypaste later without ever choosing it for that tool, and so does anything that can write `app.toml`'s list of the local account's vaults.

**Mitigation.** The bridge's `--all-vaults` reads the local account's list in `app.toml` once at each start, and asks those vaults alone: neither `KEYPASTE_VAULT` nor the chosen vault widens it, a vault the account no longer holds is not asked from the next start, and an unreadable list reaches none. It is refused beside a `--vault` or a pinned approver, and Connect writes it only under keypaste's usual home with no `KEYPASTE_APPROVER`, saying so where it can't. The bridge opens no vault (security law 11): each request still goes to that vault's approver, which asks or applies the agent's settings and records it before answering. Only these pins the vaults ticked, as before, and Agents shows each tool's Vaults.

**Limit.** A same-user process that writes `app.toml` adds a vault to every All-vaults tool's reach, as it could already edit a tool's `--vault` (T-36). A bridge already running keeps the list it read until its tool restarts it. An Allow covers its category in every vault the tool reaches (T-14).

**Status.** 1.0.0.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

### T-38 — One secret shared by two stages

**Threat.** An agent exposed to one stage of a project reaches a value shared with a stage it should not reach.

**Mitigation.** An item tagged into two stages, one of them protected, is asked about every time.

**Limit.** Exposure and protection are per item, not per stage; a value that must stay out of a stage belongs on its own item.

**Status.** 1.0.0.

**Protected by.** [Protected stages](docs/security-features.md#protected-stages).

### T-78 — A value reused across stages

**Threat.** A stage that lacks a variable gets another stage's value, so a development credential reaches staging or production, or a production one leaks down, without the person meaning it.

**Mitigation.** A value saved for one stage is offered for another, never assumed, in a prompt naming the variable, the stage it is saved for and the stage asking, where Enter another value is the primary and reuse sits on the left; Return presses only the focused button, and a reuse only once the prompt is armed. A protected stage, such as `prod`, is never offered another stage's value; its prompt says so and asks for its own. Nor is a protected stage's value ever offered to another stage, so a production credential never leaks down through an offer. A reuse saves a copy in the stage's own item, asked every time and logged with its origin, never the value; the agent is told only that it was saved.

**Limit.** A person who clicks reuse has the same secret in two stages, and changing one later does not change the other. A non-protected stage named like a production one is offered values; keypaste knows a stage is protected only by its name (`prod`, `production`, `prod-…`, `production-…`).

**Status.** 1.0.1.

**Protected by.** [Protected stages](docs/security-features.md#protected-stages).

### T-41 — An agent asks for more access

**Threat.** An agent with a shell runs `keypaste agents`, or wears the person down with requests, to widen its settings.

**Mitigation.** No tool changes what an agent gets, and `keypaste agents` can only narrow unasked (T-15): a change from it that would loosen what an agent gets, such as turning a run on, a Block to Ask, or removing an agent whose own rules are stricter, holds only once the person allows it in the app, and an Allow takes the person's confirmation in the app. Every rules change is an `access_change` line: one made unasked has the method `rules-changed`, one the person allowed `prompt`, as T-16 says, and one refused says why.

**Limit.** A person who confirms an Allow gives every agent every value of that category.

**Status.** 1.0.0.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

### T-82 — A timed grant is only as good as the clock

**Threat.** A same-user process sets the system clock back so a grant that ends after a length of time keeps releasing past its end, or forward to end the person's grants early.

**Mitigation.** None yet: no grant ends by a clock or a count today, and a grant ends at the vault's lock, at quit and at any change to the agent's rules (T-14, T-73). The design counts a length of time on a monotonic clock, which a system clock change doesn't move, and each release and each end is logged.

**Limit.** Until a grant ends, a same-user process can use it, so its length bounds reuse, not copies already made.

**Status.** Planned surface; nothing ships until grants with time or count ends exist.

### T-85 — An agent forces a deliberate choice

**Threat.** An agent, or a prompt injected into it, gets the person to loosen a default that guards against a web page or an injected instruction, such as confirming an Allow, making an Always allow last until removed, turning run on or unhiding a kind of value, by pressing, wearing the person down or drawing the choice as routine.

**Mitigation.** An Allow, and showing usernames or hosts, take a confirmation in the app; a terminal change that gives an agent more holds until allowed there (T-41). No tool lets an agent change its rules. The prompt opens with nothing focused and answers only a deliberate click (T-2, T-11), and every rules change is logged.

**Limit.** A persuaded person has made the choice. Making an Always allow last until removed and turning run on apply at once without a confirmation; a confirmation for every deliberate choice is planned. A same-user process that drives the app's window as the person does is outside protection (assumption 1).

**Status.** An Allow's confirmation 1.0.0; the held terminal change 1.0.1.

**Protected by.** [Agent rules](docs/security-features.md#agent-rules).

## The audit log

### T-5 — Audit log tampering

**Threat.** Anyone able to edit the audit file edits, removes or inserts lines, so the log no longer shows every access.

**Mitigation.** Every line carries the previous line's hash, so `keypaste log verify` detects an edit, removal or insertion the chain was not recomputed for. Everything up to the vault's anchor is protected: each save keeps the log's latest line in the vault, one record per keypaste home, and since each line's hash covers all its bytes, signature and vault included, any edit, removal, reordering, signature taken off or cut before that line no longer reaches it. A save moves the anchor only while the log still reaches the last one with its chain intact; the app checks at unlock and says so in a notice, after a failed check the anchor stays until the person chooses Keep this log or runs `log verify --checkpoints --accept`, and `log verify --checkpoints` checks it without the app. Each line written while the vault it names is unlocked, by the app or a command that unlocked it, also carries an HMAC from that vault's audit key over its bytes and its link, which shows which lines its owner wrote; a line naming no vault or a locked one, the bridge's own line when the app did not answer, and a 1.0.0 writer's line are unsigned by design, since none of those writers holds the key, and a line that cannot be signed is refused. The owner signs a line at each unlock and lock, so lines after a stop without locking are shown as such. A run a folder's file released from another vault unlocked in the app names that vault in `released_from`, beside the vault the request named, whose key signs the line. A compaction signs only its own vault's folded lines, and a line the anchor names that another vault's compaction folded away reads as sealed elsewhere until that vault's key checks the seal. `--expect <hash>` checks an anchor the person kept. 1.0.0's checkpoints, signed with the same key, still verify. Only the approver compacts the log, under a signed record, and only a log that verifies.

**Limit.** The log is tamper-evident up to the vault's last save and no further: lines written since can be rewritten, stripped of their signatures or cut by anyone who can write the file, and whoever holds the unlocked vault can sign anything. Archiving the log or starting a new one warns until the person keeps the new log, since a new log looks like a deleted one. Checking the anchor at each save reads the whole log. On Windows the log has no append-only protection. `v0.3.0` stops appending after a line longer than 4 KiB, which fails closed.

**Status.** `v0.3.0` for the chain, `log verify` and `--expect`; checkpoints and compaction 1.0.0; each line's signature and the vault's anchor 1.0.1.

**Protected by.** [Tamper-evident audit log](docs/security-features.md#tamper-evident-audit-log).

### T-6 — Unlogged access

**Threat.** A full disk, lost permissions or an error lets an access go unrecorded, breaking security laws 3 and 7.

**Mitigation.** The bridge refuses to start on a log it cannot write, and the app refuses agents while it cannot write its log. The approver records every request before replying, the bridge records every call no approver recorded, and a failed append refuses the response.

**Limit.** A command that opens the vault itself is not logged, a stated exception to law 3 (T-30). A crash or lost reply after the append records an access that never reached the client. A wait can leave two lines if the app writes one and the bridge loses both the answer and the chance to confirm it. This can happen if the app stops abruptly, all replies are lost, the original listener disappears before the first reply arrives, or a paused bridge outlives the app's record of the result (T-81). An older bridge cannot withdraw a wait and an older app cannot confirm a withdrawal. In either case the app can log a timeout after the bridge records a cancellation. Once the app confirms a write in progress, the bridge waits up to two seconds for the result. With no result it refuses the request and leaves the write to the app. Unreleased: when the line of a wait that ended cannot be written, the app keeps trying until it is. It answers a bridge's check without waiting for the log, so a busy log leaves no check unanswered however many waits ended with it. A bridge gives up on the app after three checks in a row without an answer, or for a cancelled request after two tries, about two seconds, as when the app is suspended, and then records its own refusal; if the app still owes the line and comes back, it writes that too, and the wait has two lines. If keypaste quits, it tries for one more second. A disk that stalls can hold the quit longer: a write under way is never cut short, and each request still waiting as the quit begins gets its first try whatever the time. If keypaste cannot write the line by then, or crashes, a terminal's or a browser's request can go unrecorded, and so can an agent's whose bridge stopped asking. Nothing was released for it. If the write fails within a second for a reason other than another writer, the app hands an agent's line back to the bridge, which refuses if it cannot write it either. After that second the app keeps trying, since the bridge may have stopped asking. A settings change sealed when no line could record it still holds, and the person is told.

**Status.** `v0.3.0`; approver-side recording 1.0.0.

**Protected by.** [Tamper-evident audit log](docs/security-features.md#tamper-evident-audit-log).

### T-16 — The audit vocabulary is the only evidence a person was involved

**Threat.** A line or agent-facing text presents an unasked release as a person's approval.

**Mitigation.** Each authority has its own method in the log: `prompt` for a person's answer, `picked` for a login filled at the person's pick in the page, `pressed` for a run the app's own Run started, in logs written while it had one, `allowed` for an Allow, `blocked` for a Block and `rules-changed` for a settings change nobody was asked about. Agent-facing text uses the same words.

**Limit.** Editing the vocabulary later breaks the chain unless the attacker repairs it too (T-5).

**Status.** 1.0.0; `v0.3.0` records rule releases as `policy`.

**Protected by.** [Tamper-evident audit log](docs/security-features.md#tamper-evident-audit-log).

## The approver and the local machine

### T-7 — Where the master password is typed

**Threat.** An agent or MCP client tries to collect the master password or make a password prompt appear.

**Mitigation.**

- The password is typed only into the desktop app, or into the terminal of a command the person ran, such as `keypaste run` with the vault open in no app.
- No request can make a password prompt appear, except the unlock card below and keypaste's own unlock screen while its window is the one in use, which asks only for the vault's own master password and only inside keypaste.
- A request to a locked vault waits as a row in Waiting to unlock. The password field, Touch ID and Windows Hello stay asleep until the person presses Unlock.
- The press brings keypaste in front, and only then does it ask.
- Unreleased: any request to a locked vault puts up the unlock card in the corner of the screen where keypaste's menu bar or tray icon is, over the app in front, and keypaste's window stays where it is; only while that window is in front with the keyboard, or for a vault that needs a YubiKey or a key file to be chosen, which the card can't take, is the vault unlocked there. For such a vault the window comes over the app in front without the keyboard and asks for a click first, so typing already under way stays in that app. The card takes the keyboard as it appears, on a Mac without making keypaste the active app, but takes no key until a second has passed with none typed, each time it gains focus, and its buttons, by click or a screen reader's invoke, wait with it, so typing or a click already under way answers nothing. A press on the password's row makes the field ready at once when the card has been up for that first second, since the press shows that what is typed next is meant for the card; an earlier one counts for nothing. Return only unlocks. What is typed there goes into keypaste, never into the window that asked. The card stays until its requests are answered, refused, withdrawn or expired; another vault locking doesn't close it. When it ends while someone types, because its vault opened another way or its request moves to the window, it empties the box and keeps the keyboard, taking every key, until a second has passed with none typed, so the rest of a password never reaches the page. A request that expires takes what was typed with it, and the next one waits its second again. Clicking into keypaste's window where it shows the same vault closes the card and refuses nothing. The password field is disabled, with no caret and no line, while the card waits or the system keeps the keyboard in another app, which Windows, an X11 window manager and a Wayland compositor each may, and after the first second the line over it then asks for a click first. Once the card closes, the keyboard goes back to the app in use before it, or stays where the person went. The password box in keypaste's own window, every box on a request's card and every box of New login, which a paired browser brings up over itself without the keyboard and which then asks for a click first, draw no caret and no accent line while the system keeps the keyboard elsewhere; a click gives it to them. Touch ID and Windows Hello ask only at the person's press in the card, or at once for their click in a paired browser (T-69). Escape closes it; an agent's or a terminal's request still waits on the unlock screen, and a browser's is refused. Once its last request expires, the card stays up, stating that nothing was given, until dismissed.
- A paired browser's request has them ask at once, since the person clicked in the browser (T-69).
- Unreleased, on a Mac: what the person opens comes in front even while another app's password box has the keyboard. macOS refuses an app that asks for the front itself then, so keypaste's window opened behind the browser and a master password typed next went into the page. For Open, Generate and Settings in the menu bar, Lock and Quit there when they have a question to ask, the Dock's Open vault…, the search shortcut, a second start and a start by a person's or a script's open, keypaste now has macOS open it again, as Finder would. While a second copy of the app runs, as during a second start, macOS can't be told which one to open, so keypaste turns on secure input for a second instead, which lets it ask for the front itself. An agent's or a browser's request never does this, nor does a start at login, which keypaste tells apart by what macOS says started it. Where macOS doesn't say, the window opens without asking for the front.

**Limit.**

- Unreleased: between the person's click and keypaste coming in front, a fraction of a second, keys still go to the app in use. A copy run from outside an app bundle can't be opened again, so its window can still come up behind; its password box then draws no caret and no line.
- A same-user process can bring the unlock screen forward (T-29). It can put rows of its own words there (T-81). Unreleased, it can end an unlock under way, as `keypaste lock` does, which leaves the vault locked (T-44).
- On a Mac, it can make Touch ID ask where Touch ID can reopen the vault. A Dock click and another program's reopen request arrive alike.
- A process that can type keys can press the search shortcut, which asks Windows Hello or Touch ID on the unlock screen. Any same-user program can on Windows and X11; on a Mac, one with the Accessibility permission.
- Such a process can also press the asleep screen's Unlock once keypaste has the keyboard.
- Unreleased: such a process can put the unlock card up whenever the app is locked, as it could put the unlock screen forward. Someone who learns to type their master password into any card at that corner could type it into a lookalike another program draws there. Typing meant for another app that pauses for a second as the card appears, then goes on, lands in its masked field, and a Return there tries it as the password.
- A paired browser's request wakes the unlock, so whoever holds a pairing's key can too (T-69).

**Status.** The terminal approver `v0.3.0`, removed in 1.0.1. Waiting to unlock 1.0.2, in place of 1.0.0's locked-app notice. A browser's unlock (T-69): the app's side 1.0.2, the extension's request next extension. The unlock card unreleased, tested in `WaitingListTests`.

**Protected by.** [Your master password stays in keypaste](docs/security-features.md#your-master-password-stays-in-keypaste).

### T-10 — The approver channel

**Threat.** Another local user binds or connects to the approver's pipe, which carries released values in plaintext, or a peer sends bad frames or exhausts connections.

**Mitigation.** The pipe admits only the current user (`PipeOptions.CurrentUserOnly`), and the approver answers only bridges attached to its current session. Nothing that unlocks a vault crosses the pipe, frames are capped, and at most 64 connections are served. On Windows, `keypaste lock` alone also takes a pipe owned by the same person's own account, so that it locks an app opened normally from an administrator terminal; it asks for the lock and nothing else. A pipe the Administrators group owns, as an app running as administrator makes, stays refused to a command that isn't, since that owner names no person.

**Limit.** Another user can pre-create the Unix socket path, so requests fail closed. On Unix the socket sits under each process's `TMPDIR`, so a process with another `TMPDIR` doesn't find the approver, and one whose `TMPDIR` makes the path too long for a socket is told so; both fail closed. From a container that hides the app's lock on the vault and where the app can't be reached, a command takes the vault for one no app has open: `keypaste lock` says there was nothing to lock, `keypaste agents` writes its change unsealed, which puts every agent back on the defaults, and `keypaste run` can ask for the master password in the terminal. There is no confidentiality against root or same-user processes, and the connecting program each line records is advisory; a same-user process that sends the request a terminal, the shell hook or a browser sends is recorded as that. Cross-user refusal is untested and rests on .NET's documented pipe behavior.

**Status.** `v0.3.0` for the per-user pipe; session binding and the recorded program 1.0.0.

**Protected by.** [Your master password stays in keypaste](docs/security-features.md#your-master-password-stays-in-keypaste).

### T-18 — Memory dumping

**Threat.** A debugger, core dump, hibernation file or swap page reads plaintext from memory.

**Mitigation.** Master passwords are read into clearable buffers, derived keys are zeroed, and the approver keeps no released value. Core dumps are off on Linux and macOS, the desktop app turns off .NET's diagnostics port where it can, and crash reports carry no memory. On Linux the app started without the port's setting replaces itself, keeping its process ID, with a copy that has the port off, as the Windows app starts one and waits for it, so a start at login, a `keypaste:` link, the AppImage, an unpacked archive or a `.deb` or `.rpm` runs with no port too. The relaunched app takes that setting out of the environment of the programs it starts itself, unless the person set it; a program a native library starts, such as a GTK, X11 or D-Bus helper, may still inherit it.

**Limit.** keypaste makes no claim of in-memory secrecy: garbage collection, strings and the OS leave copies, and resolution reads fields before approval. The diagnostics port stays open in some desktop starts, letting a same-user process read memory: a Mac's `keypaste-app` run from inside the bundle rather than opened as an app, a copy renamed from `keypaste-app` or run by the `dotnet` host, and any start where the person set `DOTNET_EnableDiagnostics` themselves. On Windows the start that relaunches keeps its own port, holding no vault, for as long as the app runs. Nothing tests memory erasure.

**Status.** 1.0.0; the Linux relaunch with the port off 1.0.2; `v0.3.0` keeps each approved credential for its grant lifetime, at most `--max-ttl` (default 300 seconds).

### T-19 — Clipboard scraping

**Threat.** Another process, a clipboard manager or history, or a remote session reads a value copied with `keypaste get` or the desktop.

**Mitigation.** The bridge never touches the clipboard. The CLI and the desktop clear a copied value after 15 seconds, and the desktop also on lock and quit; unreleased, Settings › Locking and privacy › Clear copied values after sets the desktop's time from 5 seconds to a minute, never off, and `keypaste get` keeps its own `--timeout`. A clear leaves whatever was copied since. Unreleased, both learn that from the system without reading the clipboard. The desktop asks macOS's pasteboard change count, Windows's check that its data object is the current one, or X11's selection owner. `keypaste get` and `keypaste share` ask macOS's change count, look on Windows for a random number each copy carries beside its text, and on Linux keep `wl-copy`, `xclip` or `xsel` running until the clear, since each exits when something else is copied. When the system can't say, both clear, since something copied can be copied again and a secret left behind can't be taken back. The desktop tries a clear Windows refuses, because another program holds the clipboard open, again every five seconds, after a lock too, and at quit for up to five seconds. Ctrl+C and a closing terminal clear at once by the same rule. A terminal's clear that fails is tried again for a few seconds, then said, and `get` exits 2. Each try asks again whose copy is there. On Linux, a copy whose program hangs is ended, then cleared if Wayland says it landed; otherwise the command says it may still be there. Copies opt out of Windows Clipboard History, and the desktop's carry secret markers for macOS and KDE managers.

**Limit.** Managers may ignore the markers, and unreleased, one that copies the secret again, or takes over the clipboard as some do on Linux, leaves a copy that isn't keypaste's to clear. Nothing stops a process reading the clipboard, and remote sessions can copy it elsewhere. A crash, forced quit, `kill -9` or power loss can skip the clear, and unreleased, so does a quit while another program holds the Windows clipboard open for all of its five seconds. A process that can type keys, as any same-user program can on Windows and X11, can press the search shortcut, type a title and press Return in the search the shortcut opens, as it could anywhere in the window, and so put a password on the clipboard it then reads.

**Status.** `v0.3.0` for `keypaste get`; desktop clearing and markers 1.0.0; choosing the desktop's time, and asking the system instead of reading back in the desktop and the terminal, unreleased; the title bar's search in place of quick search 1.0.1.

**Protected by.** [Locks and clears on its own](docs/security-features.md#locks-and-clears-on-its-own).

### T-91 — A value printed in a terminal stays in its scrollback

**Threat.** Someone who scrolls back in the terminal later, or a program that reads its text, its saved session, a `tmux` buffer or a recording of it, reads a value that `keypaste get --reveal` or `keypaste show --reveal` printed.

**Mitigation.** A stored value prints only when the command asks for it. `keypaste get` copies the value to the clipboard, which clears itself (T-19), and prints it only with `--reveal`; when it can't reach the clipboard it says so and prints nothing. `keypaste show` prints `********` for every field's value unless `--reveal` is given, and `--json` leaves the values out by the same rule. `keypaste share open` and `keypaste project export` also need `--reveal` before they print a value.

**Limit.** keypaste can't take back what it printed: the value stays in the scrollback until the terminal clears it, and in whatever saved the terminal's text. No lock, quit or clipboard clear reaches it, and the command doesn't warn about it. `show --reveal` prints all of an item's values that may leave the vault at once. Output sent to a file or another program stays there in the clear. `keypaste generate` always prints the password it makes, which no vault holds yet.

**Status.** 1.0.0; `v0.3.0` has it for `keypaste get`, as `--show`.

### T-29 — Which app has a vault open

**Threat.** A second approver, a second app start, a path handed to the app, a CLI save behind the approver, or another user taking the app's pipe name splits which snapshot and lock agents meet.

**Mitigation.** The app takes an exclusive claim on the vault it unlocks, and a second claim is refused, naming the process that has the vault open. The app runs once per user, and a path handed to it only selects what the unlock screen offers, shown in full. While the app has the vault open, writing verbs are refused or sent to the app (T-43).

**Limit.** A same-user process can put a file named like the person's vault on the unlock screen; the full path is the only protection. KeePassXC takes no claim, so its save in the milliseconds before keypaste's rename is overwritten; other saves are detected and merged.

**Status.** 1.0.0; `v0.3.0` has no claim.

### T-43 — A terminal asks the owner to change the vault

**Threat.** A same-user program, an agent's shell included, asks the approver to change the vault without the master password, such as planting `{PASSWORD}` in a variable (T-8) or tagging an item into a project (T-13).

**Mitigation.** While the app has a vault open, the CLI's edits go to the app, which changes nothing until the person allows it. Its card follows every card's rule: it opens with nothing focused, Return and Space answer nothing until a click or Tab puts focus on a button, Escape denies, and Tab's first stop is Deny (T-2). Unreleased: edits wait in the one line, three at most from every terminal together (T-11). The prompt names the command, item and change, never a password, notes or field value, states that the request may come from any program the person runs, and names any placeholder. A website or username change is shown old → new, because the website moves where browser fill offers the login (T-58). Every edit is recorded before it is saved, or taken back (T-6). `set --attach` sends its file, at most 5 MiB, ahead of its edit in parts of at most 24 KiB each; the app holds them in memory only, one file at a time across every vault it has open, so at most 5 MiB, growing as parts arrive and refusing a second terminal's file while one is being sent, unless the first received nothing for 30 seconds, and dropping it at a lock, and joins them only to an edit on the same connection, whole, from the same unlock and matching the length and SHA-256 the edit names, then zeroes them; anything else, a connection that ends or a part out of order, is zeroed and released and writes nothing. The parts are not recorded; the edit that takes them is. Unreleased: a value `--value-file` reads crosses in the edit's one frame as a typed one does, its prompt names the item and what changes and never the value or the file, and input beyond the lines a command reads, such as a value's other lines or a master password piped first, is refused before anything is sent. An attachment's prompt names the item, the attachment, its size and whether it adds or replaces, and `rm --attachment` is asked as `rm --field` is. `share`, `share revoke` and `share open --add` go to the app. A link's contents, values included, and a typed passphrase cross the local pipe to the app in one frame, as a `set --field` value does; the link, any generated passphrase and what ends the link cross back in the reply, which nothing logs or prints, and the terminal ends a link it could not hand on, as the app does one made while the terminal stopped waiting, or whose reply never reached it, recording it as undeliverable. The terminal sends a receipt as soon as it has the link, and says in its request that it will; the app ends the link and records it as undeliverable when no receipt comes within 10 seconds of the reply, when the connection ends first, when the terminal went before the reply was written, or when the pipe refused the write. A link whose receipt came is never ended, and a terminal older than receipts asks for none, so its link counts as received once its reply is written. A lock or a shutdown before the receipt leaves the link open; the undeliverable line and the app's notice still say so. Each prompt shows names only. The sender `share open --add`'s prompt names is the terminal's word, which it read from the link's service, not something the app checked.

**Limit.** A person who allows without reading gets the change. A crash between the line and the save records an edit the vault does not hold. Piped input that stays open and silent for two seconds counts as finished, so a value's lines that arrive later are not seen and its first line alone is saved. The app says, without asking anyone, whether a path a terminal typed names an item, as an edit's refusal already does, so a same-user program, an agent's shell included, can test guessed paths beyond any bridge's `--expose` (T-4); each test is recorded in the audit log.

**Status.** 1.0.0; attachments and share links sent to the app 1.0.1; `--value-file`, the item lookup and the old → new website and username unreleased.

**Protected by.** [Approval prompts](docs/security-features.md#approval-prompts).

## The desktop app

### T-22 — The desktop app's accessibility layer as a read path

**Threat.** Another process queries AT-SPI or Windows UI Automation for secrets typed into the desktop app.

**Mitigation.** Every secret typed into the app goes through one editor, `SecretEditor`: a master password, a new password in a sheet, a passphrase, and every secret of an item open in Edit, its notes included. It draws the caret, text or mask and selection itself. Edits replace a range directly in a buffer that zeroes what it frees. A selection holds only offsets, even in a masked input. It never enters the system selection. The editor has no text property or undo history. Its automation peer has no value or selection pattern. Cut is disabled. Only a visible password or Secret field in a saved item’s Edit accepts Copy. That shortcut fills placeholders in the whole draft from the saved item before sending the result to the clearing clipboard (T-19). A reference back to the field being edited, direct or through another field, refuses the copy. Outside Edit a masked password row, even in history, requires an explicit Copy action. Masked inputs, master passwords, Notes and setup keys have no such shortcut. To recognize edits that restore an opening value, the app compares a keyed tag computed with a fresh key for each nonempty loaded field. It clears both key and tag when the edit ends. It exposes only its field's name, and a form's field, a `MaskedInput` holding the editor, also the mask length. Projects' add row, the last row of a stage's list, takes the variable's name and value in the row itself: the name in a text box that shows only a variable's name, the value through the same editor, always masked, and typing `=` in the name moves to the value. A paste into the name never enters the box: it is read into a buffer, and lines with `=` are previewed by name only, a lone name in capitals becomes the name, and anything else goes into the Value. A pasted `.env` anywhere in the list is shown only by name. A paste into a field of an item, in Edit or in New item, is read into a buffer too, and a text box is given only one line that belongs in it: several lines become a masked value, wait in a review whose drawn values no text control or automation peer holds, or are refused whole. The buffers are zeroed on Cancel, when the item closes and on a lock. The app has no webview.

**Limit.** Keystrokes and pastes arrive as strings that cannot be wiped, and each frame that draws a value being edited makes one, as a reveal does; keyloggers are outside this control (T-18). A secret typed into the name, rather than pasted, shows there in capitals and is published as the box's text. In New item, the notes are typed in a text box, which publishes their lines as its text, as it does a custom Note's. In a saved item, its history and Trash, a note nobody hid is ordinary text, which the accessibility layer holds and a selection reaches, with any password or key written in it. A hidden note is drawn, so its lines never reach either.

**Status.** 1.0.0; the one editor for every field unreleased.

### T-66 — Copy as .env puts a whole stage on the clipboard

**Threat.** Projects' Copy as .env puts every value of a stage on the clipboard at once, where another process, a clipboard manager, history or a remote session can read them all, and a process driving the window could press it.

**Mitigation.** It is the person's own copy, through the clipboard that clears itself, on lock and on quit, with the secret markers (T-19). A protected stage, by name or by an item's tag, asks first in the window, with Cancel first. The stage is copied whole or not at all, as `project export --dotenv` writes it, so a copy missing a variable is never mistaken for the stage.

**Limit.** Everything T-19 says of one value holds for the whole stage at once. A same-user process driving the window through UI Automation, AT-SPI or macOS accessibility can press Copy as .env, and confirm a protected stage's question, then read the clipboard (assumption 1).

**Status.** 1.0.0.

**Protected by.** [Protected stages](docs/security-features.md#protected-stages).

### T-23 — What auto-lock is for, and what it is not

**Threat.** Someone walks up to an unattended computer while a vault is unlocked.

**Mitigation.** The desktop locks after 30 minutes idle by default, settable up to 8 hours but never off, on `Ctrl/Cmd+L`, on Lock in the menu bar or tray, on quit, and, unreleased, on sleep and when the screen locks, each a setting on by default; a vault whose unlock was under way when either came stays locked; minimizing the window locked too, until 1.0.2, for a person who had chosen it. A lock locks every open vault, clears the copy and denies waiting requests, and agent requests never count as activity. Closing the window into the menu bar or tray is not a lock: the vaults stay unlocked and answering agents until one of these locks, and the idle lock counts from the last key or click as before.

**Limit.** A closed or minimized window is not a locked vault: until the idle lock, anyone at the computer can open the window again from the Dock, the menu bar or the tray, and agents' requests keep reaching the prompt. Windows Hello, PIN included, and Touch ID can undo these locks (T-44). Locking cannot erase copies (T-18). The locks on sleep and with the screen come from the system's own notices. Windows sends none before a suspend a critically low battery forces, so keypaste locks as the computer resumes. Linux says it is going to sleep only through systemd's or elogind's login manager. If that manager restarts, or the message bus drops, keypaste listens again by itself, trying at first after a quarter of a second and later every 30 seconds, and hears neither notice in between. A Linux screen lock is heard only if the desktop or its locker reports it to the login manager, or on the session bus as Cinnamon, MATE and Xfce do. The login manager doesn't say whether a desktop reports to it, so where it runs the switch for the screen shows even on a desktop whose lock is never heard, and there the idle lock and the lock on sleep are what remain. The computer is held awake until the clipboard is cleared, the key of every open vault dropped and the window off the vault, for at most 20 seconds on macOS, 4 on Linux and 1.5 on Windows, less than each system waits; what is left then goes on until the computer sleeps, and after it wakes. Every lock, these two, the idle lock, a lock by hand, `keypaste lock` and quitting alike, refuses every request and hides every value at once, whatever is being saved. The save already under way then finishes on the closed copy, which nothing else can reach, waiting for another vault's save if it must, so the key and that copy's contents stay in memory until it ends, or for at most 10 seconds of running time, when it is stopped before its rename and writes nothing. A lock that finds nothing being saved drops them once the reads under way end, after at most a second. A change of the same vault still waiting for its turn is refused, and one waiting for a hardware key's touch is cancelled. Both, and a save that fails or runs out of time, are lost: the app names each change the person made at that vault's next unlock, without its value, except after quitting, which leaves no window to say it, and an agent or terminal is told that nothing changed. The uses and field types a lock still has to save are saved within the same 10 seconds (T-72). A vault being unlocked as a lock arrives stays locked, unreleased `keypaste lock` included, but its password and key stay in memory until that unlock ends, and the computer doesn't wait for it. One waiting only for Touch ID or Windows Hello after its password is wiped at once, key and all (T-44); the key of an open vault for which Settings is turning Touch ID or Windows Hello on stays in memory until that question is answered. A computer whose screen turns off without locking locks nothing before the idle lock.

**Status.** 1.0.0; the locks on sleep and with the screen unreleased.

**Protected by.** [Locks and clears on its own](docs/security-features.md#locks-and-clears-on-its-own).

### T-24 — `recent.toml` tells anything that can read `~/.keypaste` where your vaults are

**Threat.** Anything that can read `~/.keypaste`, or a screenshot of the unlock screen, learns where the person's vaults and key files are.

**Mitigation.** The desktop records up to ten vault paths, each with its key file's path, and no names or key material; the list is owner-only on Linux and macOS and can be cleared. The search bar's recent searches, which can name items, stay in memory for the vault they ran in and are never written to a file; any lock forgets them. Agents' rules name items by UUID and keep filled sites and dismissals under keys the vault holds. Unreleased: the website icons the app saves would list the person's websites, so each vault's are one file encrypted with AES-256-GCM, its key derived with HKDF-SHA256 from a random one kept in the vault. The file is named by a hash of the vault's path and padded to steps of 64 KB, and only that vault opens it. A changed file, another vault's or one of another version is no file, and its websites are asked for again. An earlier copy written under the same key is read, and can only bring back older icons. The vault's key is never made from its password, which would let the small file be used to test passwords faster than the vault allows. Changing what unlocks the vault in keypaste makes another key in the same save and deletes the file; forgetting the vault, clearing the recent vaults and uninstalling delete it too, with what a crash left of one being written; the last two leave a `site-icons` folder that is a link alone. Unreleased: uninstalling moves these files to the Trash, or leaves the settings and rules or the activity log in place where the person keeps them, and deletes the keypaste.com sign-in and unsent crash reports rather than putting them there. Only names keypaste writes are taken, in the case it writes them and none through a link, and outside `.keypaste` a sign-in's file only when it reads as one. The script that does it once keypaste has quit is never a file, so no other program can change it, and a path reaches it as a value, never as a command.

**Limit.** Anyone who can read `~/.keypaste` reads what it holds in the clear, below. On Windows these files inherit profile permissions. After an uninstall the Trash, or keypaste's folder for a part the person kept, holds them, as readable as before, until the person empties it. If the Trash refuses them, or another program holds one open, they stay in keypaste's folder, and once the app is gone nothing on screen says so. A copy of `~/.keypaste` on a synced or backed-up disk shows when a vault's website icons were last written and roughly how many there are. Whoever has an old copy of the vault and its old password can read that file too, and learns only website names, when the password was changed in another program, which keeps the key, or when they also have a copy of the file from before the change.

| File | In the clear |
|---|---|
| `recent.toml` | Vault and key file paths |
| `app.toml` | The chosen vault's path, and which vaults Windows Hello or Touch ID is on or off for, each by a hash of its path |
| `folders/<vault>.json` | Each folder this computer allowed, the project ID it uses, the automatic loading setting and the copy of its file last verified here |
| `agents/<vault>.toml` | Agents' labels, the field each kept answer names, the name asked for in each kept pick, and the pairings' names |
| `browsers.json` | Each pairing's name, build and time |
| `never-save.json` | Unreleased: each site where keypaste never offers to save a login, and the day it was chosen |
| `sessions/<vault>.owner` | The path of a vault held open |
| `recommendations.json` | Each dismissal's vault identity |
| `audit.jsonl` | What each request named (T-5, T-9) |
| `crash-reports/` | Reports scrubbed of names, paths and values |
| `site-icons/<vault>` | Nothing but its version, when it was written and its rough size |
| `agents.id`, `save-counts/`, lock files | A random identity, numbers or nothing |

**Status.** 1.0.0; recent searches 1.0.1; saved website icons and what uninstalling takes unreleased.

### T-25 — A value on screen, because somebody asked to see it

**Threat.** People nearby, screen captures or remote sessions see a value the person revealed.

**Mitigation.** A value shows only by its eye, a toggle that says Reveal or Hide, or while its item is open in Edit; the pointer resting on a value shows nothing. A reveal shows one value at a time and hides it when the person presses Hide, leaves the item, a menu opens, or the window loses focus, minimizes, closes or locks, the idle lock included, or, unreleased, once Hide a revealed value after passes, a minute by default and at most five; a value being typed or generated starts that time again at each change. The Edit button in the header, the Edit button in an empty field’s prompt, ⌘E and Return all open the same editor. It shows every secret value of that one item in the clear, since the person is changing their own values and hiding them would only stand in the way. Those values show only while the edit is open in the window in front: losing focus, a menu opening, minimizing or hiding the window, or Hide a revealed value after passing with no key or click in the edit, masks every one of them, the value being typed with one dot per character and the others with 12, and leaves the edit open and unsaved until the person comes back. A note the person hasn’t hidden shows on the page with nothing pressed, so it stays readable in Edit too; a hidden one masks with the rest. Save and Cancel close the edit and mask every value again. Several `KEY=value` lines pasted into a new field, in Edit or in New item, are listed with their values in the clear until the person chooses what they become, and mask for the same reasons. So does a one-time code's setup key, unreleased: it shows while it is entered in its sheet, until Save or Cancel, and nowhere after. A lock drops the edit: nothing typed is saved, the secret values typed are zeroed and the plain fields discarded, and after the unlock a notice names the item whose changes were dropped, never their values. Only Save stores the edited fields in the item. Explicit Copy can put a visible password draft on the clipboard (T-22). On Windows 10 version 2004 and later, Hide keypaste from screen capture requests exclusion for each top-level window, including cards and popups. It uses [SetWindowDisplayAffinity](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity) with `WDA_EXCLUDEFROMCAPTURE`. A failed request triggers an immediate warning and an error beside the setting until the problem clears. A stored value shows a fixed 12 dots, whatever its length. The value is drawn, so the accessibility layer never carries it. A click on a stored mask selects its row. Inside an editor a range of dots can be selected for editing (T-22). The generator's popover shows the value it made, not yet saved, in the clear as it opens and for each new value until the person presses Hide, under the same hiding rules, after which it shows only by its eye; it shows a new value unasked, unlike a stored one, because nothing holds it yet and the person needs to check it before saving it. In the unreleased app, the generator preview accepts a selection while the value is visible. It keeps the positions in the drawn value, exposes no text to automation and drops the selection on Hide or a new value. The Copy button and its keyboard shortcut keep the whole generated value in history (T-71) before putting the whole value on the clearing clipboard (T-19), regardless of selection or visibility. Cut is disabled.

**Limit.** A value left revealed in a window that keeps focus stays readable until Hide, Hide a revealed value after (a minute by default, unreleased; until the idle lock in 1.0.2) or the idle lock; an item left open in Edit, or a setup key in its sheet, stays readable until Save, Cancel, that same time with no key or click, or the idle lock; and hiding either cannot erase a capture. Edit shows every secret of the item at once, and the review of a pasted `.env` every value in it, so an onlooker or a capture sees more in one moment than a single reveal shows. On macOS and Linux, on Windows before version 2004, and on Windows with Hide keypaste from screen capture off, screenshots, recordings and shared screens show whatever is revealed, every secret of an item open in Edit included. Exclusion works only with supported Windows capture methods while Desktop Window Manager composes the desktop. Windows can refuse the request. Other capture methods and a camera pointed at the screen can still record the window. An item's notes and the fields the person made Notes, unreleased, are readable on screen whenever the item is open, until the person turns on Starts hidden for one, so a password or key kept in a note is on screen until then; Security's Keys left in notes finds many of them. Nothing else hides a note, so one another app protected or keypaste 1.0.2 masked, with any secret in it, is on screen too. A field keypaste only guessed is a Note, such as several lines another program added, stays hidden until the person chooses that type; one whose name keypaste knows holds no secret is shown. A hidden custom Note renamed in a program that doesn't know keypaste's types loses its type there and stays masked. One hidden in one copy of the vault and both renamed and rewritten in another copy is readable under its new name after the two are merged, since nothing tells the merge it is the same note. A field a person adds and names unlike a secret, such as Region, starts as Text: it is stored unprotected and shown in the clear until the person types it Secret, so a secret kept under such a name is on screen and outside the inner stream's protection. A plain type applies only while the field holds the value keypaste last typed or wrote; one another app changed, deleted and re-added, or restored from a revision another app made without keypaste's data, shows masked until a type is set again. A Note the person chose is not one of them: text another app puts in its place shows, and the app's search finds the item by it.

**Status.** 1.0.0; reveal only by its eye, the generator's popover and fields starting as Text 1.0.1; Edit, which reveals every secret of one item, Hide a revealed value after, notes readable until hidden and, on Windows, Hide keypaste from screen capture unreleased.

**Protected by.** [Locks and clears on its own](docs/security-features.md#locks-and-clears-on-its-own).

### T-71 — Generated passwords and drafts kept in the vault

**Threat.** Passwords the generator made, and draft logins kept from sign-up pages, are secrets the person may forget exist: shown in lists or search, released to agents or browsers, or left in copies of the vault.

**Mitigation.** Every generated value is kept in the vault as a protected string, in a place of the generator history's own that the item list, search, agents and browsers never show; it appears only in the generator history and the item's own Generated passwords table above Details, masked until revealed. A draft login is kept only when a generated password is filled on a sign-up page, and Cancel removes it. Next extension: a password made while the person tries lengths and characters in the browser's popup is held only in keypaste's memory, for that pairing and site. It is written to the history, and logged, only once the extension says it was applied or copied. The others are cleared after 30 minutes, when the vault locks, when the pairing is removed, or as the oldest once all paired browsers together have more than 16. The person deletes a value or clears the whole history, and each change is a save with its backup (security law 12).

**Limit.** Backups and synced copies keep a deleted value until they roll over. Another KeePass app may show the history's place as an ordinary item, so keypaste's hiding holds only in keypaste. A draft neither saved nor cancelled stays in the vault as an ordinary item, seen by agents as any item is (T-4). Next extension: that a password was applied or copied is the extension's word, so one it uses without saying so is in neither the history nor the log.

**Status.** 1.0.1, with its tests.

### T-51 — A notification is read by more than the person

**Threat.** The lock screen, notification history and programs that read them see what a system notification reveals, and a late press acts on something that has gone.

**Mitigation.** A notification carries only fixed words, never an item, value, vault, agent or reason. Its one action brings the prompt forward disarmed or opens the unlock screen, and never allows. A request's posts only while no keypaste window has focus, at most once every 30 seconds. Unreleased: keypaste asks macOS for permission to notify only when it has a notification to show other than a request's, and never while a request or unlock card is up; the notification waits for the answer.

**Limit.** Anyone who sees it learns keypaste is here and something asked. A removal the system ignores leaves the words in history.

**Status.** 1.0.0.

### T-52 — A culture changes what a rule means

**Threat.** No attacker: the desktop runs in the person's culture and the CLI, bridge and relay run invariant, so a name could mean one thing to the app and another to the CLI.

**Mitigation.** Every culture-sensitive call states its culture, and the build fails otherwise. The audit log, its hash and access matching are ordinal.

**Limit.** Letters newer than the Unicode version .NET carries can fold differently, so the app and the CLI can disagree on such a name.

**Status.** 1.0.0.

## The vault and its key factors

### T-20 — A stolen vault file

**Threat.** Someone holding a copy of the vault guesses its password offline.

**Mitigation.** KDBX4 provides encryption, Argon2 key derivation and integrity, and keypaste adds no cryptography. A key file or YubiKey adds a factor a copied file lacks (T-27, T-37).

**Limit.** Protection rests on the passphrase: offline guessing has no rate limit, and a recovered passphrase opens older copies too. The audit file stays plaintext (T-5, T-9).

**Status.** `v0.3.0`; Twofish vaults 1.0.0.

**Protected by.** [A standard KeePass file](docs/security-features.md#a-standard-keepass-file).

### T-26 — Restoring a backup while the app is locked

**Threat.** Someone who knows an earlier master password and can write the vault's directory restores an old copy, or a sync tool puts one in its place.

**Mitigation.** The unlock screen restores a backup only after opening it with its own credentials, restores only the checked bytes, and keeps the replaced vault first. Every keypaste save raises a count the vault carries, and an unlock that finds a lower count than this home last saw warns once.

**Limit.** Such a person can roll the vault back, losing the newer state's availability without disclosing anything; delete old copies after a password change. The warning refuses nothing, and misses a copy whose count is not lower or a first open in a new home.

**Status.** 1.0.0.

**Protected by.** [A standard KeePass file](docs/security-features.md#a-standard-keepass-file).

### T-90 — keypaste replaces a file the person marked read-only

**Threat.** Someone marks a vault's file read-only to keep it as it is, such as an archive or a copy others rely on. A save writes a new file and moves it into the old one's place, which needs only the folder's permission, so the mark alone stops nothing.

**Mitigation.** One check in Core reads the marks at every save, a second time just before the file is replaced, and at a restore: no write permission for any account, Finder's Locked box, Windows' read-only attribute, an immutable file, and a folder or disk that can't be written. A marked file is refused with its reason and nothing half done, whether a person, a command, an agent or a browser asked, and use counts and seen types are left out. The mark is read from the file, not from what the account may do, so an administrator or root is refused too.

**Limit.** Another program can still replace the file, and a mark put on between the last look and the replacement is too late. A file this account may not write but another may is no mark: it is saved where the folder allows it, so a vault shared by several accounts goes on working. While the vault is read-only, an Always allow kept as a rule can't be taken away or tightened, nor a folder's allow or a browser's pairing, since each change is counted in the vault: it goes on releasing until the vault locks, and again after the next unlock. Locking the vault stops it, and making the file writable lets it be taken away. A network or cloud folder that shows no marks is refused only when the save itself fails.

**Status.** Unreleased; keypaste 1.0.2 and earlier replaced a file marked read-only on macOS and Linux.

### T-27 — Naming a keyfile tells the machine where the second factor is

**Threat.** Code running as the user reads the process table, shell history, environment, configuration or `recent.toml` to learn where the key file is.

**Mitigation.** `--keyfile` and `KEYPASTE_KEYFILE` carry a location, never key material. `keypaste unlock-methods` takes a new key file only from `--new-keyfile`.

**Limit.** Anything running as the user learns where to look. A key file protects against someone holding the vault without it, not against code on the unlocked machine, and a lost key file cannot be reconstructed.

**Status.** 1.0.0; `v0.3.0` has no key files.

### T-28 — A keyfile that is any file at all is one edit from losing the vault

**Threat.** No attacker: an edit, a re-encoding or a sync tool rewrites a file used as a key file, and the vault it keys is lost.

**Mitigation.** keypaste opens all four KeePass key file forms, warns on every open with the any-file form and never creates one. It writes only KeePass XML key files, never over an existing file.

**Limit.** With the any-file form, any change to the file's bytes loses the vault for good. Anyone who can read a key file has that factor.

**Status.** 1.0.0; `v0.3.0` has no key files.

### T-37 — A YubiKey protects a copied vault, not an unlocked one, and a lost key locks it

**Threat.** For a vault that needs a YubiKey: someone with a copy of the vault, malware driving the plugged-in key, or losing the key.

**Mitigation.** The desktop derives the key as KeePassXC does, and every save draws a fresh challenge, so a copied file needs both the password and the key's secret. Settings warn about loss first.

**Limit.** Nothing protects an open vault from a same-user process, and malware driving the key can get its answer. A lost key locks the vault for good unless a second key was programmed with the same secret. The CLI cannot open such a vault, and nothing has been tested against a physical YubiKey.

**Status.** 1.0.0.

**Protected by.** [A standard KeePass file](docs/security-features.md#a-standard-keepass-file).

### T-44 — Quick unlock stands in for the master password after a lock

**Threat.** Anyone who can pass Windows Hello or Touch ID as this user, or who knows the Mac's login password, reopens the vault after a lock without the master password, or a same-user program obtains the copy's key and reads the app's memory.

**Mitigation.** At a password unlock the app keeps the composite key's parts sealed in memory only, under a key only quick unlock gives back: on Windows a Windows Hello signature, on macOS 32 random bytes in a keychain item that a fingerprint enrolled when it was made, or the Mac's login password, releases, or the password alone on a Mac whose keychain refuses a fingerprint, kept on that Mac alone, never synced and deleted when the copy is dropped. Uninstalling keypaste deletes its Windows Hello key and any Touch ID keys a crash left. Windows Hello or Touch ID asks on every keep and resume, and only the person's lock, from `Ctrl/Cmd+L`, the menus or the menu bar or tray, the idle lock and, unreleased, the locks on sleep and with the screen allow a resume. Adding or removing a fingerprint stops a fingerprint reading Touch ID's copy; Apple does not say whether the Mac's password still reads it. Only keypaste's Developer ID build reaches the keychain item. Unreleased: nothing is kept or asked after a password until the person turns it on for that vault on that computer. The choice is in the computer's own settings, never in the vault, and a setting that is missing or unreadable is off. Turning it off drops the copy and its key at once. That question at a password unlock comes before the vault opens. Until the person answers, the vault is locked to the window, agents, terminals and browsers alike, requests waiting for it keep waiting and expire as before, and no request to it is decided under the system's prompt. The vault then opens once for all of them, whatever the answer, since it is not a second factor: a cancel or a failure only keeps no new copy. Any lock meanwhile, the idle lock and `keypaste lock` included, ends the unlock at once, and a lock of every vault ends each such unlock before it waits for any vault's saves: the key's parts and the opened vault are wiped, and a later answer opens and keeps nothing. An earlier copy stays only if that lock allows a resume.

**Limit.** Anyone who passes Windows Hello, PIN included, whose fingerprint was enrolled, or who knows the Mac's login password can reopen the vault after those locks. A same-user program with the key and a read of the app's memory gets parts that open every copy of the vault, and a kept copy has no maximum age. Nothing has been tested against a real Windows Hello; Touch ID was seen on one Mac, with the notarized app, on 2026-11-23; the Mac's password in its place has not been seen on a real Mac.

**Status.** 1.0.0, Windows and macOS; uninstalling deletes the keys 1.0.2; off until turned on, unreleased.

**Protected by.** [Locks and clears on its own](docs/security-features.md#locks-and-clears-on-its-own).

### T-72 — The vault records when and how often each item was copied

**Threat.** Each item's KeePass last access time and usage count say when the person last copied one of its values in keypaste and how often, so whoever can open the vault, in keypaste, another KeePass app or a backup or synced copy, learns which accounts the person uses and when.

**Mitigation.** Only the person's own copy in the app counts: an agent's release, a browser fill and `keypaste get`, which opens the file itself, are not counted, and the first two are recorded in the audit log. An item counts as used only while its access time is later than its last change, so the edits KeePass 2 and keypaste 1.0.0 counted, and the access times importers set, make nothing a recent item; the count only breaks ties. The two values are inside the encrypted file like every field, and a use changes no modification time or history version. They are written with the next save, or by one save at lock, quit, a reload or an unlock replacing the vault, never a save per copy. At a lock with uses pending, requests are refused and values hidden at once; the save then reads its file back (security law 12) before the key is dropped. A save of uses alone that would need a merge or a hardware key's touch, convert an older format, leave out another program's data, or write a file no longer at its path drops the uses instead.

**Limit.** Whoever can open the vault reads them, and backups and synced copies keep them as they keep everything; nothing turns the count off. A merge keeps the later time and the larger count, so a use on one device shows in every copy. For the moments the lock's save takes, at most 10 seconds, the key stays in memory after the window shows the vault locked (T-23); an unlock that waited that long says the uses were not kept.

**Status.** 1.0.1, with its tests.

## Runs, tokens and share links

### T-30 — A run asks the session for a whole stage's values

**Threat.** Anything running as the user that can start `keypaste run`, an agent with a shell included, asks for all of a project stage's values while the app has the vault open.

**Mitigation.** A run from a terminal or an agent is released only after the person allows it, Allow once only (T-34); no agent setting releases it. A terminal's `keypaste run` asks the app whenever it has the vault unlocked, so it is recorded by the app like an agent's, where opening the vault itself left no record; `--session` asks only the app. While the app has the vault locked, `keypaste run` in a terminal waits up to 45 seconds as a row naming the command, with or without `--session`. It never asks for the master password in the terminal then. Once the vault is unlocked it asks the app as above. Otherwise it is refused, recorded by the app, and told to run again once the vault is unlocked. With keypaste closed, a run in a terminal first starts the app installed beside it, then waits the same way (T-81). A start that fails, or an app that never opens at the vault's unlock within 45 seconds, refuses the run and names `--no-session`. Unreleased: so does an app that is there and that the run can't reach, since it may have the vault open. The shell hook only puts a row up, so the prompt never waits; the first prompt after the unlock loads the stage. With keypaste closed, the hook starts the app once on entering the folder and returns at once; unreleased, an app it can't reach is named and none is started. The prompt shows the project, variables, items, command and directory, never a value. The desktop app starts no run of its own. Every run is recorded before its set is released (T-6), and the values go only to the child's environment.

**Limit.** The command and directory are the runner's claim, so allow only a run you started. A terminal's shell hook asks for a whole set too, under its own per-terminal allow (T-65). The child keeps its values after a lock. A `keypaste run` opens the vault itself with the master password, unlogged, in these cases:

- No keypaste app has the vault open that the run can find, and none is started for it. Nothing is started for a command installed alone, without a terminal, on Linux with no display, or on a Mac with `KEYPASTE_HOME` set.
- Its standard input is piped. It then reads the password from that input, so the line is never left for the child.
- It has `--no-session`.

That is the person's own act and a known limit until logging ships, as it is for `get`, `show --reveal` and `project export --reveal`, which open the vault themselves.

**Status.** 1.0.0; waiting while the vault is locked, and starting a closed app, 1.0.2; `v0.3.0` has only the standalone `keypaste run`.

**Protected by.** [Runs asked every time](docs/security-features.md#runs-asked-every-time).

### T-87 — A File variable served to a run

**Threat.** A File variable, an attachment such as an SSH key that a run needs as a file, is written to disk for the run and left there, or another process or user reads it while it is served.

**Mitigation.** keypaste serves the content from its own memory while the run lasts, and the variable holds the path (law 4). On Linux it is a memfd set to 0400 before it is sealed against writing, shrinking and growing, passed as `/proc/<keypaste's pid>/fd/N`, so a tool that closes the descriptors it inherited, as ssh does, still opens it. On macOS it is a FIFO, mode 0600, in a folder of its own, mode 0700, refilled for each reader in turn; its content passes through the kernel and never reaches the disk, only its name does. On Windows it is a named pipe with a random name, a DACL granting the current user alone, remote clients rejected and the first instance required, so a process already holding the name is refused rather than joined; its buffers are in the nonpaged pool. A file that can't be served starts nothing (law 7), a macOS reader that reads nothing for a while is given up on, and the end of the run stops serving, removes every pipe, folder and descriptor, and zeroes the content held. The shell hook loads no File variable. Tests cover each system's path.

**Limit.** Any process running as the person can read a served file while the run lasts (assumption 1). On macOS and Windows a reader can't seek in it, learn its size or map it, and two readers opening a macOS FIFO at the same moment share one stream; a tool that needs those needs the person's own export, which writes the file to disk. A memfd's pages can be swapped like keypaste's own memory (T-18). A macOS run folder left by a keypaste that was killed keeps an empty FIFO's name, never its content, until the next run that serves a file removes it. The macOS path has been run on a developer's Mac only, and runs in CI first on the release tag's run.

**Status.** Unreleased.

**Protected by.** [Runs asked every time](docs/security-features.md#runs-asked-every-time).

### T-31 — A committed reference file chooses what a run injects

**Threat.** Whoever controls a cloned repository's `.env.keypaste` chooses what a run or the shell hook injects, including literals such as `HTTPS_PROXY` or `NODE_OPTIONS` that send secrets elsewhere, or which project, stage or vault it reaches.

**Mitigation.** A folder's file is used only once its seal holds: an HMAC-SHA256 under the seal key in its project's record, which only someone holding the vault has, over the format version, key ID, project ID and every other line, with line endings normalised. Before the seal holds keypaste reads only those three values; nothing in an unverified file chooses a stage, a vault or a format, and a second project line, a seal anywhere but last, a line after it, another format version, bytes that are not UTF-8 or a NUL are refused. A file whose seal fails or is missing is never used as it is: the app shows it against the copy last verified on this computer and seals it only at the person's Seal again, after checking the file still holds the bytes shown; a comparison longer than the prompt shows whole, or with a line too long to show, is never sealed from the prompt, and `keypaste project use` prints the whole comparison and every literal with its value, a file with no project line as it will be sealed with what was rewritten, and seals only at `y` or `--yes`. Then the folder must be allowed on this computer (T-76). The project is the one the header's ID names, found through the app among the vaults it has unlocked, refused when two hold it; when that is not the vault the run asked, Allow this folder and the release prompt name it and the audit line records it as `released_from` (T-5). A request naming another project than the file is refused before anything is asked or written; a run with the vault opened here checks the ID in that vault; the file loads its stage, `dev` unless the person chose another, and a line under the header may name only that project's variables, stage-free, or a literal. `run` and the hook use the nearest file at or above the folder, stopping at the repository's root or the home folder, never a parent's when the nearest fails, follow a link only to a file inside its own folder, read only a regular file, through the same open file that was checked, and on macOS and Linux pass over a file another user owns, the only check above the home folder, and refuse one whose owner cannot be read; on Windows, which reads no owner, the search goes up only to the home folder or a repository's root. A run with the vault opened here lists every literal once the file verifies and before anything is released; through the app, its prompt lists them. The hook never reads the file's lines: it sends the bytes to the app (T-65). A project verb without a project takes the folder's only through the same seal and the folder's Yes: with the vault opened here it checks both, and while the app holds the vault it sends the file's bytes with an edit that names no project, which the app verifies and allows as for a run, refusing a project in another vault, before it asks about the change; the file's project line alone never chooses where a write lands. A file without a project line, as 1.0.0 wrote, is refused by `run`, the hook and the app.

**Limit.** A teammate who holds the vault, or held it before the key was rotated (T-75), can seal any literal into the file, and a literal they sealed loads without a question; the run and the app's prompt list every literal, and Seal again counts every literal a change adds, shown or not. A file the person names with `--env-file` is used sealed or not, and its literals, listed before the vault opens, are the person's to read. A stage-free reference, `kp://<project>/<KEY>`, resolves against whatever stage the person chooses: `--stage`, else the stage chosen in the terminal with `keypaste stage`, else, only with a terminal attached, `dev`; a run with none refuses rather than assume one. A cloned file can therefore reach a stage its author never named, so a protected stage such as `prod` is released only as it always is: asked about live in the app, never under an earlier approval, or with the master password typed for that run. An agent's `run` and `keypaste share` take only the stage-named form. A reference that lost its stage by mistake resolves against the chosen stage instead of being refused; the run names the stage it resolved. A reference's `?id=` resolves to the variable its ID names now, which can be another name than the line spells: the run says so in a warning naming the variable, and the ID never moves a reference to another stage. An ID is followed only within the project the line names, or the project that had that name before a rename, so a file `run` accepts for this folder's project cannot reach another project's value through an ID; an ID that names another project's variable, a removed variable, a gone item or field, or more than one variable is refused, never resolved by its name instead. The vault's records decide what an ID names, so whoever can edit the vault can point an ID at another variable of the same project, as they could edit the value itself.

**Status.** 1.0.0; stage-free references, variable IDs, the seal and the folder's Yes 1.0.1.

**Protected by.** [Sealed project files](docs/security-features.md#sealed-project-files).

### T-32 — A scoped token is a bearer credential

**Status.** Withdrawn in 1.0.1, which removed scoped tokens and bundles: `keypaste token`, `run --token` and `run --bundle` run nothing and say they were removed, and the app no longer has Scoped tokens. A later release's machine identity, never called a token, is to give CI its own access. Until then a CI job can pipe the master password of a vault that holds only what the pipeline needs to `keypaste run --no-session` ([Run in CI](docs/run-in-ci.md)), so the secret it holds is that vault's password and reaches only that vault.

**What remains.** Tokens already in a vault stay in its `.keypaste/tokens` group untouched, so the vault opens and saves as before, and 1.0.1 verifies none of them. A token still works through a vault open in keypaste 1.0.0 until it expires, and a bundle, which can't be revoked, still opens with its token in 1.0.0's CLI. A person who used either rotates the values it covered once the job has moved.

### T-33 — Whoever holds a share link can open it

**Threat.** Anyone holding a share link, a chat unfurler included, opens what it carries, and whoever controls the share service, or a page that hands keypaste a link, tries to make it show or fetch something it should not.

**Mitigation.** `keypaste share` and the app encrypt on this machine and upload only ciphertext, with the key in the link's fragment. Links have a view limit and expiry and can be revoked. A link can also need a passphrase, sent another way than the link. The app leaves that to the person: each new link starts without one, and the sheet says whether the link alone opens it before it is made and after; a generated passphrase of six words, or a typed one of at least 20 characters, is shown hidden before and after the link is made, and wiped once the sheet closes or the vault locks. The made link, which can open the item by itself, stays in the clear until then, but is drawn as the passphrase is: the accessibility layer holds its name and never the link, and a selection of it copies through the clipboard that clears itself. The CLI seals with a generated one by default, its `--no-passphrase` turns it off, and `--passphrase` takes a typed one of at least 20 characters. A link opens only in keypaste: share.keypaste.com's page never decrypts or shows a value and offers Open in keypaste, so no browser holds the plaintext. Loading share.keypaste.com's page, however often, and handing a link to keypaste read only the free check, which spends no view. For a link this version makes, which tells the service so as it makes it, the free check says only whether the link opens, its opens left and its expiry: it carries neither the sender nor the envelope's passphrase check, which come only with an open, so guessing a passphrase offline needs a spent view. The sheet and `keypaste share open` say how many times the link still opens before an open spends one, and the CLI asks first unless `--yes` is given. keypaste checks the link's key and any passphrase once the open has fetched the envelope, keeps that envelope so a mistyped passphrase is tried again without another view, decrypts on this machine, keeps what it read on screen until it is added to a vault or the person closes it, asking first while the link will not open again, and drops it then. The service refuses a passphrase link this version made to an app that does not say it asks for the passphrase after opening, as keypaste 1.0.0, which read the check from the free check, does not, so 1.0.0 spends no view on a link it could not open. A link 1.0.0 made keeps the free check and open it was made with, so it opens in either version. A `keypaste:` link is read only in its exact shape, fetches from api.keypaste.com, and fetches from another host only once the person agrees to that host, named, in the sheet, or passes `--from <host>` to `keypaste share open`. What a share holds is the sender's text: the sheet sanitizes it and the CLI prints no value holding control characters except under `--json`. The sheet names the sender only once the link opened, as an address keypaste.com attests, and says before Open whether the open names the person's keypaste account to the sender, as, unreleased, `keypaste share open` does before it asks, saying `opening tells its sender you received it as <address>, and when`; each sends the sign-in only then, and a sign-in the service refuses opens nothing rather than opening without it.

**Limit.** Anyone holding the link opens it until it runs out, and a link made without a passphrase, as the app makes unless one is chosen and the CLI with `--no-passphrase`, gives its whole content to anyone who gets it, such as whoever reads the message it was sent in. Its view limit and expiry only bound how often and how long it opens: an intercepted link opened first gives its content away and, on a single view, leaves none for the recipient, who learns of it only then. Whoever spends a view of an intercepted link gets the envelope and can test passphrase guesses offline, so only a long passphrase, such as the generated one, protects it then. A wrong passphrase is found only after the view is spent; the opened envelope stays for a retry, but closing the sheet, a lock keypaste must make, or `keypaste share open` ending after its tries loses that view. A link made against a share service without this change, such as keypaste.com before its service is updated or another host through `--endpoint`, keeps that service's free check, which may name its sender and carry its passphrase check. A link made by keypaste 1.0.0, before or after this change, still names its sender and carries its passphrase check in the free check, so its passphrase can be guessed offline without a view until it expires, at most 7 days after it was made. keypaste 1.0.0 opens a passphrase link made by this version only once updated: the service refuses it before a view is spent, and 1.0.0 says only that the service refused the request. A link made on keypaste.com names its keypaste account and email address to the service, which keeps them for 30 days from when the link was made, also after its last view, its expiry or a revoke, and gives the address to whoever opens the link; deleting the account removes them at once. Opening a link tells its service this computer's IP address, and, from the app while signed in, and unreleased from `keypaste share open` too, the opener's address, which the sender reads until 30 days after the link was made. Who sent a link and who opened it is keypaste.com's word, not signed by either app, so a compromised service could name anyone; signed shares come with keypaste Cloud. The service spends a view as it sends the envelope, before keypaste can decrypt it, so the view is lost when that answer never arrives, which the sheet says may have happened, or when the envelope was altered on the service, which it says did; a lock keypaste must make, such as the idle lock, drops a share on screen and the unlock screen says so. Before 2026-11-29, test builds and share.keypaste.com's viewer opened links in the browser, so the plaintext of a link opened that way was in a browser; no published release opened links there.

**Status.** 1.0.0; the free check without the sender or the passphrase check for links this version makes, the passphrase checked after the open and generated by default 1.0.1. The app's passphrase as a choice, off until chosen: unreleased.

**Protected by.** [Encrypted share links](docs/security-features.md#encrypted-share-links).

### T-34 — A run's request is the runner's claim

**Threat.** A same-user process repeats a command a person once allowed, to have a stage's values released again.

**Mitigation.** Every `keypaste run` that asks the app without its launch pass is a new request offered only Deny and Allow once, and no rule or remembered answer releases it. The shell hook's Allow in this terminal is the one remembered answer, and it releases only to the shell it was given, until the lock (T-65).

**Limit.** What a run says it will start is its claim (T-30).

**Status.** 1.0.0.

**Protected by.** [Runs asked every time](docs/security-features.md#runs-asked-every-time).

### T-35 — A run keeps values out of the result, not out of the agent's reach

**Threat.** An agent that names the command, and can often edit what it runs, uses the `run` tool to get at the values given to it.

**Mitigation.** The tool exists only under `--allow-run`, for labels the person turned run on. Every command is asked, Allow once only, showing the program, arguments, directory and reason and naming every variable it would release, none behind a count, and output is scrubbed of each value and each secret piece a placeholder filled into one; a known plain field's own value, such as a database's port, is left, since scrubbing it would mangle the output and it holds no secret.

**Limit.** A rule for one exact command is permitted and not built; today every command is asked. An approved run can leak a value encoded past the scrubber, to a file or over the network, and any same-user process can read the child's environment. Runs give no confidentiality against an agent with its own shell.

**Status.** 1.0.0; scrubbing placeholder pieces unreleased.

**Protected by.** [Runs asked every time](docs/security-features.md#runs-asked-every-time).

### T-65 — A terminal allowed to load a stage keeps loading it

**Threat.** A program running in, or after, a terminal the person allowed has the stage's values loaded into its environment without being asked: an agent CLI started from that shell, a process that reuses the shell's process id, an agent that runs `keypaste` from its own shell, or one typing into an editor's terminal. A value or name chosen by whoever writes the vault makes the shell run code, or a shell writes a value somewhere it stays.

**Mitigation.** A shell load is asked the first time in each shell, Deny or Allow in this terminal, naming the project, stage, folder, the shell and the app it runs in, and every variable it would release, none behind a count. The allow is held only in the approver's memory, for that shell's process id, start time and, on Linux and macOS, terminal as the system reads them, and only until the vault locks; a reused id has another start time and is asked again. The asking `keypaste` must be the shell's child, or reached only through subshells of the same shell program, so Node, an agent's CLI or any other program in between is refused unasked, and on Linux and macOS a shell with no terminal is refused. A reload under the allow is released only for the same names, items and protection the person saw, an item made later under the same name being another, and, for a folder's file, the same verified text, so a changed literal value is asked about again. A protected stage never loads into a shell. In VS Code's and Cursor's terminals, where an agent can type, Deny is the default, the allow is not drawn as the primary, and the card says so. A refusal, or a question nobody answered, holds that shell back for a minute (T-11), and another shell is asked on its own. Every load, each reload included, is recorded before it is released, as `prompt` or `shell-grant` (T-6, T-16), and asking whether an allow still stands releases and records nothing.

For a folder, the hook must have automatic loading enabled in the releasing vault's authenticated permissions on this computer (T-76). The app checks that choice before release and again when the shell asks whether a grant still holds. A grant covers the releasing vault and canonical folder too. Turning the setting off unloads at the next prompt and leaves the usual approval for an explicit run unchanged.

On the terminal's side, `keypaste hook export` never opens the vault, answers only with a terminal on its standard input and standard error, and loads nothing where `CLAUDECODE` or `CODEX_SANDBOX` says an agent runs the shell. The folder is the one holding the nearest `.env.keypaste`; a folder with none, or whose file has no project line, loads nothing. The hook reads that file whole, at most 32 KiB, never parses its lines, and sends its exact bytes to the app, which verifies the seal and the folder's Yes and resolves from those bytes (T-31, T-76); a file larger, or one keypaste can't read the same way every time, loads nothing. The shell keeps a digest of the file, so a file that changes after a load unloads and is asked about again. The hook runs only from the prompt of an interactive shell, so `-c` shells and scripts never load. Each value is quoted for its shell (single quotes for zsh and bash, fish's own, JSON for PowerShell, which sets each value with `[Environment]::SetEnvironmentVariable` and runs none of it), a value holding NUL is refused, and a name that changes how the shell runs or finds programs, such as `PATH`, a prompt, `IFS` or a loader variable, is never loaded and is named on the terminal. Nothing is written to disk: no here-document, tracing off while the hook runs, nothing in history, and the shell's state between prompts holds names only. The hook's `keypaste` function also hands that state to a `keypaste run` typed in the shell, in `KEYPASTE_HOOK_STATE`, which the run passes to no command it starts. A run trusts that variable from any environment, such as an npm script, a Makefile or an `.envrc`: it can only choose a stage `--stage` could, so a protected stage is still asked about. Deny or Ctrl+C holds for that terminal until it leaves the folder; leaving or a lock unloads at the next prompt and puts back each earlier value. Just before `claude`, `codex`, `cursor-agent` or `aider` starts, zsh, bash and fish stop exporting the loaded names, and export them again at the next prompt.

**Limit.** Whatever the shell starts inherits the loaded values, and keeps them after a lock. Renaming or removing a stage in the app, or renaming or deleting its project, ends every grant to load it: the terminal unloads its values at its next prompt and asks once a stage it can load is chosen. But a stage or project renamed on another device or by another program keeps a terminal's grant and values until it leaves the folder; one made since under the old name is asked about. Stripping them from agent CLIs reads the command as typed, so a tool started through a script, `npx`, another name or another program still inherits them, and PowerShell never strips. A shell started inside a loaded one inherits the values and never unloads them. The folder is the hook's claim. A same-user process can read the shell's environment, type into the terminal, or start a real interactive shell under a program it controls (assumption 1); the agent markers are advisory, since an agent can unset them. Which app a shell runs in is read from its parent processes, so Deny is the default only where that names VS Code or Cursor. Windows reads no terminal, so there the binding is the process id and start time alone. Values already loaded stay in the shell after a lock until its next prompt.

**Status.** 1.0.0; the folder's sealed file 1.0.1.

**Protected by.** [Runs asked every time](docs/security-features.md#runs-asked-every-time).

### T-42 — A launch pass is a bearer for one run

**Threat.** A same-user process reads the launch request or the run's environment and presents the launch pass first, receiving the values a macOS Run started with.

**Mitigation.** On macOS the app hands Terminal no value, only a 32-byte pass in an owner-only file. A pass works once, for two minutes, within its unlock, for the exact request and set the app resolved, and never appears on a command line. A press alone earns no pass for a protected set.

**Limit.** A same-user process can present the pass first; the person's window then says it was used, and Activity shows both requests. Only Terminal is supported.

**Status.** 1.0.0; an unsigned bundle's launcher runs only once its quarantine is cleared.

**Protected by.** [Runs asked every time](docs/security-features.md#runs-asked-every-time).

### T-62 — A share token is a bearer for making links

**Threat.** Anyone who copies the keypaste account's token from `~/.keypaste/account.json`, or gets the person to confirm a sign-in they did not start, makes share links as that account: they can use up its quota, put on keypaste.com what the account is then blamed for, or delete the account and its live links.

**Mitigation.** The token only makes share links, names its account on a link the app opens, and manages its account; it reads no vault, carries no key, and is sent to api.keypaste.com alone. The file is owner-only, the service keeps only its SHA-256, it is deleted after 180 days unused, and Sign out of every computer or `keypaste account logout --everywhere` revokes every copy. A sign-in link works once, within 15 minutes. Its page confirms nothing: it hands the link to keypaste, and keypaste confirms it only when this computer asked for that sign-in, which it keeps in the owner-only `~/.keypaste/account-pending.json` until it ends, so a link mailed because somebody else asked to sign in as you finds nothing to confirm and keypaste says it was started on another computer. Where the link opens on a computer without keypaste, its page shows a code that only the computer holding the sign-in's poll secret can send, five tries at most. An account makes at most 50 links a day.

**Limit.** A same-user process can read the token and the pending sign-ins (assumption 1), and so can a proxy or certificate setting in the person's shell, such as `HTTPS_PROXY` or an added root certificate, on the token's way to api.keypaste.com. Once a day's 300 sign-in emails to new addresses are used up, a sign-in answers differently for an address that has an account, so on such a day anyone can learn whether an address has one; making the day that busy takes a few hundred sign-ins from a handful of connections. Someone who starts a sign-in to the person's address and gets them to read out the page's code is still signed in as them. Unreleased: once its own removal has started, or has finished when run in a terminal, uninstalling signs this computer out on the service, waiting up to five seconds, and then deletes the file; if the service doesn't answer, the deleted token still works until it has gone 180 days unused or the person signs out of every computer.

**Status.** 1.0.0.

**Protected by.** [Encrypted share links](docs/security-features.md#encrypted-share-links).

### T-64 — Moving a folder's .env into keypaste could lose or leave its values

**Threat.** Import and convert to references reads a plain `.env`, the folder's or one chosen from anywhere, puts its values in the vault and replaces the file with `.env.keypaste`. A save landing while it runs, a step failing halfway or a `.env.keypaste` already there could delete values that never reached the vault, overwrite someone's reference file, or leave a `.env` that git still commits. Asking git about a repository could start a program its configuration names.

**Mitigation.** Everything is checked before anything is written, and one name the stage refuses stops the whole move. A line the person leaves out is only in the file, so the file can then be imported and kept but not converted. The review names each line whose value was cut at a ` #` or holds a `$NAME` or `${NAME}` stored as written, says above its buttons that converting deletes the file and can't be undone, and how many comment lines and cut values go with it without showing them, and converts only from its own button. The values reach the vault first; `.env.keypaste` is only ever created, never written over a different one; `.env` is added to the folder's `.gitignore`; and the old file is removed last, only while it holds the bytes that were read, and kept, saying so, when it changed, by the rename-then-check `project import` uses. A failed step stops the rest and says how far the move got. keypaste passes git only file names, with `core.fsmonitor` off, and warns when git tracks `.env`. The `.env.keypaste` it writes is sealed and works whether git tracks it or ignores it, so an ignored one is not warned about.

**Limit.** Deleting `.env` removes neither a copy in git history, in every clone, nor one in a backup. Without git installed, whether `.env` is tracked is not checked, and the move says so. The values exist as ordinary strings while the move runs, as in every `.env` read. There is no undo: the values stay in the vault, and the file's comments and layout go with it. 1.0.1 and 1.0.2 kept the original protected in the vault so a conversion could be undone; such a copy is never shown or restored, and 7 days after its conversion, or if its date is ahead or can't be read, it is gone from memory at unlock and from the file at the next save. Backups and synced copies keep it until they roll over, and another KeePass app shows it as an ordinary item.

**Status.** 1.0.0; the sealed file and no warning for an ignored one 1.0.1; no undo and no kept original unreleased.

**Protected by.** [References, not values](docs/security-features.md#references-not-values).

### T-75 — A former holder of the vault keeps the seal key

**Threat.** Someone who could once open the vault, such as a teammate who left or a copy of the vault that leaked, seals a `.env.keypaste` for one of its projects, adding a literal such as `HTTPS_PROXY`, so it loads without a question in every folder that uses the project.

**Mitigation.** Each project's seal key is 32 random bytes in a protected field of its record item, made at the project's first seal, never in the database's custom data. Rotating the project's seal key, in Projects, writes a new key and ID; every file sealed under the old key then asks to be sealed again, except in the folders this computer allowed whose files still hold exactly the copy last verified on this computer, which keypaste seals again itself; a file sealed under the old key that this computer never verified, as a former holder could seal it, asks too. A sealed literal is listed by every run with the vault opened here and by the app's prompt.

**Limit.** Until the key is rotated, whoever held the vault can seal any file for its projects, and a run or the hook uses it once the folder is allowed (T-76). The old key stays in the record's history, which only whoever can open the vault reads. Two copies that each made a project's record keep both; only the primary's key verifies, so a file the other copy sealed asks to be sealed again. Rotating on a teammate's removal waits for team projects.

**Status.** 1.0.1.

**Protected by.** [Sealed project files](docs/security-features.md#sealed-project-files).

### T-76 — A sealed file copied to another folder

**Threat.** A sealed `.env.keypaste` proves who wrote it, not where it is: copied, by a repository or by hand, into another folder, it still verifies, so a folder the person never meant to link would load the project.

**Mitigation.** A folder uses its file's project only once the person allows that folder on this computer. Linking a folder or converting a plain `.env` grants that permission after the file verifies. Otherwise keypaste asks in the app or with `Allow? [y/N]` in the terminal of a run with no app. A run with neither cannot grant permission. The answer is folder → project ID, with folders compared after links are resolved, so a moved, renamed or copied folder asks again, and the prompt names the folder this computer allowed when the file looks copied from it. It is kept in `~/.keypaste/folders/<vault>.json`, sealed by an HMAC-SHA256 under the vault's own key over this home's identity, the vault's count of this home's changes to it, and every folder; a file edited outside keypaste, copied from another computer, or put back from before a later change counts as no answer, and every folder asks again. The Yes releases nothing. Each run and the hook still ask as their rules say.

When automatic loading is off for any link, the [folder file](docs/files.md) authenticates that choice for every link under a separate format version. Changing the choice advances the same counter as changing an allow. A verified copy update alone changes neither. A missing file after an allow was recorded in this home, or a file that fails verification, blocks automatic loading. An explicit run can ask again for the folder and records that new allow with automatic loading off.

**Limit.** As for agent rules (T-15), the seal authenticates the process holding the unlocked vault, not the person, so a same-user process holding it can seal any allow. A same-user process that deletes the home's identity file voids every folder's Yes, so each folder asks again (security law 13). A folder's allow lasts until it is removed in Projects; the file in that folder can change and still load, as long as its seal holds.

**Status.** 1.0.1.

**Protected by.** [Sealed project files](docs/security-features.md#sealed-project-files).

## Install, setup and release

### T-9 — Exfiltration and telemetry

**Threat.** Values, names or the audit log leave the machine through keypaste, its dependencies or a crash report (security laws 3 and 5).

**Mitigation.** The audit log stays local, and the bridge speaks only over standard input and output and a local pipe. The bridge and the relay may start the app installed beside them, a local program start that sends nothing (T-81). The build keeps keypaste's code off the network outside share links, the keypaste account that makes them, crash reports, the desktop app's update checks, `keypaste update` and the desktop app's requests for website icons, and packages are pinned by content hash. The update check stays on by default, and Settings turns it off: the desktop app asks dl.keypaste.com for the latest version 10 seconds after it opens and once a day, sending only the running version, until Settings › About › Check for updates automatically is turned off (T-67), and downloads a release a check finds; the bridge never checks, and the CLI asks only when the person runs `keypaste update`. Only the desktop sends crash reports, until the person turns them off (unreleased; before, once the person said yes), holding only code identifiers, the version and the system, shown exactly as sent. A vault or key file path that is a web address or a `data:` URI is refused before KeePassLib, which would read and write it over the network, sees it. For each website on screen in an open vault the desktop app asks icons.notinferred.com for its icon and saves the answer (T-24), naming the registered site and nothing else of the item, never a name of a private network or an IP address (unreleased); the library counts requests by website and day [without who asked](https://github.com/notinferred/icons#what-is-counted). Every request the app and the CLI make goes through one gate, which refuses it while Offline mode is on and ends one under way as it is turned on (unreleased); a rule test fails when code opens a connection anywhere else, and settings that can't be read count as Offline mode on. [What keypaste sends](docs/network.md) lists every request, what starts it, what it sends and what stops it, and with the update check and crash reports off, no account and no item with a website, a process test runs the app, the CLI and the bridge on a vault and fails on any request they make before the person asks for one.

**Limit.** Any package in the process could use the network, bounded only by its pin. Every request shows its server the sender's IP address. The update check is made without the person asking each time: until it is turned off, it tells dl.keypaste.com at each start and once a day that a computer at that address runs that version. A report shows api.keypaste.com the sender's IP address, and reports are on by default, unreleased, with nothing said in the app before the first one, which has not been checked against EU consent law. The icon library's server sees the sender's IP address with each website it is asked for, so while it answers it could link a run of sites to one address, and someone on the network sees that keypaste asks the library, not for which site. Offline mode holds keypaste's own requests, not those of the browser, of the system's checks of a downloaded update, or of an AI tool's own commands, a connection still being opened as it is turned on can go on opening for up to 5 seconds, carrying no request, and one already made can stay open, idle, for about a minute. The process test sees the CLI's and the bridge's requests only through the proxy .NET's HTTP client honours, so a connection or name lookup there outside that client would go unseen. A vault on a network share travels over that network, and on Windows a `\\server` path can send that server the person's NTLM credentials.

**Status.** `v0.3.0` for the stdio bridge, with no crash reports; crash reports and the update check on by default 1.0.0; the refused web address and the process test 1.0.1; `keypaste update` and starting the app 1.0.2; Offline mode, website icons and crash reports on by default unreleased.

**Protected by.** [Verifiable downloads and updates](docs/security-features.md#verifiable-downloads-and-updates).

### T-21 — The released binary is not the source you read

**Threat.** A compromised Actions runner, action or storage credential substitutes a download's bytes, or replaces an archive together with its checksum.

**Mitigation.** `release.yml` tests the binaries it uploads and checks the version and checksums, Actions and tools are pinned, and `publish-release.sh` publishes only to an empty destination. Every asset carries a Sigstore attestation, checkable with `gh attestation verify`.

**Limit.** The attestation cannot detect a compromised workflow run, which attests what it built. Builds are not reproducible. Binaries up to `v0.3.0` are unsigned; from 1.0.0 the Windows and macOS ones are signed, the macOS ones notarized, and the Linux ones stay unsigned. The `.deb` and `.rpm` reach a system through apt and dnf metadata signed with keypaste's repository key on a local computer after checking the release's attestation, so the key is never on a runner; a compromised run whose packages pass that check is still signed. A workflow, not the signing computer, uploads the signed metadata, and only once each signature verifies with the committed public key over the metadata the release attested, so a runner can publish what the key signed but cannot sign anything.

**Status.** `v0.3.0`, the first release with an attestation; desktop packages 1.0.0; the signed apt and dnf repository 1.0.2 ([RELEASE](docs/RELEASE.md)).

**Protected by.** [Verifiable downloads and updates](docs/security-features.md#verifiable-downloads-and-updates).

### T-67 — An update replaces the app

**Threat.** Whoever controls what dl.keypaste.com serves, or the network between it and the app, offers an older, altered or someone else's app, and the updater installs it in place of keypaste, which then holds the person's master password and vaults.

**Mitigation.** The updater asks only `https://dl.keypaste.com/latest.json`, follows no redirect, and sends only the running version. The feed names a version and nothing else that is acted on: the app builds the package's and checksum's addresses from that version under the same origin. A later version by strict semver is offered, never the same, an earlier one or a prerelease to a release. The package downloads into keypaste's home as soon as a check finds it, and installs only when the person chooses Update now, or at a quit 48 hours after this computer found the release, if the last check still offered it, while Settings › About › Install updates automatically is on, which, unreleased, it is not by default. It must match the release's published SHA-256, and is checked again by its platform before anything is replaced: on macOS the copied `keypaste.app` must pass `codesign --verify --deep --strict`, carry the running app's team ID and bundle identifier, be assessed by Gatekeeper as notarized Developer ID code and say the offered version, and it is swapped in by two renames only once the app has quit, the old bundle put back if the second fails; on Windows the MSI's Authenticode signature must be valid and name the running program's publisher, by subject and Artifact Signing's identity-validation usage, and the MSI's major upgrade removes the old version only once the new one commits; on Linux the AppImage is copied beside the installed one with its executable bit and renamed over it only once the app has quit. A refusal, a failed check or an interrupted download deletes what it downloaded and leaves the installed app as it was. Updating reads no vault, so it works while every vault is locked, and quitting into it locks them as any quit does. `scripts/publish-update-feed.sh` writes the feed only for a release `release-targets.json` records advertised for the app and the bucket holds whole, and never moves it back. Move to Applications, for a Mac copy run from its disk image or another disk, holds its copy in Applications to the same macOS checks before anything there changes, makes it without macOS's quarantine mark, opens a newer `keypaste.app` already there instead only if that bundle passes them too, and ejects only a volume `hdiutil` lists as a disk image.

**Limit.** On Linux the checksum is the only check: it comes from the same origin as the AppImage, so whoever can replace both there runs code on the next update, which installs at a quit with no click 48 hours after a computer found it if Install updates automatically is on, as for a downloaded AppImage (T-21); the app does not check the build attestation. A release workflow that signs with keypaste's own identity passes every check (T-21), and such a release installs at a quit with no click 48 hours after a computer found it, if Install updates automatically is on, unless it is withdrawn from the feed first. A quit installs only within 25 hours of a check that still offered the release, so a withdrawal stops installs on a computer only once that computer's next check sees it, at most 25 hours later; a release withdrawn in its last hours before a computer's 48 can still install there. A quit installs only when the person quits keypaste, never at a logout or a system shutdown. On Windows the MSI installs in the moments after the app quits, and opening keypaste again during them may defer the update. Whoever blocks or freezes the feed keeps the app on its version; Settings says when a check could not reach the origin, not that a release was withheld. A same-user process can change the package between its check and its install (assumption 1). The Windows publisher check rests on Microsoft's identity validation, and a renewed identity that changed its validation usage would be refused until the person installs the update by hand. The request shows dl.keypaste.com the IP address and the running version. A copy a package manager installed never updates itself, and keypaste tells one by keypaste's own record in that manager, such as Homebrew's receipt in its folder or Scoop's `install.json`; a same-user process that writes such a record beside an unpacked copy turns that copy's updater off, so it stays on its version until the person updates it. A `.deb` or `.rpm` from keypaste's repository is checked by the system against keypaste's repository key, which whoever holds it can sign with. The repository's metadata carries no expiry date (no `Valid-Until`), so whoever controls what dl.keypaste.com serves can keep offering an older signed metadata: installed copies stay on their version without a warning, and a new installation receives that older version, defects and all.

**Status.** 1.0.0; the download as a check finds it, the install at a quit, Move to Applications and copies a package manager installed 1.0.2; installing at a quit off by default unreleased.

**Protected by.** [Verifiable downloads and updates](docs/security-features.md#verifiable-downloads-and-updates).

### T-84 — A program installed beside keypaste

**Threat.** A separately installed program, such as a connector that manages secrets in a remote store, is closed, so nobody can read what it does with the values it receives, and a compromised or malicious one misuses them or asks for more than it should.

**Mitigation.** A program is closed only if it links no GPL code and never receives vault data or the master key (law 8). It receives only what the person's answer or a rule releases, as any tool does, and each release is logged. It publishes its interface and what it can and cannot see instead of source, and Trust boundaries hold its trust record once it exists.

**Limit.** What it does with a released value is the program's own, and the person can only read what it says it does. A release to it can't be taken back, and the remote store it reaches is a party of its own (T-12).

**Status.** Planned surface; no such program exists.

### T-39 — The terminal's `keypaste` is whatever its PATH entry or link names

**Threat.** Whoever can change what a PATH entry or link names chooses the program a terminal runs as `keypaste`, into which the person types a master password.

**Mitigation.**

- Each desktop install puts its own `keypaste` on PATH and replaces a file it did not write only after the person confirms, keeping it as `keypaste.keypaste-backup`.
- On macOS, the app tells the person when an earlier `keypaste` that is not this bundle's is on PATH.
- A `keypaste` that starts the app for a request starts only the app installed beside it, never one found on `PATH`. It follows its own links first, and the app must be a regular file there, no link, that can run.
- On a Mac it opens its own bundle through LaunchServices by path. On Windows it starts `keypaste-app.exe` from its own folder. On Linux it starts `keypaste-app` from its own folder, or the AppImage it runs from where `APPIMAGE` and `APPDIR` agree with that.
- The app is given the request's vault path after `--for-request`, which only selects it on the unlock screen, as a handed file does (T-29).

**Limit.**

- The macOS link is on every account's PATH and points into a bundle the installing account can write, so that account chooses what `keypaste` runs for every account, root included; it is the only limit that crosses accounts, and it is accepted.
- An earlier `keypaste` elsewhere on PATH goes unseen.
- Whoever can write the folder a `keypaste` runs from chooses the app it starts, as they already choose that `keypaste`. On Windows that folder is under the person's own AppData.

**Status.** 1.0.0; starting the app beside it 1.0.2.

### T-40 — Setup edits another program's configuration file and starts its command

**Threat.** Setup edits AI tools' configuration files, which hold other servers and their tokens, and starts their commands, so a bad edit or a same-named program can turn that against the person.

**Mitigation.** No vault secret enters these files (security law 4). Setup shows each edit and its backup, changes only keypaste's entry, leaves alone a file that does not parse or changed since read, and replaces it by one rename. Tools are found only in absolute PATH entries and documented install folders. Unreleased: the app's Connect starts a tool's command only after the person picks that tool, and an uninstall only to take keypaste out of it, looking also in the folders of the Node versions nvm installed, the newest first. Finding the tools, which the app does once after each unlock and as Agents or Suggestions opens, reads their files and starts and writes nothing. When Locate… finds a vault's file moved, the app rewrites, without asking first, the entry of each tool whose `--vault` names the old place, once the vault opens at the new one, so a different file picked by mistake never takes the pin; it rewrites only an entry that is exactly what setup writes, with no member a rewrite would drop, such as an `env`, a working folder, a tool filter or Codex's `enabled`, and checks it is still that entry as it writes, by setup's own plan. Afterwards it names each tool it changed, where that tool's file's first original is kept, and each it left alone, with the `keypaste setup` command to run.

**Limit.** A tool writing its file during keypaste's edit loses that write, and the backup keeps the original's tokens. An install link names the person's home and vault paths wherever it is pasted. A tool with its own command can change its entry between keypaste's last read and its `mcp add`; and when that add fails after the removal before it, the tool holds no keypaste entry until setup is run, which the app says. A KeePass file carries nothing that says it is the same vault, so the tools follow the path the person located: a different vault picked there and opened is the one they reach from then on, named in the notice that follows.

**Status.** 1.0.0; `v0.3.0`'s `keypaste setup` runs Claude Code's and Codex's `mcp add`; Locate…'s rewrite 1.0.1; Connect's command only after a pick, and an uninstall's only to remove, unreleased.

## Browser fill

### T-48 — The browser relay holds released passwords in plaintext, and anything can start it, or ask to pair

**Threat.** A same-user process starts the relay as a browser would, or speaks its pipe, to get logins released to a browser or a pairing.

**Mitigation.** The relay holds no vault and cannot reach the vault's unlock methods or the audit log, and a browser's connection may only pair, list a page's logins by name and release the one picked. It may also fill a picked login's one-time code, ask for a generated password, propose saving a new login or updating a login's password, which only the person's answer makes (T-68), and ask for an unlock that finishes its request (T-69). An extension's request to unlock that names no pairing only puts one row on the locked app's unlock screen, which wakes nothing (T-81). Next extension: before pairing, a press on Open keypaste may also start the app, which answers with nothing but that it did (T-81). Pairing needs the person to confirm a six-digit code the extension also shows. A refusal holds pairing requests back for a minute, doubling up to an hour.

**Limit.**

- A same-user process can read decoded logins in the relay's memory, and get what pairing and fills allow (T-59).
- It can propose saves and updates, wake the unlock, and put rows on it (T-68, T-69, T-81).
- A person who pairs without comparing the codes can pair that program.

**Status.** 1.0.0; one-time codes, generated passwords and saves next extension, the app's side 1.0.1; a browser's unlock next extension, the app's side 1.0.2.

**Protected by.** [Pick-to-fill](docs/security-features.md#pick-to-fill).

### T-49 — Another program answers keypaste's host name

**Threat.** A same-user program writes a manifest for `com.keypaste.browser` where a browser looks first, so the browser starts it and sends it the pairing key.

**Mitigation.** Settings › Browser and `keypaste browser` name the program each browser starts. Settings asks before replacing another program's manifest. `keypaste browser on` replaces one only with `--replace`, and the app's own setup, at start and every 30 seconds, never does, nor over one found there when it writes. When a browser's manifest that was keypaste's becomes another program's, the running app says so once, in its window, at the next unlock if every vault is locked (unreleased), and in a notification on macOS and Linux; `keypaste browser on --found` names it in the terminal and leaves it for the app to say.

**Limit.** keypaste reads the manifests at most every 30 seconds while the app runs, so a replacement can answer the browser before keypaste says so, and while the app is not running it is said at the next start; on Windows, with every vault locked, only Settings shows it (T-50). To find keypaste's extension, the app lists the folders in each browser's profiles folder and asks only whether `Extensions/<id>` exists in a Chromium-family profile named `Default` or `Profile <n>`, and whether `prefs.js`, `extensions` and `extensions/browser@keypaste.com.xpi` exist in a Firefox or LibreWolf profile; it opens no file there. A same-user program can make those names to have keypaste set a browser up, which only names keypaste as the host. LibreWolf reads its own folder before Firefox's, which keypaste neither writes nor reads, so a manifest there answers LibreWolf while Settings shows keypaste on.

**Status.** 1.0.0; `--replace`, the app's setup and its notice 1.0.1.

### T-50 — A pairing is a bearer key

**Threat.** Whoever reads the pairing key from the browser profile and can reach the approver's pipe uses the pairing, or a same-user program edits `~/.keypaste/browsers.json` to add or revive one.

**Mitigation.** `browsers.json` holds each key's hash, never the key, and a pairing counts only while an unlocked vault vouches for it with an HMAC. Settings lists pairings with their last use, and Remove ends one. A pairing alone lists names; a login fills only on a pick the extension reports (T-59).

**Limit.** A same-user process can read the profile's key and use it, since KeePassXC's protocol has only that key as proof. The seal authenticates the process holding a vault, not the person.

**Status.** 1.0.0.

### T-58 — A page that is not the item's site

**Threat.** A page made to look like the item's site gets its login filled: a lookalike domain, another tenant of a shared host, a hostile subdomain, plain `http`, or a form posting elsewhere.

**Mitigation.** The extension takes the address from the browser's tab and refuses login forms in cross-origin frames. Next extension: a frame's address comes from the browser's word for the frame, never the page's, and a frame is offered only its own logins, never the tab's: an `https` one of the page's own site, the same registrable domain and scheme, as that site's page, and one of another site only as T-80 says. An item matches only its own host or subdomains within one registrable domain, on the same scheme and port, by its website or a further one in a `KP2A_URL` field, or a KeePassDX `URL_n` field, which lists the login on that site as a `KP2A_URL_n` field does. On `http` pages, single-label hosts and forms posting to another site, keypaste's list warns before the pick. Next extension: an item's own switch, off by default, widens it to any page on its registrable domain, and a library of sites that share one sign-in, reviewed before it ships, lists the login on the sites it groups (T-70); the list names the site either way.

**Limit.** A person can fill a lookalike they misread. Whoever controls a subdomain of the item's site gets its login when the person picks it there, and anyone on the network can answer for an `http` page. Next extension: a widened match or a library group extends that to every page of the domain and every grouped site.

**Status.** 1.0.0; KeePassDX's `URL_n` fields 1.0.1; the widened match and the library of shared sign-ins next extension.

**Protected by.** [Pick-to-fill](docs/security-features.md#pick-to-fill).

### T-59 — keypaste believes the extension about which page asks, and whether the person picked

**Threat.** A page tricks the person into a click on keypaste's list, by clickjacking as Marek Tóth showed at DEF CON 33 in 2025, or a process holding a pairing's key names any page and claims the person picked. Next extension: a sign-in split across pages adds a click with no list, so a page of the same site the person moves to, or is made to move to, gets the rest of the login.

**Mitigation.** Only a trusted click on keypaste's key icon lists logins, in a list the page cannot read. Next extension: the page cannot change its colours or hide its text, which are set inside it, where the page's styles do not reach; it can still hide, fade, cover or resize it, as with `zoom` on its host, which shrinks and moves it. Next extension: a trusted click in the login field itself also opens it, never autofocus or a page script's event, and the same list fills a login's one-time code. A pick counts only on a list that has been on screen for half a second and is topmost where it is clicked. Unreleased, for the next extension: one question comes with no click, whether any login the page's own site would list may have a one-time code, asked once for a page that shows a code field, again after a vault locks or unlocks, and again when the person returns to a page that was told no and still shows one. keypaste answers only a pairing proven on that connection, with yes, no or can't say and nothing else, and says no only when none is locked and every vault open in the app was read and has none. The question unlocks, starts and shows nothing, isn't logged and isn't counted as a use of the pairing. keypaste answers a pairing 60 times in 10 minutes, whatever it reconnects or checks and whichever vault locks, and past that says it can't say, as it does while a vault is locked and no open one has a login that may have a code; one that does makes the answer yes. The pick is the person's answer, and the fill is logged with the page's origin as `picked`. Next extension: a pick releases only the fields the page shows, and the browser's own fill shortcut, which no page can press, opens the list as a click does. The owner, not the extension, decides a continued fill: after a granted fill, the next trusted click on the key icon, or press of the fill shortcut, may fill each part left once, for the same pairing and item, within two minutes of the last part filled, on a page of the same registrable domain and scheme that the item still matches. keypaste checks those; it cannot see tabs, so the extension keeps the continuation for the tab it filled and forgets it when that tab closes or leaves the site. The parts follow in the order the pages ask for them: the password after the username, and the one-time code after either, while a picked one-time code leaves the username and password to follow. A new pick replaces what was left. Each is logged as `continued` with the origin it was picked on. Next extension: a click on the key icon continues only once the icon has been seen, whole and unchanged, for half a second, and is topmost where the click lands; any other click on the icon opens the list. A pick, by click or Enter, and a continuing click count only after the list or icon has stayed shown, unfaded and in place for that whole half second, and in Chromium with nothing drawn over it; the wait starts again whenever the page changes how either is drawn, and each popover, dialog or fullscreen element the page opens puts them back on top.

**Limit.** keypaste sees only the extension's word, not the page or the click. A process holding a pairing's key lists any site's login names and receives any of them by claiming a pick, and any one-time code the same way, and claims the person's answer to a save or update (T-68). Next extension: the list also marks which of those logins keep a one-time code, judged by which of its fields hold something, so no code is worked out and nothing of it is sent, and such a process learns that for any site it names with no pick, in the one line logged for the list. The mark is used for keypaste's list, which the page can't read. Unreleased, for the next extension: a site can learn whether the person keeps a one-time code for it, since while keypaste is unlocked a code field gets keypaste's icon when a login for the site may have one and none when no login has, and a page can show such a field at any time, with no click. Where the person keeps none, the icon is there while a vault is locked or keypaste is closed and gone while all are unlocked, so a site with a code field can tell whether a vault is locked even when the person keeps nothing for that site. That keypaste is there, its icon in any field already shows, but how that icon looks while a vault is locked is inside it, where the page can't read. A site learns nothing of other sites, nor how many logins there are or whose. This is accepted: a field that looks like a code field may not be one, and there an icon with nothing to offer is only in the way. A process holding a pairing's key can ask the same of any site, with no line logged, at most 60 times in 10 minutes. The count is kept in memory, so it starts again when keypaste is quit and opened. Next extension: for two minutes after a fill, any page of the same registrable domain gets the parts left with one click on the key icon and no list, so whoever controls a subdomain of the item's site can collect the password, or the current one-time code, after the person filled the username on the real one. That a continuation stays in its tab is the extension's word, which keypaste cannot check. Next extension: Firefox cannot tell that something covers an element, so there a page can still cover the list or the key icon and take the pick or the continuing click in four ways: by stopping the events that tell the extension it opened a popover, dialog or fullscreen element; with a popover inside its own shadow root, whose opening the extension does not hear; around a frame keypaste serves, by covering or fading the frame, which the frame cannot see; and with a view transition, whose snapshot is drawn above the whole top layer. Before Firefox 125, which has no top layer for them, any element the page stacks above them can. keypaste attributes a browser pairing's lines to the person, so when an AI agent drives the person's browser, its fills are logged as the person's.

**Status.** 1.0.0; a click in the login field, one-time codes, the fields a page shows, the fill shortcut and the continued fill next extension, the app's side 1.0.1; whether a page has a one-time code next extension, the app's side unreleased.

**Protected by.** [Pick-to-fill](docs/security-features.md#pick-to-fill).

### T-60 — The extension, someone else's code, receives passwords

**Threat.** A malicious or compromised extension build, a compromised store account or the browser itself receives every login released to a browser.

**Mitigation.** keypaste answers only its own extension's builds and binds each pairing to its build. A release carries only the picked item's username, password, title and UUID; next extension, of the username and password only those the page shows, so a username-only page gets no password, and a code fill carries only the current one-time code, never its seed. The extension is keypaste's published fork and keeps no password after filling, except, next extension, a generated one, shown in its popup, until it is used or closed and a submitted one, in background memory only, until its bar is answered, the tab closes or leaves its site, keypaste locks, or two minutes pass.

**Limit.** Once released, the extension and the page hold the password, and an update could send it anywhere. keypaste cannot verify the code the browser runs. The version Settings › Browser shows is the extension's word, so a modified build can claim any version. Next extension: a generated password and the login a save sends pass through the extension the same way, and a compromised extension can propose saves and updates (T-68).

**Status.** 1.0.0; the extension is in the Chrome Web Store and Firefox Add-ons at 1.0.3 and in Edge Add-ons at 1.0.1; one-time codes and the extension holding generated and submitted passwords next extension, the app's side 1.0.1; its version in Settings 1.0.2.

**Protected by.** [Pick-to-fill](docs/security-features.md#pick-to-fill).

### T-68 — A page or the extension proposes a save or an update

**Threat.** A page, a compromised extension or a process holding a pairing's key proposes saving a login or updating a login's password: to replace a working password with one it chose, attach a login to the wrong account or site, or flood the vault with saves. A page can also draw a lookalike of keypaste's bar.

**Mitigation.** An update, and a save the person is asked about, is a proposal until the person answers it in the extension's bar, which the page cannot read, nor, next extension, recolour, or in keypaste's own window. The site comes from the browser's tab, never the page (T-59). The bar updates a login only when exactly one matches; when several do, it opens keypaste's window centered on the desktop, which lists each by title, username, last change and folder with Update, Cancel and Save as new login, so the bar never picks among accounts. An update keeps the old password in the item's history, and Undo follows every save or update. Unreleased: a username or password that is a reference, or holds a placeholder, is refused from a browser, in a save, an update, a choice or a draft, and so is one that holds a placeholder KeePass 2 carries out, such as `{CMD:…}`, which keypaste never runs and KeePass 2 runs after asking, by its source, not tried here, or one it fills in from outside the item, such as `{GROUP}` or `%API_KEY%`, so only the person's own edit writes one. One holding a character the vault's format can't keep is refused too, and a fill follows a reference only by its item's ID, never by a folder and title (T-88). Next extension: a new login may save by itself, once the page showed a way to sign out or, after a sign-up, words that say it was taken, with a notice and Undo, and the person can turn this off in the extension. keypaste refuses it, and the person is asked instead, when the login has no username or one that isn't text, when an open vault can't be compared with its file, when the site has a draft login with another username or password, or when an open vault may already have the login, with the username sent, or the email sent beside it, as its username or in its Email field. That last check is wider than a fill's: any address on the site's registrable domain or on one that shares its sign-in, over `http` or `https`, on any port, in quotes or with `*`, hidden from browsers or expired. An international host name is compared in its ASCII form, and an address held as a reference or placeholder is followed: one that leads nowhere counts as the site's, while other text counts only when it names the site. The username is read through its reference and compared without case, Unicode form or characters that don't show. Two sent at once are checked one after the other, and one that has waited 2 seconds for another is refused, so locking a vault never waits long on another vault's save. An email sent beside the username is kept in the new login's Email field, only when it reads as an address, never over an Email field already there and never by an update; the log doesn't hold it. A draft login becomes the login, or takes a new generated password, only when it has no username or the one sent; any other is left as it is and a second login is added. It is logged as `saved-unasked`, never as an answer. The relay sends it only to a keypaste that knows it, so an older one never logs it as answered. Never for this site stops the bar on that site. Proposals, saves with no answer included, one refused only toward the hour's limit, are limited in rate per pairing and shown one at a time, and each write is logged with the page's origin before the vault is saved; a write whose line can't be written isn't made (security law 3). The sites where the person chose Never are one list for every browser paired on this computer. A browser reads it or adds to it only under a proven pairing while a vault is unlocked, sending the tab's scheme and host and nothing after them, and can't remove a site; no message about it reaches a page, and the activity log doesn't hold it. On a listed site no login saves by itself, and while the list can't be read the person is asked.

**Limit.** A lookalike bar writes nothing, but a compromised extension or a process holding a pairing's key can claim the person's answer and save or update a login on any site it names; history and Undo reverse it only once noticed. That the person sent a login which saves by itself, and left this on, is the extension's word too, so a compromised extension can add new logins with nobody asked, within the same limits; the log says `saved-unasked`. A second login can still be saved beside one keypaste doesn't find: in a locked vault, with no web address, with an address keypaste can't read that doesn't name the site, on another domain of the same service that the bundled library doesn't list, or under another name for the same account, such as a username when the form held no email beside it or a lookalike letter. The saved password is whatever the form held when the extension read it, so a page script can change it first. A person who answers Update on the wrong account replaces its password, which history keeps. The bar keeps only checks made at the instant of the answer: a page can cover it with its own top-layer element that lets clicks through, or, for a key, with any element, so a click or key the person meant for the page answers the bar, in every browser. A compromised extension or a process holding a pairing's key can read the sites set to Never and add others, up to 1,000, so keypaste stops offering there until the person removes them in Settings; that releases no login.

**Status.** Next extension, with its tests.

**Protected by.** [Pick-to-fill](docs/security-features.md#pick-to-fill).

### T-69 — An unlock a browser asked for finishes its request

**Threat.** Whoever holds a pairing's key, or a page, makes an unlock appear to collect the master password, or to have a request finished that the person didn't start; or an old or swapped request rides the person's unlock.

**Mitigation.**

- Only a paired browser's request has Touch ID or Windows Hello ask at once. Unreleased: the unlock is the same card every request gets (T-7), over the browser; keypaste's window takes it only while it is in front with the keyboard, or for a vault the card can't open, when it comes over the browser without the keyboard. In 1.0.2 the window comes forward.
- The request is a row in Waiting to unlock and a sentence on the card, named by the pairing. It says what it finishes on which site, such as "fill github.com".
- Nothing asks for the master password in the browser.
- keypaste holds the one request, bound to its pairing, site and action. After the unlock it finishes only that one, under the rules of an unlocked vault.
- A fill still needs the pick in keypaste's list. A save or update still needs the person's answer.
- One such request is held at a time; another is refused while it waits.
- It expires after 45 seconds. Unreleased: closing the card, or the window where that asks, refuses it. Cancelling Touch ID or Windows Hello doesn't, because "Use Password…" in the system's prompt arrives as the same cancel: the card stays with the keyboard, its password box ready. In 1.0.2 the cancel refuses it.
- A refusal or an expiry holds the next request back, Unlock… and New login… in keypaste's list on a page included, and nothing is asked meanwhile, Touch ID and Windows Hello neither; keypaste answers the browser with the reason. What was to follow the unlock ends with its request, so it never opens at a later unlock. The request is logged as any other.
- After the unlock on the card, the keyboard goes back to the browser; after one in the window, keypaste hands back to the browser unless another request waited beside it.

**Limit.** Whoever holds a pairing's key can put keypaste's unlock card in front of the person at any time. A page can draw a fake unlock in the page; keypaste never asks there, which only the person can tell. Unlocking for a browser opens the vault for every agent and browser, not only that request.

**Status.** Next extension, with its tests.

**Protected by.** [Pick-to-fill](docs/security-features.md#pick-to-fill).

### T-70 — A library update changes which sites share a login

**Threat.** A poisoned or careless update to the library of sites that share one sign-in widens which pages a login is listed on, to a site an attacker controls, or a password-rules entry weakens the passwords generated for a site.

**Mitigation.** keypaste uses Apple's password-manager-resources (MIT), its shared-credentials and password-rules lists, pinned to a reviewed commit and bundled with each release, never fetched while keypaste runs. Each update's difference is reviewed before it ships, an added group as a change to which sites get a login. A group only lists the login on the grouped site, which the list names; the fill still needs the person's pick. A site's rules only preset the generator, which shows them and lets the person change them.

**Limit.** A reviewer can miss a bad entry, and a grouped site that is later compromised or changes hands gets the login the person picks there. A generated password is only as strong as the site's rules allow. A group stays until the next release removes it.

**Status.** Next extension, with its tests.

### T-80 — A sign-in frame of another site

**Threat.** A page shows a sign-in form in a frame from another site (another registrable domain, or another scheme), as iCloud shows Apple's, and a page that is neither gets that frame's logins filled: a hostile page frames a real sign-in frame and draws over it or makes it transparent to steal a click or what is typed (clickjacking), a frame the person trusted later serves other content or is taken over, a page that trusted a frame is itself compromised, or keypaste's built-in list of sign-in frames trusts more than it should.

**Mitigation.** An `https` frame of the page's own site, the same registrable domain and scheme, is answered by the same site as the page, so keypaste fills it as that site's page, with no question; a frame of another origin over `http`, of the same site or not, is refused. What follows is about frames of another site. The extension asks keypaste about a frame of another origin only when it is `https` and not sandboxed, with the frame's address and the tab's from the browser, never the page; any other frame is refused before keypaste is asked. keypaste refuses a frame of another site in an `http` page, known or trusted or not, since anyone on the network answers for that page, so a trust, which names hosts, holds only for an `https` frame in an `https` page. keypaste offers the frame only its own site's logins, by the same matching rules as a page (T-58), never the tab's, so trusting a frame never releases a login of the page around it; a one-time code fills there only for such a login. The owner decides the trust, never the extension: a frame is offered logins only when it is on keypaste's built-in list for that page (Apple's `idmsa.apple.com` on `www.icloud.com` and `icloud.com`), or the person allowed it in keypaste's own window, outside the browser, which names the frame and the page by host ("Allow sign-in from idmsa.apple.com on www.icloud.com?"), for that pairing, page host and frame host, and says the page can draw over the frame. keypaste asks only when one of the person's logins is for the frame's site; otherwise it lists nothing, asks nobody and logs the refusal. The window opens with nothing focused, as every prompt does, and a refusal holds the same question back as an agent's refusal does (T-11). The trust's log line is written before the trust is kept, and a trust whose line cannot be written is not kept. The trust is kept in `browsers.json`, sealed by every unlocked vault as pairings are, bound to its pairing's key, so another program writing it in proves nothing and removing or re-pairing the pairing removes it. Settings › Browser lists each frame the person allowed, under Allowed sign-in frames, with Stop allowing, and each trust, refusal and removal is logged. A fill inside the frame keeps T-59's rules: a trusted click, an unobscured list, and a line naming the frame's origin and the page it was in. The fill shortcut, pressed with no field focused on a page with no login field of its own, reaches into a frame the person never pointed at, so it asks with the trust question off: keypaste lists such a frame only when it fills it already, and otherwise refuses and logs it, asking nobody. Each entry of the built-in list names its reason in the source, and one is added only with that reason.

**Limit.** The page around a frame can draw over it. Whoever controls a host of the page's own site can frame that site's sign-in in its page with no question, as it can already serve the sign-in itself (T-58). keypaste cannot see what the frame or the page draws. A trusted frame's own site, or whoever controls its host later, gets its own site's logins there as any page of that site does, and a page that trusted a frame can still overlay it or read what the person types into it; the list's half-second visibility check covers keypaste's list, not the frame beneath. The trust names hosts, not paths, so every page of the trusted host is trusted on every page of the other. The built-in list trusts Apple's frame on those pages for everyone without asking, so a compromise of those hosts reaches every keypaste user at once. A process holding a pairing's key names any frame and page, as it names any page (T-59).

**Status.** Next extension, with its tests.

**Protected by.** [Pick-to-fill](docs/security-features.md#pick-to-fill).

### T-81 — A same-user program brings keypaste forward and writes rows on its unlock screen

**Threat.** A program running as the person brings keypaste forward again and again, or puts misleading words on its unlock screen. Examples: a requester named like a trusted tool, or text telling the person what to type. With keypaste closed, such a program can also start it, through the bridge, the relay or `keypaste run`.

**Mitigation.**

- A row asks nothing and releases nothing. It wakes no password field, Touch ID or Windows Hello (T-7).
- After the unlock, which ends once any Touch ID or Windows Hello question that follows the password is answered (T-44), the request goes on under the rules of an unlocked vault, prompts included.
- A row's words are sanitized as an item's title is, capped at 64 and 128 characters (T-1).
- The requester is shown as it names itself, as a prompt shows it (T-3).
- At most three rows wait per requester and twelve in all; the rest are refused as busy.
- Each wait expires after 45 seconds. The app records it in the audit log, the one line for that request. In the unreleased version, a request whose reply keypaste could not write is let go at once, recorded in that one line, and brings nothing forward.
- A listing or search that another vault answered leaves only a notice on a locked vault. The bridge records that vault's refusal. If the lookup is cancelled during delivery, the app can withdraw the notice and record the cancellation. An older app that understands only waits does not show this notice. Finding which vault holds an item puts up no notice. A read of names from an open vault still has its own record (T-6).
- In the unreleased version, the bridge withdraws a cancelled wait by its token. The app removes the row and confirms the write. A temporary pipe restricted to the same user checks each token against its vault, even after that vault stops accepting waits. If the app cannot reserve a receipt, it refuses the wait before adding a row.
- If the first reply never delivered the token, the bridge can withdraw by a random reference for ten seconds on the original listener alone.
- An unacknowledged result becomes eligible for removal from the temporary pipe ten seconds after completion or 55 seconds after admission, whichever comes first. The app checks every ten seconds and on new admissions. A result can remain available until that check. Unreleased: while the app still owes the line, its receipt stays until ten seconds after the line is written (T-6). A paused bridge can also ask the original vault's listener for the last 480 results by token. The history contains no request text and is never saved.
- On an ordinary status check after the vault stopped listening, the app can release an unrecorded wait back to the bridge. The bridge tries the vault's owner under the usual rules. It records a refusal it handles itself, one the app cannot answer or one the app confirms it could not record (T-6).
- The window comes forward without the keyboard for the first request after a lock. A hidden window comes back at most once every 30 seconds.
- With another vault unlocked, a locked vault's form in the window shows its rows and sleeps the same way.
- The endpoint is restricted to the current user (T-10). Anything it cannot read is refused (law 7).
- A start opens the app at the request's vault's unlock without the keyboard, its field asleep. It opens no vault, asks for no password and counts as no unlock.
- Only the app installed beside the requester is started (T-39). Its arguments carry the vault's path and no secret, and its environment no launch pass.
- An app already running is never started again. Running means the home's app claim is held, so a crashed app's socket file starts it. A second start exits and leaves the running app as it is.
- Nothing is started while `keypaste uninstall` holds the claim on macOS and Linux, or after an uninstall finishes until the person opens keypaste; the request is refused as with keypaste closed, saying why. A copy started by a request writes nothing before it holds the claim, and exits writing nothing when it finds an uninstall finished.
- On Windows the app is started out of any job around the requester. A job that lets nothing leave and would end the app fails the start instead.
- Each kind of requester, agent, terminal or browser, starts it at most once every 30 seconds per vault. A request within that time waits on the start under way. If that start is known to have failed, one that doesn't wait, such as Open keypaste, is refused at once.
- A start that fails, or an app that does not open at the vault's unlock within 45 seconds, refuses the request with the reason (law 7).
- Nothing is started for piped input, `--no-session`, a command without a terminal, or a browser request that asks neither an unlock nor a start.
- Next extension: a browser not paired yet can start the app, for a person's press on Open keypaste in the extension's setup page or popup. The extension sends it only for a genuine press there, never for a website. The request carries nothing else, and a path or vault sent with it is ignored. The app opens as for any request, or on its first page when there is no vault yet. The answer is only yes or no, and never why. Yes means keypaste runs, is starting or is being uninstalled, or a browser started it in the last 30 seconds. It counts with a paired browser's starts, so it adds none.

**Limit.**

- Within those bounds, a same-user program can keep the unlock screen in view with its own words on it.
- Any same-user program can start keypaste, at most once every 30 seconds for each kind of requester and vault, and keypaste can't tell its start from the person's tools'.
- The relay can't check a pairing while keypaste is closed, so it starts the app for a request that names any made-up one. The press the extension requires is the extension's word: a changed extension, or a program that speaks to the relay as a browser does, can start the app with no press.
- A person who quits keypaste and presses Open keypaste within 30 seconds of a browser starting it finds nothing opened: the extension says it is opening, then after 45 seconds that keypaste isn't running.
- Only the person can tell a row they expected from one they did not.
- On Windows, a requester in a job that lets nothing leave and ends its members can't start keypaste. The request is refused, saying so.
- On Windows, a request during `keypaste uninstall` still starts a copy, since Windows' claim can't be looked at without taking it. The copy exits at once, and the request waits until the uninstall finishes or 45 seconds pass.
- Unreleased: a reply written before its requester gave up, which the requester never read, counts as delivered. The window comes forward for it, and its row waits out the 45 seconds and is recorded then, as one line.
- Unreleased: a request whose vault is unlocked while its reply is being written, and whose reply could not be written, has no line. Nothing was released for it.
- Unreleased: a request held as keypaste quits, after the endpoint's 2 seconds to finish, can go unrecorded, since the log may already be closed.
- The trust boundary is the person's account (law 13).

**Status.** 1.0.2, with its tests, starting the app included; a start by a browser not paired yet next extension, the app's side unreleased.

## Known limits

Each entry states its own limits. These cut across many of them.

- **Same-user processes are outside protection** (assumption 1). An Allow, a pairing's key or a launch pass lets such a process take values without a keystroke (T-14, T-42, T-50).
- **No in-memory secrecy.** keypaste makes no claim that memory is cleared (T-18).
- **A CLI command that opens the vault itself is not logged** (`run` with piped input, no app or `--no-session`, `get`, `show --reveal`, `project export --reveal`), a stated exception to law 3 until logging ships (T-30).
- **The update channel is a trust point.** Whoever publishes an update can ship code that reads future vaults, until builds anyone can check exist (T-21, T-67).
- **A released value stays released.** Locking does not revoke values already delivered, and nothing revokes a credential at its issuer or removes a client's copy (T-12, T-56).
- **The audit log is tamper-evident only up to the vault's last save**: lines written since can be rewritten or cut by anyone who can write the file, and whoever holds the unlocked vault can sign anything (T-5).
- **Agent labels are not authenticated** (T-3, T-36).
- **Who sent and who opened a share link is keypaste.com's word**, not signed by the apps: a compromised service could misreport either (T-33).
- **Builds are not reproducible, and Linux binaries are unsigned**, as are all binaries up to `v0.3.0` (T-21).
- **One threat is unmitigated**: timing shows which categories, unreleased which types, are set to Allow (T-17).
- **Devices on keypaste 1.0.2 or earlier don't know field types** and release one-time-code setup keys, private keys and passkeys under their old rules; update every device that uses a vault (unreleased; T-8, T-86).
