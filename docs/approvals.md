# How approvals work

When an agent asks for a value, keypaste asks you. You keep the vault unlocked in the desktop app or with `keypaste approve`, answer each request, and check the audit log for what was released. [Agent settings](policy.md) decide which requests reach you; [Connect an AI tool](mcp-setup.md) covers connecting a tool.

<a id="the-short-version"></a>

## How it works

```
  your terminal or the app             your MCP client
       │                                   │
  keypaste approve ◄─── local pipe ────  keypaste mcp
   • holds the unlocked vault             • checks what it can see
   • asks you                             • refuses anything out of scope
   • writes the audit line                • returns one field, or a set
```

Your AI tool starts the bridge, `keypaste mcp`, which holds no vault. The approver, the app or `keypaste approve`, holds the vault unlocked and decides each request under your agent settings: ask you, release, or refuse. An agent cannot trigger a master-password prompt, so you never learn to trust a password window another program could imitate.

One vault has one approver. While the app has a vault unlocked, `keypaste approve` on that vault is refused, naming the app.

## Start the approver

In the desktop app, unlock the vault. In a terminal:

```sh
keypaste approve --vault ~/vaults/personal.kdbx
```

It asks for your master password, then waits. Leave it running in its own terminal. Ctrl+C, SIGTERM and closing the terminal lock the vault, and a request waiting at the prompt is denied as `vault-locked`.

| Option | What it does |
|---|---|
| `--vault <path>` | Which vault to unlock. Or `KEYPASTE_VAULT`; with neither, the vault chosen in the app or with `keypaste use`. |
| `--keyfile <path>` | The vault's key file. Or `KEYPASTE_KEYFILE`. |
| `--approval-timeout <seconds>` | How long you get to answer. Default 45, range 5–55. |
| `--approver <name>` | Which pipe to listen on, needed only if you run two. Or `KEYPASTE_APPROVER`. |

The pipe name is derived per user and per vault, so the bridge must name the vault the approver holds.

<a id="the-prompt"></a>

## Answer a request

One prompt shows at a time. Up to three requests per agent wait their turn; a fourth gets `BUSY`.

### At the terminal

