# The audit log

The app logs agent requests and refusals in `~/.keypaste/audit.jsonl`. It records the decision before releasing item names or credentials to an agent or browser. If an agent cancels while waiting for an unlock, look for `wait_for_unlock` with the method `cancelled`.

A search or listing records one answer for each vault asked. A search of several vaults at once gives the agent the best of them all, so before the agent gets that answer, each vault that sent items records a second line, with the same `request`, saying which of them the answer names. If one can't be recorded, the agent gets no answer. When another vault answers, the notice on a locked vault's screen adds no second entry. If the agent withdraws the lookup before it finishes, the bridge returns a cancellation without names. An earlier release of names to the bridge still counts as a read. If a request leaves out the vault, the bridge may first read item names from open vaults to locate the item. Those reads have their own `list_entry_names` entries because the names crossed to the bridge, and each lists the items under `located`, not `shown`, because the agent sees none of them.

`KEYPASTE_HOME` moves the folder. A bridge's `--audit-log` moves only its own lines. In the app the log is Security › Activity log, one sentence a line, which lists your browser's requests as yours and its lookups under Your browser alone. See [how long lines stay](#how-long-lines-stay).

When you confirm that a vault moved, the lines with its `vault_id` follow it. [Agent settings](policy.md#where-they-are-kept) decide which path uses that ID. If their counts tie, neither path uses it. A copy gets its own ID when you confirm it's a copy. A line with only the path key stays with that path. Confirming a move never changes an earlier line.

If you [start the agent settings over](policy.md#where-they-are-kept) after losing their file, the vault gets a new ID and its activity no longer includes lines with the old ID.

If the app can't log the decision, it refuses the release. The log omits the released values. It includes item names, the first 200 characters of the agent's reason and a run's command. The agent can put secrets in either. Treat the log as sensitive. On Windows it inherits its folder's permissions, so keep `KEYPASTE_HOME` in a folder only you can read.

## Limits of the log

- A command that opens the vault itself can list names without a record. Some [browser checks](browser-fill.md#limits) also leave no line.
- A lock or reload can stop a read, a run or a browser's fill already logged as `granted`. A `denied` line with the same `request` then follows, unless it couldn't be written.
- A command can fail to give a value it logged. A second line, `granted` with the method `failed`, then says it may have been given.
- A reply can be lost after logging. A change is logged before the save, which can still fail.
- The bridge records its own refusals and calls the app hasn't confirmed. If the app writes a refusal and the bridge can't confirm it, both can log the same wait.
- If the app reports a failed write, the bridge tries to record `failed`. If the app confirms a write in progress but gives no result within two seconds, the bridge refuses the request and leaves the write to the app. A late line carries the time of writing.
- A wait can leave no record if unlocking coincides with a lost reply, neither side can write, or the app shuts down before recording a refusal and the bridge has stopped checking. That wait releases nothing.

## Read it

```sh
keypaste log
keypaste log --denied
keypaste log --agent claude-code --since 2h
keypaste log --json
```

`keypaste log --json` includes `vault_id` only on lines that carry it. To find one vault's activity, match that ID wherever it appears. Only when the ID is absent, match `vault` against the current path key.

<a id="knowing-it-has-not-been-edited"></a>

## Check it has not been edited

```sh
keypaste log verify
keypaste log verify --checkpoints
keypaste log verify --expect <hash>
```

Each line holds its predecessor's hash, so `keypaste log verify` finds an edited line and exits 5. Whoever can write the file can recompute that chain, so what protects the log is the vault's anchor: a checkpoint of the latest verified line at a save. An edited, removed, reordered or cut line before it, or one whose signature was taken off, no longer reaches it. Lines written since the last verified checkpoint can be rewritten or cut by anyone who can write the file; to narrow that, keep the `Latest` hash elsewhere and pass it to `--expect` ([THREATS](../THREATS.md) T-5).

The app checks the log against the anchor at unlock and says so in a notice, and Activity names what failed. `--checkpoints` asks for the master password and checks the anchor, each line's signature and 1.0.0's checkpoints without the app. A save moves the anchor only while the log still reaches the last one with its chain intact. If another vault's compaction folded the anchored line away, it reads as sealed elsewhere until that vault is unlocked to check the seal.

Each line written while the vault it names is unlocked, by the app or a command that unlocked it, carries a signature from a key the vault holds. Some lines are unsigned by design, because their writer doesn't hold that key: a line naming no vault, one written while its vault was locked such as a refusal, the bridge's own line when the app did not answer, a line keypaste 1.0.0 writes, and the first pairing's line on a vault keypaste has never saved, which is written before the save that gives the vault its key. Activity marks them unsigned. The owner writes a signed `audit_unlocked` line when the vault unlocks and `audit_locked` when it locks, so unsigned lines written after keypaste stopped without locking are marked as written after an unclean stop. When several vaults write to one log, each signs the lines that name it, and each checks its own and counts the others' as signed by another vault; a compaction signs only its own vault's folded lines.

Activity follows `vault_id` across a move. Signature checks still use the path key on each line. Checking the vault at its new path leaves signatures from its old path unchecked. If another vault takes the old path, checking with its different signing key can flag the earlier signatures as forged.

After a failed check, no save moves the vault's anchor until you say so. If you didn't archive the log or start a new one, treat what happened since the last verified checkpoint as unknown: keep the file, move it aside as below, and check it with `keypaste log verify --audit-log <file> --checkpoints`. Then choose Keep this log in Activity, or with the app quit run `keypaste log verify --checkpoints --accept`. Neither keeps a log whose chain is broken.

## How long lines stay

Requests for values, runs, saves and changes, and your browser's fills, keep their own lines. An agent's lookups and your browser's are folded after 30 days into one `log_summary` line per agent or browser pairing per day. Each path key and vault ID gets its own summary, with a separate one for lookups without an ID. Older versions can read the log but ignore `vault_id`. If they run cleanup, they can combine lookups at the same path and lose their IDs.

A summary counts how many lookups there were of each kind, how many were refused and how many items they showed. It leaves out which items. A search's two lines count as one search, showing what its second line says. Settings › Locking and privacy › Keep activity for sets how long anything is kept: 90 days, 1 year (default), 2 years or forever. While `app.toml` can't be read, nothing is removed.

Uninstalling keypaste moves the whole log to the Trash unless you keep it ([Removing keypaste](desktop.md#removing-keypaste)). If you install keypaste again without it, keypaste says at the next unlock that records are missing, as after [archiving it](#archiving-it).

Cleanup runs while a vault is unlocked in the app, once a day and at unlock. It rewrites the log and seals what it kept with that vault's key, so `keypaste log verify` can tell a cleanup from an edit. The next cleanup accepts that seal only when it can check it, which needs the vault that sealed it unlocked in the same app or approver: accepting a seal it can't check would let anyone who can write the file pass off deleted lines as a cleanup. Until then old lines stay, and Activity names the vault to unlock. A vault that was never saved holds no key yet, so it cleans nothing up until its first save.

<a id="archiving-it"></a>

## Archive it

1. Quit the app and every AI tool running the bridge.
2. Run `keypaste log verify --checkpoints` and keep the `Latest` hash off this computer.
3. Move the file aside:

```sh
mv ~/.keypaste/audit.jsonl ~/.keypaste/audit-2026-10.jsonl
```

```powershell
Move-Item "$HOME\.keypaste\audit.jsonl" "$HOME\.keypaste\audit-2026-10.jsonl"
```

The next record starts a new file. At the next unlock keypaste says records are missing, since a new log looks like a deleted one: check the archive with `keypaste log verify --audit-log <file> --checkpoints`, which checks it against the vault's anchor, or `--expect <hash>`, then choose Keep this log in Activity.

## What a line holds

| Field | Holds |
|---|---|
| `ts`, `seq`, `pid` | When, its place in the log, the process |
| `actor` | What kind of party acted: `agent`, `person` for you in the app, `terminal` for a `keypaste` command, `browser`, or `keypaste` itself, such as when the vault locks. keypaste sets it from the kind of request it took, never from a name, so an agent that calls itself keypaste is still an `agent`. Any program running as you can run a `keypaste` command or speak to the app as one ([T-10](../THREATS.md#t-10)). Lines written before 1.1.0 can also say `hook`, for the shell hook those versions had |
| `client` | The name, version, label and transport of who acted. An agent chooses its own, and may give another name with each request; the line has the one its request gave, or else the one it connected with |
| `caller` | On a line written while answering a connection to the app, the program on it as the system named it: its `pid`, executable `path`, code `signature` (`valid`, `invalid`, `adhoc`, `unsigned` or `unknown`; absent on Linux) and `signer`. On a line the bridge writes itself, it is the bridge, without a signature. Advice that refuses nothing, since a process running as you can pose as another ([T-10](../THREATS.md#t-10)). For keypaste's bridge, `asker` holds the same of the AI tool at the other end of its input, and is empty when that tool wasn't found or couldn't be read. Lines from 1.1.2 and earlier have no `asker` |
| `tool`, `args` | What was asked, and the item, field and the agent's reason. The word is the log's own for each kind of request and stays the same between versions: `find` is `list_entry_names` for an overview and `find_access` for a search, `ask` is `request_credential`, `request_value` or `request_linked_set`, `save` is `request_save` and `change` is `request_item_change`; a run's `command` and `command_sha256`. On an `access_change` line, `agent` is the agent whose rules changed, and `actor` and `client` are who changed them. A `pick_variable_item` line is your pick, in a run's prompt or in Projects, of the item that answers for a variable two items in a stage hold: the project and stage, the variable, and the item, never a value. A line about a project carries the project's ID and its stage's in `project`, as `id` and `stage`, while one project of the vault has that name |
| `vault` | The path key of the vault the request named. It depends on the user, the keypaste home and the file's path. Claims, signatures and checkpoints still use this key |
| `vault_id` | The random ID this home's agent rules keep for that vault. The app or a command that opened the vault includes it only once those rules hold it. It is absent while a move or copy is unsettled and on lines the bridge writes itself. Logging creates no ID and never sends it to an agent |
| `entries` | The item names in a release or a run |
| `request` | The ID every line about one request shares, such as the lines of one linked set |
| `decided` | What settled the request, in `by`: `person` for your answer or pick, `rule` for a rule or an answer you gave earlier, `default` for keypaste's own default, or `exposure` for a listing or search, which shows what the agent may see. A rule adds its ID as `rule`, or its words as `name` while it has no ID. Absent when nothing settled it, such as a request that timed out |
| `items` | On a run's line and a refused linked set's, the ID of each item `entries` names. Names stay as they were when the line was written. While the vault is open, Activity shows what each item, project and stage is called now; `keypaste log`, which opens no vault, shows the names written |
| `shown` | On a listing or search that was answered, which items the app sent the bridge for the agent: `count`, and each item's ID in `items`, those found first and then those only linked to them. Never a name or a value, and being shown is not a use of an item. The bridge can leave some out of what the agent reads, so `shown` can overstate what the agent saw. It can't understate it, unless a bridge wrongly says a listing was only to find an item, and then `located` holds the same items. An item deleted for good leaves an ID that no longer matches anything |
| `located` | In place of `shown`, the items sent to a bridge that said it only wanted to find which vault holds an item |
| `answered` | On the second line of a search of several vaults, in place of `shown`: those of its first line's items that the bridge says the agent's answer names. keypaste refuses a bridge that names any other. The bridge is taken at its word for the ones it leaves out, and the first line still lists every item it was sent. A search with no second line gave the agent no answer, or the bridge never said |
| `same_as` | Inside `shown` or `located`, in place of `items`: the `request` of an earlier line of the same day that holds this same list, so a long listing repeated all day is written once |
| `released_from` | Written before 1.1.0, on a granted run: the vault the set was released from when it is not `vault`. `vault` stays the vault the request named, whose key signs the line. Activity and `keypaste log` show it |
| `origin` | On a `request_value` line that saved or used a value, where it came from: `typed by the person`, or `another stage's value, chosen by the person`; on a `request_save` line with a value the agent supplied, `supplied by <agent>; a model has seen it`. Never the value |
| `requester`, `requester_label` | On a `request_value` line, which kind of requester asked, `agent`, or before 1.1.0 `run` or `hook`, and an agent's label when it has one. |
| `decision` | `granted` or `denied` |
| `method` | How it was decided, below |
| `sig` | The vault that signed the line and its signature, or `unsigned` when no unlocked vault it names wrote it; absent on lines 1.0.0 wrote, which its checkpoints sign |
| `prev`, `hash` | The chain |

| `method` | Meaning |
|---|---|
| `prompt` | You answered |
| `master-password` | A command opened the vault itself, asking nobody |
| `picked` | A login or code you chose, or the only matching login filled directly at your request |
| `continued` | A password or one-time code filled on the same site within two minutes of the last fill, at your request from the field icon, shortcut or browser menu |
| `saved-unasked` | A new login saved automatically after the page showed that sign-up or sign-in worked. Activity calls this Saved by itself. |
| `pressed` | A run started with the app's own Run or Open terminal, read in logs written while the app had them; the app no longer writes it |
| `shell-grant` | Written before 1.1.0: a stage loaded again into a terminal you allowed, unasked |
| `protected` / `unbound` | Before 1.1.0 the terminal hook refused a protected stage or a request it couldn't tie to the named shell |
| `allowed` / `blocked` | Released, changed or refused without asking, by a setting, an Always allow or what holds until you set anything; before 1.1.0 also by an Always block |
| `until-locked` | Written before 1.1.0: released without asking under an Always allow that lasted until the vault locked; one is `allowed` now |
| `until-locked-ended` | Written before 1.1.0: that Always allow ended, on an `access_change` line naming the agent, the item and the field: the vault locked, keypaste quit, a setting for that agent changed, or you removed it |
| `name-denied` | A request for a value refused without asking, because you had denied that name earlier in the same unlock; written only before 1.1.0 |
| `exposure` | An agent's listing or search, answered with what it may see, or your browser's lookup of a page's logins |
| `looked-up` | A terminal asked whether an item it named exists, on an `item_exists` line; written only by 1.0.1 and 1.0.2, where any program running as you could ask, and the line's `caller` names the process that did. Nothing else was released and nobody was asked |
| `out-of-scope` | Out of reach or absent, one answer for both |
| `not-connected` | A request from an agent that isn't connected in this vault, or that the vault can't say was because its agent rules aren't used; connect it in this vault, under Agents |
| `run-off` | A run from an agent without a name, which never runs a command; before 1.1.0, from any agent with run off |
| `rules-changed` / `narrowing` | A settings change nobody was asked about, on an `access_change` line; one from `keypaste agents` that you allowed in the app is `prompt`. |
| `no-approver` / `no-session` / `vault-locked` | No app had the vault open or could be reached, or not this unlock; or it was locked while the request waited for you, or before the change you allowed was saved, so nothing changed |
| `vault-changed` / `merged` | Refused because another program saved the vault and it was not reloaded in time, or was reloaded or merged while you were being asked; and that save merged |
| `timed-out` / `cancelled` / `busy` / `cooldown` | No answer; withdrawn, where the reason says when the agent stopped waiting; queue full; refused a moment ago |
| `undeliverable` / `unfillable` / `unchanged` | Too large, a placeholder unfilled, nothing to write; `unchanged` on a `terminal_edit` line whose reason says the terminal was told why means you allowed it to hear that nothing could change |
| `env-file` | A project folder's `.env` that you turned on, on an `env_file` line: turned on or off, written, removed, or its changes by hand taken into the vault. The line names the file, the project, the stage and the variables, never a value. `client` says whether you pressed it in the app or keypaste wrote it by itself |
| `token`, `share-created`, `share-revoked` | A scoped token's release, which only 1.0.0 writes; a share link made or revoked |
| `not-armed`, `not-paired`, `removed` | Browser pairing refusals, and the removal of a pairing or of a sign-in frame's trust |
| `invalid-request` / `failed` / `not-initialized` | Bad arguments, an error, a call before the handshake |

Lines written by 1.0.2 and earlier have no `actor` and stay as they are. Activity and `keypaste log` work it out from what keypaste itself wrote in the line, the tool, the method, `requester` and keypaste's own reason, and go by the client's name only on a line no agent can cause. Three kinds of line can't tell, and show the name they hold with no mark: a share link made or revoked, written alike for the app and for `keypaste share`; a refused `keypaste run --session`, written alike for the app's Run and for a terminal, unless you were asked about it, which only a terminal's run is; and a `pick_variable_item` line from a run's prompt with no label and the name of one of keypaste's programs. Activity's Everyone menu keeps such lines where it listed them before: shares under You, the other two under Agents. `keypaste log --json` gives the answer as `actor`, null when the line can't tell, and `actor_recorded` says whether the line holds it. Their `access_change` lines name the changed agent as the client's label.

v0.3.0 lines may carry `grant-cache`, `policy` or `policy-limit`, which 1.0.0 never writes.
`keypaste log verify` checks the chain, not the words, so a line with a method this version doesn't know still verifies, and Activity shows it as allowed or denied by its `decision`.
