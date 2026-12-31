# Agents' settings

What each AI agent may see and use in a vault, and whether you're asked first. You see and change it in the app, under Agents. [Set what each agent gets](developers/set-what-each-agent-gets.md) walks through it.

An agent gets nothing from a vault until its tool is connected there, which one press on Agents does. Only a tool set up by hand without a name needs no connecting ([below](#which-setting-decides)). A vault opened later shows a tool that is set up on this computer, and connects it the same way.

## What you can set

A setting says who asks, what for, where, and the answer. **All agents**, at the top of Agents once there is more than one, holds what every agent follows. An agent's own page holds only what differs for it. While only one agent is connected, its page sets what all agents follow.

When you connect a tool and All agents gives more than a new tool gets, Connect lists it: what goes without asking, reading private keys, passkeys or setup keys, names outside your projects, and more than four values in one request. **Ask each time** is chosen at first. That tool then asks for everything, keys you marked not secret included, sees only your projects, and is refused what a new tool is, whatever All agents gives later. What is Never for all agents stays Never for it. **Same as your other tools** makes it follow All agents, now and later. Either way you can change it on the tool's page. With nothing more to give, Connect asks nothing, and the tool follows All agents. A tool you connect again after a disconnect keeps the asks and Nevers it had.

| Answer | What it does |
|---|---|
| Asks | Puts each request to you ([How approvals work](developers/how-approvals-work.md)). |
| Without asking | Gives it and records it in the [audit log](audit-log.md). It ends when the vault locks, unless you choose another end: 18:00, today or tomorrow as the choice says, or Until I remove it. |
| Never | Refuses without asking, until you remove it. |

| Row | What it covers |
|---|---|
| Can use | Commands that use the keys of a place: a project's environment, an item, all development or production keys, or everything else |
| Can see | Which names an agent is shown, never a secret value |
| Read values into the conversation | Giving the agent the value itself, which then reaches its AI provider. Private keys, passkeys and setup keys have a row of their own, and a yes for reading in general never releases them |
| Values in one request | Four values by default, up to six for a named agent and at most four for an unnamed one. Releasing a set requires approval of the whole list |
| Add and change items | Saving keys the agent was given, moving items to Trash, and deleting forever an item the agent itself created. Replacing a value and marking an item expired never go without asking |

**When it asks** sets the first row for every key at once: Every time, Per project, You pick, or Don't ask. What you set for one project, folder or item stays, and so does the answer for private keys. Per project is what holds at first: a command asks until you choose Always allow on its card, which then covers what its second step shows, usually that environment's keys. Don't ask lasts until you change it.

## Which setting decides

- A setting for a more exact place wins over a wider one: an item over its project, a project over everything.
- An agent's own setting wins over All agents', except that a Never for all agents holds unless the agent's own setting is for the same place or one inside it.
- Of two for the same place, the stricter wins.
- A tool set up without a name is told no names. It follows All agents in every vault it reaches, but asks each time where All agents says Without asking. Only reading a key you marked not secret needs no answer. It never gets more than four values in one request.
- A value that links to another item's field is decided for both, and the stricter answer holds. So a linked key asks every time, even where its project is set to Without asking, until the linked item is set to Without asking too.

Settings follow the name an agent's tool was set up with, never the name the agent calls itself. They cover what is added to a place later, such as a key you put in a project afterwards.

## Which program a setting is for

Any program can use a tool's name. Never and every other limit hold for all of them. What a tool may do without asking holds only for the one you mean:

| The tool | Without asking holds for |
|---|---|
| Claude Code and Codex on a Mac and Windows, and Cursor's editor on Windows, whose maker keypaste can check | The program its maker signed |
| Any other tool, and every tool on Linux | The run you confirmed or allowed something in, until it or keypaste quits |
| One of those, or Cursor, with **Any program using this name** turned on | Any program, unless another maker signed it |

A tool connected before keypaste 1.2.0 asks once whether it is still yours. Yes keeps its settings. No ends what it did without asking.

A program that uses Claude Code's, Codex's or Cursor's name and that keypaste can't match to its maker sees no names and asks each time. After an update that can be the tool itself, so restart it. Cursor's command line on Windows never matches, so turn on **Any program using this name** for it.

## Until you set anything

| What | Answer |
|---|---|
| Use, read, add and change | Asks |
| Read a private key, a passkey or a one-time code's setup key | Never |
| Read a key you marked not secret | Without asking, except where reading values is Never, or where you added Asks for a project, an environment, an item, a key or one tool |
| Tag an item `needs-update`, or take the tag off | Without asking, except where Move to Trash is Never. A program its tool's settings [aren't for](#which-program-a-setting-is-for), or one without a name, asks |
| Names | The title, folder, tags and website of the items in your projects. Other items aren't shown until you add them under Can see |

What an agent gets follows the field's type: a one-time code gives its current code only, and a file is one attachment, by name, at most 5 MiB.

<a id="protected-stages"></a>

## Production

An agent's requests for production are asked about like any other environment's, and Agents has a row for all production keys. A stage named `prod`, `production`, `prod-…` or `production-…`, such as `env:billing:prod`, is still protected in two ways: copying it as a `.env` is confirmed first, and another environment's value is never offered to fill it.

## Running commands

Every connected agent is offered `run`, which puts values in one command's environment. A command asks as the row for its keys says, and is refused where one of them is Never. An agent whose tool was set up without a name runs nothing.

## Disconnecting

Disconnect… on an agent's page shows the command or lines that take keypaste out of the tool, and removes them for you if you like. What the agent could use without asking, and a number of values in one request higher than all agents', end in every vault, also in one that is locked now, and it is shown nothing until you connect it there again. What you set to Never stays. [`keypaste agents rm`](cli/agents.md) does the same from a terminal, and leaves the tool's own configuration as it is.

## Where they are kept

Each vault's settings live in `~/.keypaste/agents/` on this computer. The app seals changes with a key in the vault. An unreadable file stops requests. If the file is missing or doesn't match, automatic permissions stop. After a restore, **Never** holds only where keypaste can recover the restriction. Review connected tools and restrictions before approving anything.

While the settings are ignored, keypaste leaves the file as it is, says why, and refuses every change to them. You still answer each request as it comes. A tool without a name, and one you showed less than a newly connected tool sees, is told no item names meanwhile. To set them again, unlock the vault in the app and run [`keypaste agents start-over`](cli/agents.md). The app asks you first. New settings begin as a new vault's do, but whatever saw less sees nothing until you choose what. The old file goes to `~/.keypaste/agents/old/`, which holds the last three for each vault.

After you move, rename or copy a vault, its agents' pages ask whether it is the same vault, moved. Until you answer, agents ask every time. If it moved, what you allowed stays. If it's a copy, agents ask again. A backup put back at the old path is a copy. Only restrictions keypaste can recover carry over.

Saved permissions can work again when you unlock a read-only vault. A tool can't be connected in it and its settings can't be changed until it can be written again, because each change is counted in the vault.

`~/.keypaste/agent-connections.json` holds an ID for each connected tool, and an agent is connected in a vault only while the vault's settings hold the same one. The vault itself keeps a one-way fingerprint of it, tied to this computer, which only lets the tool ask while its settings are ignored, and whether the tool, or all agents, saw less than a new one. Disconnecting replaces the ID, so the fingerprint no longer matches. While the file is missing or can't be read, no tool is connected, but their settings are kept. In a vault without one, such as one that was read-only since the upgrade, an ignored file leaves no tool connected, and Agents says to connect them again.

## From 1.0.2

The first time this keypaste opens a vault, it turns each Block of an earlier version into a Never at least as wide. What an earlier version gave without asking isn't carried over: it asks again. An agent that got something from the vault before, by this computer's audit log, is connected in it already. The earlier file is kept as `~/.keypaste/agents/old/<vault>.before-1.1.0.toml`. An earlier keypaste refuses the new form, and follows its own file again once you put that copy back in its place. This keypaste doesn't, once it has written its own.

## From 1.1.0, 1.1.1 or 1.1.2

The first time this keypaste can write to a vault, it converts the agents' settings and keeps the earlier file as `~/.keypaste/agents/old/<vault>.before-1.2.0.toml`. Every Never, Asks and limit stays. What a tool uses without asking stays for running commands, once you say it [is still yours](#which-program-a-setting-is-for). An earlier keypaste refuses the new file, also with the old one put back. To go back, start the settings over there.

## Limits

- Nobody reads the agent's reason for what it gets without asking, and the agent keeps what it got ([THREATS](../THREATS.md) T-12).
- keypaste checks the program at the other end of its bridge. Another program running as you that gives your tool its words, or that you let use any name, gets what the tool gets (T-3, T-14).

`scripts/verify-policy-e2e.sh` runs the app's approval code and a bridge: an agent gets nothing until it is connected, one with no settings is asked, a hand-edited yes releases nothing, and an old `policy.toml` grants nothing.