`keypaste approve` shows the request with the choice line `[d] deny  [o] once  [a] always` and a countdown. [The demo](demo.md#review-the-request) shows it exactly.

- `agent` is the name the program gave itself, which nothing checks, then in brackets the agent's name its bridge was registered with. Rules follow that name, never the one the program gave itself.
- `item`, `group` and `field` say what is asked for. A `/` in a title shows as a space, so a title cannot pass for another group path.
- The reason is the agent's own text, stripped of control and invisible characters and cut to 400 characters ([THREATS](../THREATS.md) T-2).

| Key | Answer |
|---|---|
| `o` | Allow once and keep nothing. |
| `a` | Always allow for that agent and that item's field, at once. By default it lasts until the vault locks, shown as `[a] until locked`, is held in memory only, and also ends when keypaste quits or a rule for that agent changes. Where Agents › Every agent makes it last until removed, shown as `[a] always`, it is kept ([agent settings](policy.md#one-agents-own-rules)) and keypaste shows the `keypaste agents forget <agent> <key>` command that undoes it. Not offered to an agent with no name, past 128 answers, or in a [protected stage](policy.md#protected-stages). |
| Anything else | No, Enter included. So is the countdown ending. |

An allow counts only after the choices have been on screen for a second, so a key meant for the last prompt cannot answer this one.

<a id="approving-in-the-desktop-app"></a>

### In the desktop app

A card opens over whatever you are doing, such as "Give claude-code STRIPE_SECRET_KEY?", with the item, its vault and the agent's own words. Deny and Allow once sit at its bottom right. For an agent with a name, the lasting answer sits apart at the bottom left and keeps that answer at once: Allow until locked by default, or Always allow where Agents › Every agent makes it last until you remove it. Protected stages, commands and linked sets offer no Always allow. To block a kind of value, use the agent's page in Agents.

- The card names the agent as it names itself, and the app keypaste read that name in. keypaste can't check an agent's name, and the card says so when you point at it; any program you run can claim one ([THREATS](../THREATS.md) T-3).
- Focus starts on Deny. A click on an allow works once the card has had focus for 0.3 seconds; Return and Space wait a second.
- Deny, Escape, closing the card, the timer, a lock or quitting each refuse.
- Agents lists waiting requests under Waiting for you; you answer only in the card.

### Several matches, attachments

When several items match the name asked for, you pick one, and only its field is sent. A `request_attachment` releases one attachment by name, at most 5 MiB.

<a id="linked-sets"></a>

### Linked sets

A `request_linked_set` asks for two to four fields from one item and the items `find_access` links to it. It is asked every time, even when your settings allow each field, with Deny and Allow once only (`y` at the terminal). Deny sends nothing and holds each field back for a minute. A set holding a blocked or recently refused field, or an item out of reach, is refused without asking.

<a id="item-changes"></a>

### Item changes

A `request_item_change` asks to move an item to Trash, mark it expired, or delete it for good. Delete is offered only for an item that same agent created through a `request_save` you approved. The change is asked every time, and no setting allows one. Deny holds the item back for a minute. Adding or removing the tag `needs-update` is not asked ([the tools](mcp.md#the-tools)).

<a id="runs-that-ask-for-a-projects-variables"></a>

### Runs

`keypaste run <project> -- <command>` in a terminal asks the approver for the project's variables while it holds the vault, and `--session` asks only it; with its input piped, it opens the vault itself with the master password it reads there ([keypaste run](cli/run.md#where-the-values-come-from)). An agent's `run` tool asks the same way once you turn run on ([agent settings](policy.md#running-commands)).

The prompt names the project, variable names, source items, command, directory and, for an agent, its reason, never a value. A run from a terminal or an agent is asked every time, with Deny and Allow once only. Refusing it refuses the same run for a minute. Approve only a run you started or a command you understand ([THREATS](../THREATS.md) T-30, T-34, T-35).

The desktop app starts no run itself; its Projects screen copies the `keypaste run` line for a terminal ([desktop guide](desktop.md#run-a-program-with-a-projects-variables)).

<a id="shell-loads"></a>

### Shell loads

keypaste's shell hook loads a mapped folder's stage into an interactive terminal while the app or `keypaste approve` holds the vault unlocked. The first load in a terminal asks, naming the project, stage, variable names, folder, the shell and the app it runs in, with Deny and **Allow in this terminal** (`t` at the terminal). Allowing lets that shell load the same names again, without asking, each time it enters the folder, until the vault locks; a lock ends every terminal's allow. A set whose names, items or protection changed is asked about again.

- keypaste binds the allow to the shell it reads from the system: its process id, its start time and, on Linux and macOS, its terminal. The shell must have started the asking `keypaste` itself, or through subshells of the same shell. Anything else in between, such as Node or an agent's command, is refused without asking, and so is a shell with no terminal.
- A protected stage such as `prod` never loads into a shell; use `keypaste run`.
- In VS Code's or Cursor's terminal, where an agent can type, Return doesn't allow: Deny is the default.
- Refusing, or not answering, holds that terminal's next load back for a minute. Another terminal is asked on its own.
- Every load is logged before it is released, the first as `prompt` and each reload as `shell-grant`. Asking whether a terminal's allow still stands releases and logs nothing.

## When you say no

A refusal tells the agent not to retry, and that field is refused for a minute without asking. Changing that kind in agent settings ends the wait. A timeout allows a retry.

To stop an agent that keeps asking, block the kind of value, or turn its commands off with `keypaste agents set <agent> --run off`.

## Requests that don't reach you

[Agent settings](policy.md) and kept answers release or refuse some requests without asking, and `keypaste approve` prints a line for each. Nobody reads the reason of a release without asking; the audit log keeps it ([THREATS](../THREATS.md) T-12).

When nothing holds the vault unlocked, every request is denied and the agent is told to ask you to unlock it. When the app is open with the vault locked, it tells you an agent asked.

## The audit log

The approver writes one line to `~/.keypaste/audit.jsonl` for every call it answers, before it replies, and refuses a call whose line cannot be written. keypaste never writes a value to a line, but a line can hold text an agent wrote: the first 200 characters of its stated reason, and a run's command. Either could contain a secret the agent put there, so treat the log as sensitive. `keypaste log` reads it, and the app shows it as Activity, in Agents. [The audit log](audit-log.md) covers checking, keeping and archiving it, and every field and `method` a line can hold.

<a id="the-honest-limits"></a>

## Limits

- `keypaste approve` keeps the vault unlocked while it runs and has no idle lock; stop it to lock. Locking the desktop app does not stop a terminal approver holding another vault.
- After another program saves the vault, `keypaste approve` refuses requests as `vault-changed` until it merges that save; a save it cannot merge keeps them refused until you restart it.
- keypaste keeps no released value, but cannot erase what the client or a launched process kept, and stopping the approver revokes nothing at the provider.

[SECURITY](../SECURITY.md) and [THREATS](../THREATS.md) set out the guarantees.

## Checking it yourself

`scripts/verify-approval-e2e.sh` runs the real CLI and bridge against a test vault on Linux, macOS and Windows: an approval returns the value, a refusal does not, and neither writes it to the audit log. `scripts/verify-demo.sh` checks [the demo](demo.md)'s prompt against the built binaries.
