# How approvals work

When an agent asks for a value, keypaste asks you. You keep the vault unlocked in the keypaste app, answer each request, and check the audit log for what was released. [Agents' rules](policy.md) decide which requests reach you; [Connect an AI tool](mcp-setup.md) covers connecting a tool.

<a id="the-short-version"></a>

## How it works

```
  the keypaste app                     your MCP client
       │                                   │
  the app        ◄─── local pipe ────  keypaste mcp
   • holds the unlocked vault             • checks what it can see
   • asks you                             • refuses anything out of scope
   • writes the audit line                • returns one field, or a set
```

Your AI tool starts the bridge, `keypaste mcp`, which holds no vault. The keypaste app, with the vault unlocked, decides each request under your agents' rules: ask you, release, or refuse. An agent cannot trigger a master-password prompt, so you never learn to trust a password window another program could imitate.

One vault is open in one app at a time. Only the app answers agents: `keypaste approve`, which answered them in a terminal, was removed in 1.0.1, and a CLI-only install keeps every command except answering agents.

## Open the vault

Open the keypaste app and unlock the vault. Locking it, or quitting the app, denies a request waiting at the prompt as `vault-locked`.

The pipe name is derived per user and per vault, so the bridge must name the vault the app has open.

<a id="the-prompt"></a>

## Answer a request

One card shows at a time. Every request that asks you waits its turn in one line: agents' requests, terminal edits, `keypaste run` and a paired browser's. The line holds at most twelve, and three from each asker, counting each agent, every terminal's edits, every `keypaste run` and every browser as one; past that a request gets `BUSY`. The shell hook never waits: while a card is up it loads nothing and asks again at the terminal's next prompt. A browser's request goes ahead of the requests that haven't had their turn, since a page is waiting on it.

<a id="approving-in-the-desktop-app"></a>

A card opens over whatever you are doing, under keypaste's menu bar icon on a Mac, above the tray at the bottom right on Windows, and at the top right under the top bar on Linux, where the tray tells keypaste nothing about where its icon is. keypaste's own window stays where it is. The card's header says who asks and what, such as "claude-code wants a secret", then the item in monospace with its vault, what keypaste checked, and apart from it the agent's own words, marked not verified. The answers sit in one row: Deny, the one-time answer, such as Allow once, Run once or Save, and, where it is offered, Always allow. Under them one quiet line says what Always allow keeps and how long: until the vault locks by default, held in memory only and also ended by quitting or a change to that agent's rules, or until you remove it where Agents › Every agent says so ([agents' rules](policy.md#one-agents-own-rules)). Always allow is offered only to an agent with a name, and not past 128 answers, in a [protected stage](policy.md#protected-stages), for commands, linked sets, saves or links. To block a field type, use the agent's page in Agents.

Where several requests wait, the card says which it is, such as "2 of 3", with arrows to step through the line. A request's 45 seconds start when its card first shows, so time spent waiting behind others never counts, and they keep running if you step away. A card arms again each time it shows. After an answer, the front of the line shows. A card that runs out of time, or whose agent gives up, stays and says "Expired, nothing was given" until you choose Dismiss or press Escape; locking takes it down. While it waits, the agent's bridge and the `keypaste` command wait as long as the cards ahead of the request and its own could take, so a request far back in the line isn't cut off.

- The reason is the agent's own text, stripped of control and invisible characters and cut to 400 characters ([THREATS](../THREATS.md) T-2). A `/` in a title shows as a space, so a title cannot pass for another group path.
- The card names the agent as it names itself, and the app keypaste read that name in. keypaste can't check an agent's name, and the card says so when you point at it; any program you run can claim one ([THREATS](../THREATS.md) T-3).
- The card opens with nothing focused and no focus ring, and comes forward the same way, so a keystroke meant for another window answers nothing: with nothing focused, Return and Space do nothing, and Escape denies. Once you click or Tab to a button, Return or Space presses that button: on Deny it denies, on Allow once it allows. Tab's first stop is the value field on a value prompt, where Return can only use once, else Deny. A click on an allow works once the card has had focus for 0.3 seconds; Return and Space on an allow wait a second. The keypaste unlock card is the one card whose field takes the keyboard as it opens ([THREATS](../THREATS.md) T-7).
- A card's window title names only its kind of request, never a vault, item or agent, since other programs can read window titles.
- Deny, Escape, closing the card, the timer, a lock or quitting each refuse.
- Agents lists waiting requests under Waiting for you; you answer only in the card.

### Several matches, attachments

When several items match the name asked for, you pick one, and only its field is sent. If you choose Always allow, the agent gets that field of the item you picked whenever it asks for that name. A `request_attachment` releases one attachment by name, at most 5 MiB.

<a id="linked-sets"></a>

### Linked sets

A `request_linked_set` asks for two to four fields from one item and the items `find_access` links to it. It is asked every time, even when your settings allow each field, with Deny and Allow once only. Deny sends nothing and holds each field back for a minute. A set holding a blocked or recently refused field, or an item out of reach, is refused without asking.

<a id="item-changes"></a>

### Item changes

A `request_item_change` asks to move an item to Trash, mark it expired, or delete it for good. Delete is offered only for an item that same agent created through a `request_save` you approved. The change is asked every time, and no setting allows one. Deny holds the item back for a minute. Adding or removing the tag `needs-update` is not asked ([the tools](mcp.md#the-tools)).

### Values keypaste doesn't hold

An agent's `request_value`, and a run or the shell hook whose folder's `.env.keypaste` names a variable its stage lacks, open one prompt: Use once (Use in this terminal for the hook), Save as a field…, Link to a project variable…, or Deny ([the tools](mcp.md#a-value-keypaste-doesnt-hold)). It opens with nothing focused; Tab goes to the value field first, and Return there can only use once. Saving and linking are a deliberate click and are asked every time; no setting allows them. A run's prompt shows its command in a box where an agent's words would be, and the hook's names the folder it is entering. A stage another stage's value could fill is offered it first, never for a protected stage and never from one. Values the vault holds under other names that the request likely means are listed under Already in keypaste, by item and field, a login of a site the variable names first, saying that Use this gives the agent its password, each with what its field records and Use this, which releases that value once as Allow once would and copies nothing; the agent's answer is the same whether or not any is listed. A name you deny is refused without asking, for that agent, every `keypaste run` or that terminal, until the vault locks; the refusal shows nothing on screen, Activity lists it as Refused unasked, and its Let it ask again lets that requester ask once more.

### A value an agent hands over

An agent's `request_save` with a value of its own asks "Save claude-code's value as STRIPE_KEY?", with the value masked and its eye, where it goes, and the warning that it will be marked as supplied by that agent and should be rotated ([the tools](mcp.md#a-value-the-agent-hands-over)). Deny and Save only, asked every time; no setting allows it, Return saves only on a focused Save, and a replace waits for its own confirmation, which names the field and when its value last changed.

### Two items hold one variable

When a run needs a variable two items in its stage hold with different values, an agent's, a terminal's `keypaste run` or the shell hook's, keypaste asks which one that stage uses: "Which STRIPE_KEY should myapp · dev use?", each item with its place, when the item changed or that an agent supplied its value, and its value masked with an eye. The value you entered most recently, by when its item last changed, is chosen to start, never one an agent supplied nor one dated in the future, and none when every item holds an agent's value; and nothing is focused, so Return does nothing until you click or Tab: Use waits for your click, or for Return once you've focused it. Your pick is kept for that stage, so later runs use it without asking, and Projects shows it under the variable with Change which item; the other item keeps its value. Equal values resolve without asking. Only you pick: no agent tool answers it. With no app, `keypaste run` asks the same in its terminal, by number, marking the same item, and an empty answer starts nothing.

<a id="runs-that-ask-for-a-projects-variables"></a>

### Runs

`keypaste run <project> -- <command>` in a terminal asks the app for the project's variables while the app has the vault unlocked, and `--session` asks only the app; with the vault open in no app, it opens the vault itself with the master password ([keypaste run](cli/run.md#where-the-values-come-from)). An agent's `run` tool asks the same way once you turn run on ([agents' rules](policy.md#running-commands)).

The prompt names the project, variable names, source items, command, directory and, for an agent, its reason, never a value. An agent's run is asked every time, with Deny and Allow once only. Your own run is asked once for that project's stage, in that folder, from that app: **Allow** keeps the answer until you remove it in Settings › This vault › Your own runs, and **Only this time** keeps nothing. Ask before every run there turns this off. A run a known AI tool started is always asked, and so is one whose app the system doesn't name ([keypaste run](cli/run.md#where-the-values-come-from)). Refusing it refuses the same run for a minute. Approve only a run you started or a command you understand ([THREATS](../THREATS.md) T-30, T-34, T-35).

The desktop app starts no run itself; its Projects screen copies the `keypaste run` line for a terminal ([desktop guide](desktop.md#run-a-program-with-a-projects-variables)).

<a id="shell-loads"></a>

### Shell loads

keypaste's shell hook loads a project's stage, in the project's folder, into an interactive terminal while the app has the vault unlocked. The first load in a terminal asks, naming the project, stage, variable names, folder, the shell and the app it runs in, with Deny and **Allow in this terminal**. Allowing lets that shell load the same names again, without asking, each time it enters the folder, until the vault locks; a lock ends every terminal's allow. A set whose names, items or protection changed is asked about again.

- keypaste binds the allow to the shell it reads from the system: its process id, its start time and, on Linux and macOS, its terminal. The shell must have started the asking `keypaste` itself, or through subshells of the same shell. Anything else in between, such as Node or an agent's command, is refused without asking, and so is a shell with no terminal.
- A protected stage such as `prod` never loads into a shell; use `keypaste run`.
- In VS Code's or Cursor's terminal, where an agent can type, Deny is the default and Allow in this terminal is not drawn as the primary.
- Refusing, or not answering, holds that terminal's next load back for a minute. Another terminal is asked on its own.
- Every load is logged before it is released, the first as `prompt` and each reload as `shell-grant`. Asking whether a terminal's allow still stands releases and logs nothing.

## When you say no

A refusal tells the agent not to retry, and that field is refused for a minute without asking. Changing that type's rule ends the wait. A timeout allows a retry. A denied value keypaste doesn't hold is refused for that agent without asking until the vault locks.

To stop an agent that keeps asking, block the field type, such as `keypaste agents set <agent> secret=block`, or turn its commands off with `keypaste agents set <agent> --run off`.

## Requests that don't reach you

[Agents' rules](policy.md) and Always allows and Always blocks release or refuse some requests without asking. Nobody reads the reason of a release without asking; the audit log keeps it ([THREATS](../THREATS.md) T-12).

When keypaste isn't running, a request opens the keypaste installed with the bridge, at its unlock, and then waits there. If keypaste doesn't open within 45 seconds, the request is denied, and the agent is told keypaste did not open. When the vault is open in no app, every request is denied, and the agent is told to ask you to open keypaste. When the app has the vault locked, the request waits up to 45 seconds in Waiting to unlock and goes on once you unlock it. Otherwise it is refused, recorded once, and the agent is told to ask again once the vault is unlocked. A listing or search across several vaults answers at once if one is unlocked, and only puts a row up on the locked one.

## The audit log

The app writes one line to `~/.keypaste/audit.jsonl` for every call it answers, before it replies, and refuses a call whose line cannot be written. keypaste never writes a value to a line, but a line can hold text an agent wrote: the first 200 characters of its stated reason, and a run's command. Either could contain a secret the agent put there, so treat the log as sensitive. `keypaste log` reads it, and the app shows it as Activity, in Agents. [The audit log](audit-log.md) covers checking, keeping and archiving it, and every field and `method` a line can hold.

<a id="the-honest-limits"></a>

## Limits

- After another program saves the vault, requests wait until the app merges that save, or until you reload it when the app cannot merge it. Each is then decided afresh from the reloaded vault. They show no card while they wait and take no place in the line of cards: they wait where requests to a locked vault do, and the two kinds share the limit of three for each requester and twelve in all, past which one is refused as `busy`. One that has waited 45 seconds in all is refused as `vault-changed`, even when the file was saved again meanwhile. A request whose card you were already shown is refused instead, and so is a browser's fill or one-time code that a reload overtakes; pick the login again. The shell hook doesn't wait: it says once that it loaded nothing, and loads at the first prompt after the reload.
- keypaste keeps no released value, but cannot erase what the client or a launched process kept, and locking the vault revokes nothing at the provider.

[SECURITY](../SECURITY.md) and [THREATS](../THREATS.md) set out the guarantees.

## Checking it yourself

`scripts/verify-approval-e2e.sh` runs the real CLI and bridge against a test vault the app's own approval code has open on Linux, macOS and Windows: an approval returns the value, a refusal does not, and neither writes it to the audit log. `scripts/verify-demo.sh` checks [the demo](demo.md)'s prompt against the built binaries.
