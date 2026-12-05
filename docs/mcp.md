# The bridge and its tools

`keypaste mcp` is the bridge an AI tool starts. It holds no vault: it passes each request to the approver, the desktop app or `keypaste approve`, which answers it ([How approvals work](approvals.md)). This page is what the bridge reaches and the tools it offers an agent. [Connect an AI tool](mcp-setup.md) sets it up.

## Flags

An AI tool's configuration passes these; you do not run the bridge yourself.

| Flag | Effect |
|---|---|
| `--vault <path>` | A vault to ask, once for each vault this agent may reach. Or `KEYPASTE_VAULT` ([below](#which-vault-the-bridge-reaches)). |
| `--all-vaults` | Every vault of this computer's local account, in place of `--vault`; the app's Connect registers it by default. |
| `--expose <glob>` | What this agent can see at most ([below](#what-the-agent-can-see)). `tag:env:*` by default. `setup` and Connect write `**`; a narrower glob a bridge was registered with is honoured until `setup` runs again. |
| `--client-label <name>` | The agent's name, which `setup` and Connect write as the tool's id: its [agent settings](policy.md) follow it, and the audit log uses it. Only a bridge with a name is offered Always allow, which lasts until the vault locks unless Agents › Every agent says until removed, and may run commands. |
| `--allow-run` | Offers the `run` tool ([below](#running-a-command-with-secrets---allow-run)). |
| `--audit-log <path>` | Where the bridge records a call it refuses itself or that no approver answered. The approver records the calls it answers in its own log. |
| `--approver <name>` | Which approver's pipe to ask instead of the vault's own. Or `KEYPASTE_APPROVER`. |

The bridge takes every flag keypaste 1.0.0's `setup` wrote, so a tool connected then keeps working after an update and reaches nothing more.

## Which vault the bridge reaches

- With `--all-vaults`, as Connect registers by default, every vault of this computer's local account, the vaults the app lists under On this Mac or On this PC, read from `app.toml` each time the bridge starts. A vault added to the account is reached from the tool's next start, and one closed in the app is not. Nothing outside that list is reached, `KEYPASTE_VAULT` and the chosen vault included, and `--all-vaults` refuses a `--vault` or `--approver` beside it ([THREATS](../THREATS.md) T-63).
- The vault named by `--vault` or `KEYPASTE_VAULT`, or each vault when `--vault` is given several times.
- Otherwise, the vault chosen in the app's Settings or with `keypaste use <path>`. A running bridge keeps its vaults until its tool restarts it.
- With none, the bridge is refused.

`--all-vaults` finds the account and each vault's approver under keypaste's usual home, `~/.keypaste`. A tool may start the bridge without `KEYPASTE_HOME` or `KEYPASTE_APPROVER`, so with either set in the app, Connect offers Only these alone and says why. In the app, a connected tool's Vaults › Change… switches between All vaults and Only these and rewrites the tool's configuration.

A key file goes to the approver (`--keyfile <path>` or `KEYPASTE_KEYFILE`), never to the bridge.

<a id="what-the-agent-may-see"></a>

## What the agent can see

With `--expose '**'`, as `setup` and Connect register, the agent sees every item's title, group, tags and URL, and its username unless Every agent's Agents see usernames is off. Each value it asks for is decided by its [agent settings](policy.md), which by default ask you.

With no `--expose`, the bridge sees only `tag:env:*`: the variables of items tagged into a project. Any `--expose` replaces that default, so name it again when you add a group:

```json
"args": [
  "mcp", "--vault", "/absolute/path/to/vault.kdbx",
  "--expose", "tag:env:*",
  "--expose", "servers/staging/*"
]
```

- `*` stays inside one group and `**` spans any number.
- `tag:env:<project>[:<stage>]` reaches only that project's or stage's variables, never an item's password.
- Every pattern discloses the names it matches.

## The tools

| Tool | Does |
|---|---|
| `list_entry_names` | Lists the items the agent can see, with their fields and project tags. Never a value. |
| `find_access` | Searches by text, host, kind, project or a related item. Each word of the text is found separately in a title, host, username, group, project, a project's stage such as `prod` in `env:web:prod`, or field name, best first. Never a value ([THREATS](../THREATS.md) T-55). |
| `request_credential` | Asks for one field, or an item's current TOTP code. |
| `request_linked_set` | Asks for two to four related fields at once: all or none ([Approvals](approvals.md#linked-sets), T-56). |
| `request_attachment` | Asks for one attachment, up to 5 MiB. |
| `request_save` | Asks you to save a value; the agent learns only whether it was saved (T-54). |
| `request_item_change` | Asks to move an item to Trash, mark it expired or delete one it created; tags `needs-update` without asking ([Approvals](approvals.md#item-changes), T-57). |
| `run` | Runs a command with secrets, with `--allow-run` ([below](#running-a-command-with-secrets---allow-run)). |

With several vaults, through `--vault`s or `--all-vaults`, results name each item's vault, and a request takes `vault` when a name is in more than one.

Item names are data: anyone who can edit the vault can use them for prompt injection ([THREATS](../THREATS.md) T-1).

## Running a command with secrets (`--allow-run`)

With `--allow-run` the bridge offers `run`. An agent runs nothing until run is on for it, on its page or Every agent's in Agents, or with `keypaste agents set <agent> --run on`, and every run is asked ([Approvals](approvals.md#runs)).

`run` takes a `command` (never through a shell), an absolute `directory`, a `project` (a project's name, with `profile` naming its stage) or `kp://` references in `env`, a `reason`, and an optional `timeout_seconds` (default 120, at most 600). It returns the exit code and the end of each stream, with each value replaced by `[keypaste:NAME]`. That replacement is not a boundary: a command can reveal a value another way ([THREATS](../THREATS.md) T-35).
