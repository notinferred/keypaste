# How approvals work

Keep the vault open in the app to answer requests and check the audit log for releases. [Agents' settings](policy.md) decide which requests reach you; [Connect an AI tool](mcp-setup.md) covers connecting a tool.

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

Your AI tool starts the bridge, `keypaste mcp`, which holds no vault. The keypaste app, with the vault unlocked, decides each request by your agents' settings: ask you, release, or refuse. An agent can bring up the unlock screen, but the password field won't accept typing until you press Unlock in keypaste.

Only one app per keypaste home can open a given vault at a time. Only the app answers agents: `keypaste approve`, which answered them in a terminal, was removed in 1.0.1, and a CLI-only install keeps every command except answering agents.

## Open the vault

Open the keypaste app and unlock the vault. Locking it, or quitting the app, denies a request waiting at the prompt as `vault-locked`.

The pipe name is derived per user and per vault, so the bridge must name the vault the app has open.

<a id="the-prompt"></a>

## Answer a request

One card shows at a time. Every request that asks you waits its turn in one line: agents' requests, terminal edits and a paired browser's. The line holds at most twelve, and three from each asker, counting each agent, every terminal's edits and every browser as one; past that a request gets `BUSY`. A browser's request goes ahead of the requests that haven't had their turn, since a page is waiting on it.

<a id="approving-in-the-desktop-app"></a>

A card opens over whatever you are doing, under keypaste's menu bar icon on a Mac, or at the top right while the menu bar doesn't show it, as in the first second after keypaste starts, at the top right on Windows, clear of the notices Windows shows at the bottom right, and at the top right under the top bar on Linux, where the tray tells keypaste nothing about where its icon is. keypaste's own window stays where it is. An agent's card says who asks and what keypaste knows of who made it, then the request as a question, such as "Use your shopfront dev keys?", what it is for and which keys, and apart from it the agent's own reason. Details holds what doesn't fit, such as the whole command and its folder. The answers are Deny, Allow once and, where it is offered, Always allow, which opens a second step: it shows what the yes would cover and until when, and keeps nothing before you confirm there. It lasts until keypaste locks unless you choose another end. Always allow is offered to an agent with a name, for commands, for reading one value and for saving a key it was given, in a vault that can be saved. Everything else is asked each time.

Where several requests wait, the card says which it is, such as "2 of 3", with arrows to step through the line. A request's 45 seconds start when its card first shows, so time spent waiting behind others never counts, and they keep running if you step away. A card arms again each time it shows. After an answer, the front of the line shows. An agent's card that runs out of time steps aside into [Waiting for you](desktop.md), where you can open it again for an hour. One you have begun to answer, by typing, Generate or Always allow, stays until you finish or lock, and one with a value to type stays while no other request waits; the agent is told in time that you haven't answered, and gets your answer when it asks again. When the agent itself stops waiting, its card closes, and Activity says so. A card that can't be answered later, such as a browser's, stays and says "Expired, nothing was given" until you choose Dismiss or press Escape; locking takes it down. While it waits, the agent's bridge and the `keypaste` command wait as long as the cards ahead of the request and its own could take, so a request far back in the line isn't cut off.

- The reason is the agent's own text, stripped of control and invisible characters and cut to 400 characters ([THREATS](../THREATS.md) T-2). A `/` in a title shows as a space, so a title cannot pass for another group path.
- The card names the agent by the name it was set up with, or without one by the name it gives itself. Any program you run can claim a name ([THREATS](../THREATS.md) T-3), so the card says who signed the program where keypaste can check, and [which program a setting is for](policy.md#which-program-a-setting-is-for) decides what goes without asking.
- The card opens with nothing focused and no focus ring, and comes forward the same way, so a keystroke meant for another window answers nothing: with nothing focused, Return and Space do nothing, and Escape denies. Once you click or Tab to a button, Return or Space presses that button: on Deny it denies, on Allow once it allows. Tab's first stop is the value field on a card that asks for a value, else Deny. An allow, by a click or a screen reader, works once the card has stood in place for a second, with or without the keyboard; a click before that does nothing. Return and Space on an allow wait a second after you click the card or bring it forward, and a key held from before has to be pressed again. With **Settings › General › Window › Keep typing where I am** off, a card takes the keyboard as it appears, and an allow works once it has had focus for 0.3 seconds, or a second on a card that takes the place of one that closed by itself; pressed on a card without focus, it only brings the card forward. The keypaste unlock card is the one card whose field takes the keyboard as it opens ([THREATS](../THREATS.md) T-7).
- A card's window title names only its kind of request, never a vault, item or agent, since other programs can read window titles.
- Deny, Escape, closing the card, the timer, a lock or quitting each refuse.
- Agents lists waiting requests under Waiting for you; you answer only in the card.

### Several matches, attachments

When several items match the name asked for, one card asks which one the agent should see and says what goes into the conversation. You pick one, and only that field of it is sent. An item whose reading is Never isn't listed. If you choose Always allow, the agent gets that field of the item you picked whenever it asks for that name. An attachment is asked for by itself and released whole, at most 5 MiB.

<a id="linked-sets"></a>

### Linked sets

An `ask` for several values takes them from one item and the items linked to it by a project or a site. The limit is four by default. [Values in one request](policy.md) can raise it to six for named agents only. An agent that asks for more is told its number, and you aren't asked. A set needs your approval of the whole list even if your rules allow each field. A late approval can answer the next identical request. Deny sends nothing and holds each field back for a minute. A set holding a field that is Never or was refused a moment ago, or an item out of reach, is refused without asking.

<a id="item-changes"></a>

### Item changes

A `change` asks to move an item to Trash, mark it expired, or delete it for good. Delete is offered only for an item that same agent created through a `save` you approved, both by the program [its settings are for](policy.md#which-program-a-setting-is-for). It asks unless you set otherwise under [Add and change items](policy.md), and its card offers no Always allow; marking an item expired always asks. Deny holds the item back for a minute. Adding or removing the tag `needs-update` is not asked ([the tools](mcp.md#the-tools)), except from a program its tool's settings aren't for or one without a name.

### Values keypaste doesn't hold

An agent's `ask` for a project's key without a value opens "Add STRIPE_KEY", where you type the value, or make one with Generate, and choose Save or Not now ([the tools](mcp.md#a-value-keypaste-doesnt-hold)). It opens with nothing focused, and Tab goes to the value field first. The agent isn't given the value, and asks for it like any other key's. Where another environment has one, its value is offered too, but never production's and never for production.

### A value an agent hands over

An agent's `save` with a value of its own asks "Save STRIPE_KEY?", or "Replace STRIPE_KEY?" where the key has a value, with where it goes and that the agent sent it ([the tools](mcp.md#a-value-the-agent-hands-over)). The field is marked as supplied by that agent, since a model has seen the value: replace it at its issuer when you can.

### Two items hold one variable

When an agent's run needs a variable two items in its environment hold with different values, keypaste asks "Which one should it use?", each item with its place and last use. Nothing is picked for you, and Allow once stays off until you pick. Allow once uses your pick for that run only. Always allow, for an agent with a name, keeps it for later runs, and the agent's page lists it until you remove it. To settle it for every run, choose the item in Projects, under the variable; the other item keeps its value. Equal values resolve without asking. Only you pick: no agent tool answers it.

<a id="runs-that-ask-for-a-projects-variables"></a>

### Runs

An agent's `run` tool asks for a project's variables, or the values its references name, as [its settings](policy.md#running-commands) say.

The card names the command, the project and environment and the keys, with the folder and each key's item under Details, never a value. Refusing it refuses the same run for a minute. Approve only a command you understand ([THREATS](../THREATS.md) T-30, T-34, T-35).

The desktop app starts no program itself.

## When you say no

A refusal tells the agent not to retry, and that field is refused for a minute without asking. Changing what decides it ends the wait. A timeout allows a retry, and an answer you give within the hour counts for the agent's next identical request ([the tools](mcp.md#when-the-agent-doesnt-wait)). Denying a value keypaste doesn't hold also holds back that agent's next request for any such value for a minute.

To stop an agent that keeps asking, set what it asks for to Never on its page in Agents, or disconnect it there or with `keypaste agents rm <agent>`.

## Requests that don't reach you

[Agents' settings](policy.md) and what you chose under Always allow release or refuse some requests without asking. Nobody reads the reason of a release without asking; the audit log keeps it ([THREATS](../THREATS.md) T-12).

When keypaste isn't running, a request opens the keypaste installed with the bridge, at its unlock, and then waits there. If keypaste doesn't open within 45 seconds, the request is denied, and the agent is told keypaste did not open. When the vault is open in no app, every request is denied, and the agent is told to ask you to open keypaste. When the app has the vault locked, the request waits up to 45 seconds in Waiting to unlock and goes on once you unlock it. Otherwise it is refused and the agent is told to ask again after unlocking. A listing or search across several vaults answers at once if one is unlocked, and only puts a row up on the locked one.

## The audit log

The app logs requests before releasing names or values. [Interrupted waits or failed writes](audit-log.md#limits-of-the-log) can leave duplicate or missing refusal records. The log omits the released values. It includes the first 200 characters of the agent's reason and a run's command. Either could contain a secret the agent put there, so treat the log as sensitive. `keypaste log` reads it, and the app shows it in Security, as the Activity log. [The audit log](audit-log.md) covers checking, keeping and archiving it, and every field and `method` a line can hold.

<a id="the-honest-limits"></a>

## Limits

- After another program saves the vault, requests wait until the app merges that save, or until you reload it when the app cannot merge it. Each is then decided afresh from the reloaded vault. They show no card while they wait and take no place in the line of cards: they wait where requests to a locked vault do, and the two kinds share the limit of three for each requester and twelve in all, past which one is refused as `busy`. One that has waited 45 seconds in all is refused as `vault-changed`, even when the file was saved again meanwhile. A request whose card you were already shown is refused instead, and so is a browser's fill or one-time code that a reload overtakes; pick the login again.
- The name an AI tool gives itself is read once, when it connects. A tool that changes its name while it runs keeps the first one in the log and on the card.
- keypaste keeps no released value, but cannot erase what the client or a launched process kept, and locking the vault revokes nothing at the provider.

See [what agents may do](security-model.md#what-agents-may-do) and [what can go wrong](../THREATS.md#a-tool-learns-more-than-you-expected).

## Checking it yourself

`scripts/verify-approval-e2e.sh` runs the real CLI and bridge against a test vault the app's own approval code has open on Linux, macOS and Windows: an approval returns the value, a refusal does not, and neither writes it to the audit log. `scripts/verify-demo.sh` checks [the demo](demo.md)'s prompt against the built binaries.
