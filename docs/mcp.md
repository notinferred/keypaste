# The bridge and its tools

`keypaste mcp` is the bridge an AI tool starts. It holds no vault: it passes each request to the keypaste app, which answers it ([How approvals work](approvals.md)). This page is what the bridge reaches and the tools it offers an agent. [Connect an AI tool](mcp-setup.md) sets it up.

## Flags

An AI tool's configuration passes these; you do not run the bridge yourself.

| Flag | Effect |
|---|---|
| `--vault <path>` | A vault to ask, once for each vault this agent may reach. Or `KEYPASTE_VAULT` ([below](#which-vault-the-bridge-reaches)). |
| `--all-vaults` | Every vault of this computer's local account, in place of `--vault`; the app's Connect registers it by default. |
| `--expose <glob>` | What this agent can see at most ([below](#what-the-agent-can-see)). `tag:env:*` by default. `setup` and Connect write `**`; a narrower glob a bridge was registered with is honoured until `setup` runs again. |
| `--client-label <name>` | The agent's name, which `setup` and Connect write as the tool's id: its [agents' rules](policy.md) follow it, and the audit log uses it. Only a bridge with a name is offered Always allow, which lasts until the vault locks unless Agents › Every agent says until removed, and may run commands. |
| `--allow-run` | Offers the `run` tool ([below](#running-a-command-with-secrets---allow-run)). |
| `--audit-log <path>` | Where the bridge records a call it refuses itself or that the app didn't answer. The app records the calls it answers in its own log. |
| `--approver <name>` | Which pipe to ask the app on instead of the vault's own. Or `KEYPASTE_APPROVER`. 1.0.0's `setup` wrote it, and the bridge keeps accepting it. |

The bridge takes every flag keypaste 1.0.0's `setup` wrote, so a tool connected then keeps working after an update and reaches nothing more.

## Which vault the bridge reaches

- With `--all-vaults`, as Connect registers by default, every vault of this computer's local account, the vaults the app lists under On this Mac or On this PC, read from `app.toml` each time the bridge starts. A vault added to the account is reached from the tool's next start, and one closed in the app is not. Nothing outside that list is reached, `KEYPASTE_VAULT` and the chosen vault included, and `--all-vaults` refuses a `--vault` or `--approver` beside it ([THREATS](../THREATS.md) T-63).
- The vault named by `--vault` or `KEYPASTE_VAULT`, or each vault when `--vault` is given several times.
- Otherwise, the vault chosen in the app's Settings or with `keypaste use <path>`. A running bridge keeps its vaults until its tool restarts it.
- With none, the bridge is refused.

`--all-vaults` finds the account and each vault's pipe under keypaste's usual home, `~/.keypaste`. A tool may start the bridge without `KEYPASTE_HOME` or `KEYPASTE_APPROVER`, so with either set in the app, Connect offers Only these alone and says why. In the app, a connected tool's Vaults › Change… switches between All vaults and Only these and rewrites the tool's configuration.

A key file goes to the app, never to the bridge.

<a id="what-the-agent-may-see"></a>

## What the agent can see

With `--expose '**'`, as `setup` and Connect register, the agent sees every item's title, group, tags and website, and its username while Every agent's rule for Text is Allow, as by default. Each value it asks for is decided by its [agents' rules](policy.md), which by default ask you for a secret.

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
| `find` | Finds names, never a value ([THREATS](../THREATS.md) T-55). With `project`, every key of that project by environment, those without a value apart. With `text`, up to five matches and why each matched: a key's name, a host, or words from an item's title, group, project or field names. With neither, an overview: each project with its environments, and up to 25 other items. A result that leaves some out says how many more there are, and gives an `after` for the next ones where there is one. |
| `ask` | Asks for one to four values by the `ids` from `find`. One by itself follows the agents' rules; two to four are one question, all or none ([Approvals](approvals.md#linked-sets), T-56). A project's key without a value is one you type, and the agent learns only that it was saved ([below](#a-value-keypaste-doesnt-hold), T-77). An attachment is asked for by itself, up to 5 MiB. |
| `save` | Asks you to save a secret for a project's key or an item's field. You type it or press Generate, and the agent never sees it; with `value`, the agent hands over one it already holds ([below](#a-value-the-agent-hands-over), T-54, T-79). |
| `change` | Asks to move an item to Trash, mark it expired or delete one the agent created; marks an item `needs-update` without asking ([Approvals](approvals.md#item-changes), T-57). |
| `run` | Runs a command with secrets, with `--allow-run` ([below](#running-a-command-with-secrets---allow-run)). |

An id says what it names: `kp://<project>/<environment>/<KEY>` for a project's key, `k2_…#<field>` for an item's field and `k2_…#attachment/<name>` for an attachment. An item's `k2_…` stays its own through a rename or a move, and two items of one name have two. A name with a slip or two in it is answered with the closest names the agent can see, and nobody is asked.

Each answer is sent once, as text, since some AI tools give their agent only an answer's text and others only its data. When you deny a request, the agent reads that you did and that it shouldn't ask again. That answer isn't marked as an error, nor is one that says you haven't answered yet; every other refusal is.

### When the agent doesn't wait

`ask`, `run`, `save` and `change` wait for you. With `wait` set to `false`, the agent is told at once that you were asked and goes on with other work. It makes the same call again for the result, and may wait then or not. The same request never has a second card while its first is up, and one that needs no question is answered straight away.

- A value or a command: only your answer is kept. An allow is used once, by the same agent's identical call, and the value is read, or the command runs, only then. What the agent gives as its reason may differ.
- A save or a change: keypaste makes it when you answer, and the same call says how it ended. If the value it would replace has changed since the card was made, keypaste shows you a new card first.

When the agent repeats a call, its card takes its turn behind the ones already waiting, and a refusal holds it back for a minute as any other. A card you open yourself from the list comes first.

A question whose card runs out of time stays open for an hour from when it was first asked, whether or not the agent waited for it. Your answer goes unused if the agent hasn't come back by then, or if the vault locks, keypaste quits or the AI tool closes first. A value the agent handed over to be saved, or one you typed for its run, is held in memory only until the request is done, you refuse it or the question ends. The audit log records the reason you saw, not one the agent gave when it asked again. Three questions stay open for each agent and twelve in all; past that, the call waits as usual. While the vault is locked, a call waits for the unlock either way.

### The tools of 1.0

keypaste 1.1.0 replaced its earlier tools. They are no longer listed, and a call to one does nothing: it asks nobody, gives nothing, isn't in the audit log, and answers which tool to call instead. An AI tool where you had allowed an earlier tool by name asks you again for the new one.

| Before | Now |
|---|---|
| `list_entry_names`, `find_access` | `find` |
| `request_credential`, `request_attachment`, `request_linked_set`, `request_value` | `ask` |
| `request_save` | `save` |
| `request_item_change` | `change` |

The audit log keeps its own words for each kind of request, such as `request_credential`, so its lines read the same before and after ([audit log](audit-log.md)).

With several vaults, through `--vault`s or `--all-vaults`, results name each item's vault, and a request takes `vault` when a name is in more than one.

Item names are data: anyone who can edit the vault can use them for prompt injection ([THREATS](../THREATS.md) T-1).

## A value keypaste doesn't hold

`ask` with one project's key, such as `kp://billing/dev/STRIPE_KEY`, and a `reason` shown to you apart from keypaste's own words, asks for that key whether or not it has a value. When the vault holds the value, the request is a request for that field, under the same rules, Always allow included, and the agent gets the value if you allow it.

When it doesn't, keypaste asks you in its own prompt, never in the conversation. The prompt names the agent, the project, the stage and the variable first, then the agent's words. What you type is masked, revealed only by its eye, and never filled in by the agent. You choose:

- **Use once**, the primary: the value waits, in keypaste's memory only, for the next `run` that same agent starts for that project and stage, within 2 minutes, goes into that one command's environment and is dropped. If the run is still waiting for you then, the value waits with it. The agent isn't shown the value, but that command can use it as it likes. The run is still asked. Use once is offered only to an agent with a name whose run is on, through a bridge started with `--allow-run`; otherwise the prompt says why not. The value is held for the agent's name, so another bridge with the same `--client-label` could take it in its own run within those 2 minutes ([THREATS](../THREATS.md) T-77).
- **Save as a field…**: a second step picks a new item of the variable's own, titled with its name and tagged into the stage, or an item already in the stage; the field takes the variable's name and is hidden, as every value of a project is until you mark its key "not secret" in the app. The agent is told the `kp://<project>/<VARIABLE>?id=<ID>` reference. When that agent later asks for the value, you're asked every time, whatever an Always allow or a rule says, and the prompt says "You typed this for claude-code on 6 Dec 2026."; other agents follow their rules, and once you change the value it is like any other.
- **Link to a project variable…**: an item outside the stage that already holds a field of that name joins the stage, and nothing is typed. The step names the item's other variables, which join with it.
- **Deny**: the agent is told not to ask again, and keypaste refuses that name for that agent without asking until the vault locks, or until you choose **Let it ask again** on that refusal's line in Activity. A refusal also holds that agent's next request for a value, whatever it names, back for a minute.

When the vault holds a value under another name that the request likely means, the prompt lists it under **Already in keypaste**, by item and field and never by value, at most three: GITHUB_TOKEN finds the field `token` of an item titled GitHub or whose website is github.com, and a field with the variable's exact name is found anywhere. A login whose title or website matches a site the variable names comes first, saying "Your login for github.com: Use this gives claude-code its password", since an agent can name a variable after a real login to collect its password; the agent's words never decide what is listed. A row also shows what its field records, such as "supplied by claude-code; a model has seen it" or that you typed it for an agent. Each has **Use this**, which gives the agent that value once, as any allowed `ask` would: the item is found by its ID, the field is read from the saved vault with placeholders filled, and the bridge's reach, a Block and a protected stage are checked again after your click. Nothing is copied, so the next request shows the suggestion again. It is logged twice: a `request_value` line with `origin` `a value the vault holds under another name, chosen by the person` and the item's ID, and a `request_credential` line naming the field released. A one-time code's setup key, a passkey's field, an item of a protected stage, an item or field the bridge can't see, and a field type Blocked for that agent are never listed, and nothing is listed for a protected stage. The agent learns nothing from the list: its result is the same whether or not anything was found, unless you choose Use this ([THREATS](../THREATS.md) T-77).

A stage that lacks the variable while another stage of the project holds it is offered that value first: "STRIPE_KEY is saved for dev. Use the same value for staging?". **Enter another value** is the primary and opens the prompt above; **Use for staging** is a click on the left and saves dev's value as staging's. A protected stage such as `prod` is never offered another stage's value, and its own value is never offered to another stage.

The agent never receives what you type: the tool's result says used once, saved, linked or denied, and a reference when saved; only Use this gives it a value, the one you chose. A save, a link and another stage's value are asked every time and never covered by an Always allow. Every request and answer is in the audit log before the reply, with `origin` `typed by the person` on a value you typed, never the value ([THREATS](../THREATS.md) T-77, T-78).

The call waits for your answer, and a stage another stage could fill asks twice, the offer and then the prompt, each with its own 45 seconds. A client that gives a tool call less time than that ends the call while you are still answering; the bridge sends progress while it waits to a client that asked for it, which keeps such a client waiting, but one that asked for none may still give up. Raise the client's tool timeout if you see the call end before the prompt does.

## A value the agent hands over

`save` takes `value` when the agent holds the value itself, such as an API key it just created, with the place, a `project`, its stage as `environment` and a `key`, or an item's path as `item` and its `field`, and a `reason`. keypaste asks you first, every time; no rule or Always allow saves it. The value is the value itself: a reference, or a placeholder such as `{PASSWORD}` anywhere in it, is refused before anything is asked, since only you link one field to another. So is a character the vault's format can't hold, such as a control character; an emoji is fine. Nor is a KeePass placeholder that makes another KeePass app do something, such as `{CMD:…}`, which runs a command there; keypaste itself never runs one. Braces that name nothing, as in JSON, are fine. A new item's title and folder follow the same rule. The prompt asks "Save claude-code's value as STRIPE_KEY?", shows the value masked with its eye so you can check it is the one you expect, lets you choose where it goes (the item it named, new or existing, or for a project's variable a new item of its own or another item in the stage), and warns that it will be marked "supplied by claude-code; a model has seen it" to rotate it at its issuer when you can, and to save it only if you know where this key came from. Replacing a value needs its own confirmation, which names the field and when its value last changed, and keeps the old one in the item's history. **Save** works once the prompt is armed, by a click or by Return on a focused Save, never by Return alone; **Deny** saves nothing.

A saved field records who supplied it and when, never the value; the item's Details shows "Supplied by claude-code on 6 Dec 2026; rotate it" until the value changes, here or in another app. The audit line has `origin` `supplied by claude-code; a model has seen it`. The agent is told where the value was saved and, for a project's variable, its `kp://<project>/<KEY>?id=<ID>` reference; the result never holds the value. An agent never sends a value you typed to it this way: a value a model has seen belongs rotated ([THREATS](../THREATS.md) T-79).

## Running a command with secrets (`--allow-run`)

With `--allow-run` the bridge offers `run`. An agent runs nothing until run is on for it, on its page or Every agent's in Agents, or with `keypaste agents set <agent> --run on`, and every run is asked ([Approvals](approvals.md#runs)).

`run` takes a `command` (never through a shell), an absolute `directory`, a `project` with its stage as `environment` (`dev` when left out), and `keys` for only some of its variables, or `env`, which gives each variable an id from `find`, a `reason`, and an optional `timeout` in seconds (default 120, at most 600). It returns the exit code and the end of each stream, with each value replaced by `[keypaste:NAME]`. A file variable, a project item's attachment named like a variable, reaches the command as a path to its content, served from memory until the command ends ([desktop guide](desktop.md#give-a-program-a-projects-variables)); the rule for files decides it. That replacement is not a boundary: a command can reveal a value another way ([THREATS](../THREATS.md) T-35).

Without `keys`, a run gets the whole environment except what agents may not use, such as a private key. Those are left out, and the card and the agent's answer (`left_out`) name them. A key the agent names itself is refused instead. An expired key is used once you approve the run, and the answer names it (`expired`); `find` marks it too.
