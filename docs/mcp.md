# The bridge and its tools

`keypaste mcp` is the bridge an AI tool starts. It holds no vault: it passes each request to the keypaste app, which answers it ([How approvals work](approvals.md)). This page is what the bridge reaches and the tools it offers an agent. [Connect an AI tool](mcp-setup.md) sets it up.

## Flags

An AI tool's configuration passes these; you do not run the bridge yourself.

| Flag | Effect |
|---|---|
| `--vault <path>` | A vault to ask, once for each vault this agent may reach. Or `KEYPASTE_VAULT` ([below](#which-vault-the-bridge-reaches)). |
| `--all-vaults` | Every vault of this computer's local account, in place of `--vault`; the app's Connect registers it by default. |
| `--expose <glob>` | What this agent can see at most ([below](#what-the-agent-can-see)). Neither `setup` nor Connect writes it: what an agent with a `--client-label` sees is set in the app's Agents. It limits only one without. |
| `--client-label <name>` | The agent's name, which `setup` and Connect write as the tool's id: its [settings](policy.md) follow it, and the audit log uses it. Only a bridge with a name is offered Always allow and may run commands. |
| `--allow-run` | Does nothing since 1.1.0 and is accepted so that earlier setups keep working: `run` is always offered. |
| `--audit-log <path>` | Where the bridge records a call it refuses itself or that the app didn't answer. The app records the calls it answers in its own log. |
| `--approver <name>` | Which pipe to ask the app on instead of the vault's own. Or `KEYPASTE_APPROVER`. 1.0.0's `setup` wrote it, and the bridge keeps accepting it. |

The bridge takes every flag keypaste 1.0.0's `setup` wrote, so a tool connected then keeps working after an update and reaches nothing more.

## Which vault the bridge reaches

- With `--all-vaults`, as Connect registers by default, every vault of this computer's local account, the vaults the app lists under On this Mac or On this PC, read from `app.toml` each time the bridge starts. A vault added to the account is reached from the tool's next start, and one closed in the app is not. Nothing outside that list is reached, `KEYPASTE_VAULT` and the chosen vault included, and `--all-vaults` refuses a `--vault` or `--approver` beside it ([THREATS](../THREATS.md) T-63).
- The vault named by `--vault` or `KEYPASTE_VAULT`, or each vault when `--vault` is given several times.
- Otherwise, the vault chosen in the app's Settings or with `keypaste use <path>`. A running bridge keeps its vaults until its tool restarts it.
- With none, the bridge is refused.

`--all-vaults` finds the account and each vault's pipe under keypaste's usual home, `~/.keypaste`. A tool may start the bridge without `KEYPASTE_HOME` or `KEYPASTE_APPROVER`, so with either set in the app, Connect names the open vault with `--vault` instead. Reaching a vault gives a tool with a name nothing until you connect it there, in the app's [Agents](policy.md). One without a name needs no connecting ([below](#what-the-agent-can-see)).

A key file goes to the app, never to the bridge.

<a id="what-the-agent-may-see"></a>

## What the agent can see

An agent with a `--client-label`, as `setup` and Connect register, sees what Can see in the app's Agents lets it: the title, group, tags and website of each item, to begin with those in your projects. Each value it asks for is decided by its [agents' settings](policy.md), which by default ask you for a secret.

An agent without one is told no names. It can ask for what it names itself, within what all agents can see, and asks for each value, even one All agents gets without asking, except a key marked not secret. `--expose` can limit it to less:

```json
"args": [
  "mcp", "--vault", "/absolute/path/to/vault.kdbx",
  "--expose", "tag:env:*",
  "--expose", "servers/staging/*"
]
```

- `*` stays inside one group and `**` spans any number.
- `tag:env:<project>[:<stage>]` reaches only that project's or stage's variables, never an item's password.
- A pattern limits what the agent can ask for. It discloses no names.

## The tools

| Tool | Does |
|---|---|
| `find` | Finds names, none for an agent without a name of its own. A username can match and appear only if the agent may read it without asking ([THREATS](../THREATS.md) T-55). With `project` alone, keys by environment from up to 25 items at a time, those without a value apart. With `text`, up to five items matching a site or words and why each matched, such as a key's name, a host or words from an item's title, group, project or field names. A key on several items is listed once for each, with its item's folder and title. With neither, an overview: each project with its environments, and up to 25 other items. When more matches remain, a search counts them and gives an `after` for the next ones. |
| `ask` | Asks for one to four values by the `ids` from `find`, or as many as the agents' settings allow, at most six. One by itself follows the agents' settings; several are one question, all or none ([Approvals](approvals.md#linked-sets), T-56). A project's key without a value is one you type, and the agent learns only that it was saved ([below](#a-value-keypaste-doesnt-hold), T-77). An attachment is asked for by itself, up to 5 MiB. |
| `save` | Asks you to save a secret for a project's key or an item's field. You type it or press Generate, and the agent isn't given it; with `value`, the agent hands over one it already holds ([below](#a-value-the-agent-hands-over), T-54, T-79). |
| `change` | Asks to move an item to Trash, mark it expired or delete one the agent created; marks an item `needs-update`, usually without asking ([Approvals](approvals.md#item-changes), T-57). |
| `run` | Runs a command with secrets ([below](#running-a-command-with-secrets)). |

An id says what it names: `kp://<project>/<environment>/<KEY>` for a project's key, `k2_…#<field>` for an item's field and `k2_…#attachment/<name>` for an attachment. An item's `k2_…` stays its own through a rename or a move, and two items of one name have two. A name with a slip or two in it is answered with the closest names the agent can see, and nobody is asked.

Each answer is sent once, as text, since some AI tools give their agent only an answer's text and others only its data. When you deny a request, the agent reads that you did and that it shouldn't ask again. That answer isn't marked as an error, nor is one that says you haven't answered yet; every other refusal is.

### When the agent doesn't wait

`ask`, `run`, `save` and `change` wait for you. With `wait` set to `false`, the agent is told at once that you were asked and goes on with other work. It makes the same call again for the result, and may wait then or not. The same request never has a second card while its first is up, and one that needs no question is answered straight away.

- A value or a command: only your answer is kept. An allow is used once, by the same agent's identical call, and the value is read, or the command runs, only then. What the agent gives as its reason may differ. If the item changed since you answered, keypaste asks you again.
- A save or a change: keypaste makes it when you answer, and the same call says how it ended. If the value it would replace has changed since the card was made, keypaste shows you a new card first.

When the agent repeats a call, its card takes its turn behind the ones already waiting, and a refusal holds it back for a minute as any other. A card you open yourself from the list comes first.

A question whose card runs out of time stays open for an hour from when it was first asked, whether or not the agent waited for it. Your answer goes unused if the agent hasn't come back by then, or if the vault locks, keypaste quits or the AI tool closes first. A value the agent handed over to be saved, is held in memory only until the request is done, you refuse it or the question ends. The audit log records the reason you saw, not one the agent gave when it asked again. Three questions stay open for each agent and twelve in all; past that, the call waits as usual. While the vault is locked, a call waits for the unlock either way.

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

`ask` with one project's key, such as `kp://billing/dev/STRIPE_KEY`, and a `reason` shown to you apart from keypaste's own words, asks for that key whether or not it has a value. When the vault holds the value, the request is a request for that field, by the same settings, Always allow included, and the agent gets the value if you allow it.

When it doesn't, keypaste asks you on its own card, never in the conversation: "Add STRIPE_KEY", with the project and environment it goes to, that it isn't shown to the agent, and the agent's reason. What you type is masked, revealed only by its eye, and never filled in by the agent.

- **Save** puts what you typed in the vault as that key, in an item of its own when no item has it. The agent isn't shown the value; it is told the key's id, `kp://<project>/<environment>/<KEY>`, and asks for the value like any other key's.
- **Generate** opens the generator, whose Apply fills the field, hidden. The key changes only when you press Save; a value you apply or copy stays in the generator history.
- **Use dev's value** fills in the value another environment of the project has. Production's value is never offered elsewhere, and another environment's is never offered for production.
- **Not now** saves nothing and ends that one request; the agent is told not to ask again, and its next request for a value keypaste doesn't hold, whatever it names, is held back for a minute.

If saving or replacing is Never, keypaste refuses a replacement without asking. Otherwise the card asks "Replace STRIPE_KEY?" each time, with an empty field for the new value and Not now and Replace. The old value stays in the item's history if it fits the vault's [limits on the number and size of versions](desktop.md#restore-an-earlier-version). If the key changed while the card was open, keypaste asks again rather than write over it.

Once saved, the value follows your settings for that key, so the agent may get it without asking where you allowed that. A new key follows the rule for using that environment's keys unless a rule for making keys says otherwise. If the rule is Never, keypaste refuses. Otherwise it asks you each time. Every request and answer is in the audit log before the reply, with `origin` `typed by the person` on a value you typed, never the value ([THREATS](../THREATS.md) T-77, T-78).

The call waits for your answer for up to 45 seconds. After that the agent is told you haven't answered yet, and the card waits for you in keypaste. A tool that stops its call sooner closes the card.

## A value the agent hands over

`save` takes `value` when the agent holds the value itself, such as an API key it just created, with the place, a `project`, its stage as `environment` and a `key`, or an item's path as `item` and its `field`, and a `reason`. If Save keys it was given is Never, keypaste refuses. For a key without a value, it asks unless you chose Without asking or an Always allow covers it. For a replacement, it refuses if replacing is Never and otherwise asks every time. A field that a database's `DATABASE_URL` is or will be written from counts as one even when it is empty, unless that address is kept as pasted. The value is the value itself: a reference, or a placeholder such as `{PASSWORD}` anywhere in it, is refused before anything is asked, since only you link one field to another. So is a character the vault's format can't hold, such as a control character; an emoji is fine. Nor is a KeePass placeholder that makes another KeePass app do something, such as `{CMD:…}`, which runs a command there; keypaste itself never runs one. Braces that name nothing, as in JSON, are fine. A new item's title and folder follow the same rule. The card asks "Save STRIPE_KEY?", or "Replace STRIPE_KEY?" where the key has a value, says where it goes and that the agent sent it, and offers Allow once, Deny and, for a key without a value, Always allow. The item's history keeps the old value within the same [history limits](desktop.md#restore-an-earlier-version). If the key gets a value or changes while the card is open, keypaste asks again.

A saved field records who supplied it and when, never the value; the item's Details shows "Sent by claude-code on 6 Dec 2026" until the value changes, here or in another app. The audit line has `origin` `supplied by claude-code; a model has seen it`. The agent is told a project key's id, or the item it was saved on; the result never holds the value. An agent never sends a value you typed to it this way: a value a model has seen belongs rotated ([THREATS](../THREATS.md) T-79).

## Running a command with secrets

The bridge offers `run` to every agent with a name. A run asks as the [setting](policy.md#running-commands) for its keys says, and is refused where one of them is Never ([Approvals](approvals.md#runs)). A tool set up without a name is told to have the person connect it in keypaste.

`run` takes a `command` (never through a shell), an absolute `directory`, a `project` with its stage as `environment` (`dev` when left out), and `keys` for only some of its variables, or `env`, which gives each variable an id from `find`, a `reason`, and an optional `timeout` in seconds (default 120, at most 600). It returns the exit code and the end of each stream, with each value replaced by `[keypaste:NAME]`. A file variable, a project item's attachment named like a variable, reaches the command as a path to its content, served from memory until the command ends ([desktop guide](desktop.md#give-a-program-a-projects-variables)); the rule for files decides it. That replacement is not a boundary: a command can reveal a value another way ([THREATS](../THREATS.md) T-35).

Without `keys`, a run gets the whole environment except what agents may not use, such as a private key. Those are left out, and the agent's answer (`left_out`) names them, or says only that something was left out to a program that is told no names. A key the agent names itself is refused instead. An expired key is used once you approve the run, and the answer names it (`expired`); `find` marks it too.
