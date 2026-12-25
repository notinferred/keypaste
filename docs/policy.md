# Agents' rules

What each agent gets without asking you: Ask, Allow or Block for each type of field, and whether it may run commands. Agents › Every agent in the app sets what every agent gets, and an agent follows it until you add an exception on that agent's page. [`keypaste agents`](cli/agents.md) lists the rules and changes what a terminal may change. [Set what each agent gets](developers/set-what-each-agent-gets.md) walks through it.

A terminal proves no person agreed, so a change from `keypaste agents` that would give an agent more, such as turning a run on, a Block to Ask, or removing an agent whose own rules are stricter than Every agent's, waits for you to confirm it in the app; one that gives less is made at once. Make an Allow, or remove an Always block, in the app. Each change is a `rules-changed` line in the [audit log](audit-log.md), or `prompt` once you confirmed it.

## Types

A rule names a field type or every type, an agent or Every agent, and optionally this vault and a project; the most specific rule decides. A rule for this vault or a project is set in the app, under Agents › Every agent › More specific rules; `keypaste agents set` sets one for an agent or Every agent across every vault and project. Until you set one, each type follows its default:

| Type | Default | What a release gives |
|---|---|---|
| Text, URL, Email, Date, Checkbox | Allow, logged | The value |
| Secret, Note, Certificate | Ask | The value |
| File | Ask | One attachment, by name, at most 5 MiB |
| One-time code | Ask | Its current code only |
| One-time code's setup key | Block | The setup key |
| Private key, Passkey | Block | Nothing, unless a rule naming the type allows it |
| Reference | Its source's | Its source's value, under its source's type and rule |

An item's password is Secret, its username Text, its website URL and its notes Note. A field with no type counts as Secret. A rule for every type never lets a setup key, a Private key or a Passkey leave; only a rule naming it, made in the app, which names what it allows, does.

| Rule | What it does |
|---|---|
| Ask | Puts each request to you ([How approvals work](developers/how-approvals-work.md)). |
| Allow | Releases without asking and records each release, once you confirm in the app. |
| Block | Refuses without asking. |

## What an agent sees

An agent sees each item its bridge's `--expose` reaches ([what it can see](mcp.md#what-the-agent-can-see)): title, group, tags, website and, while Every agent's rule for Text is Allow, as by default, username. Hosts and references, off by default, also shows Host fields and which items reference others; those then reach the agent's AI provider too.

<a id="protected-stages"></a>

## Protected stages

A stage named `prod`, `production`, `prod-…` or `production-…`, such as `env:billing:prod`, is protected. Its values and runs are asked every time, even under Allow, with no Always allow. Block still refuses without asking.

## One agent's own rules

An agent's page in Agents can set any type differently for that agent, and lists its Always allows with Remove: those kept until removed, and those lasting until the vault locks, which are held in memory only and also end when keypaste quits or any rule for that agent changes, every agent's included. Every agent's Always allow lasts sets which a new one is: Until the vault locks, the default, or Until I remove it. It is kept in the vault, for this computer, never in the rules file, so no other program can change it. The most specific setting decides: an Always allow or Always block, then the agent's rule, then Every agent. Rules follow the agent's name its bridge was registered with, never the name the agent calls itself.

## Running commands

An agent may run a command with values in its environment only once run is on for it, and only through a bridge that offers `run` ([`--allow-run`](mcp.md#running-a-command-with-secrets---allow-run)). Every agent's May run commands, off by default, sets it for every agent, and turning it on asks you to confirm first. An agent's page sets its own On or Off, or follows Every agent. A bridge with no agent's name never runs. Every run is put to you. A run needing a blocked value is refused.

## Where they are kept

Each vault's settings are kept in `~/.keypaste/agents/` on this computer, never in the vault, so a synced or edited vault gives an agent nothing more. The app seals each change with a key the vault holds. A file edited outside keypaste, copied, restored or deleted is ignored: keypaste asks about every value, except those it always blocks, and no agent may run commands. The same holds when you put back an older copy of the vault: its newer rules wait, only what they block still holds, and all of them hold again once the newer vault is back.

While the rules are ignored, keypaste leaves the file as it is, says why, and refuses every change to them. You still answer each request as it comes, and an Always allow until the vault locks still works. To set rules again, unlock the vault in the app and run [`keypaste agents start-over`](cli/agents.md). The app asks you first. New rules begin at each type's default, and the old file goes to `~/.keypaste/agents/old/`, which holds the last three for each vault.

Rules go by the vault's place. After you move, rename or copy a vault, keypaste can't tell a moved one from a copy, so there it keeps to what the earlier rules block and to nothing they allow. So does a backup or an older copy you open somewhere else. Put the vault back and its rules hold again, or start its own over, which keeps the blocks.

A file keypaste 1.0.0 wrote keeps its seal and is read as the same rules: an agent whose run was on keeps its own On, and any other follows Every agent, whose run is off, so no agent gains anything. The first unlock rewrites it once in the new form, with one `rules-changed` line in the log.

The file keypaste 1.0.2 or earlier wrote is kept as it was, as `~/.keypaste/agents/old/<vault>.before-1.1.0.toml`. An earlier keypaste refuses the new form, and follows its own file again once you put that copy back in the file's place. This keypaste doesn't, once it has written its own: it keeps to what that file blocks until you start the rules over.

## Limits

- Nobody reads the agent's reason for a release under Allow or Always allow, and the agent keeps what it got ([THREATS](../THREATS.md) T-12).
- An Allow covers values added later, such as an item tagged into a project afterwards (T-13).
- Another program running as you that starts a bridge gets whatever is allowed, for every agent or for the agent's name it uses (T-14).

`scripts/verify-policy-e2e.sh` runs the app's approval code, a bridge and `keypaste agents`: an agent with no rules is asked, a hand-edited Allow releases nothing, `keypaste agents` turns run on only through the app with the vault open, and an old `policy.toml` grants nothing.
