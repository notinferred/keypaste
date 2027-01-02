# Agents' settings

What each AI agent can find in a vault, and what happens when it uses something. It is set in the app, under Agents. [Set what each agent gets](developers/set-what-each-agent-gets.md) walks through it.

An agent finds nothing in a vault until its tool is connected there, which one press on Agents does. Until then [each use asks](#a-tool-keypaste-doesnt-recognize). A vault opened later shows a tool that is set up on this computer, and connects it the same way.

## Who a setting is for

**All agents**, at the top of Agents once there is more than one, holds what every agent follows. An agent's own page holds what is set for it alone. While only one agent is connected and nothing is, its page sets what all agents follow.

When you connect a tool and All agents gives more than a new tool gets, Connect lists it. **Ask each time** is chosen at first: that tool then finds and gets only what a new one does, whatever All agents gives later. **Same as your other tools** makes it follow All agents. What is Never for all agents stays Never either way. A tool you connect again keeps the asks and Nevers it had.

## Scope

What an agent can find and ask for. It sees names, never values.

| Switch | Starts | On means |
|---|---|---|
| Everything | Off | Every switch below except Read values, and what you add later |
| Projects | On | The names, environments and keys of all projects, later ones included, or of those you choose |
| Logins, Notes, Cards, Other items | Off | Items of that kind outside projects. Logins holds those of no kind, and Other items the rest, such as API keys and servers |
| Private keys and passkeys | Off | SSH keys, and the private keys and passkeys other items hold |
| Single folders and items | None | What you add. In a folder, private keys and passkeys need their own switch |
| Read values | Off | It can ask for a value itself, which then reaches its AI provider |

Outside your projects, an agent gets only what matches the words it searches for. What is off gets the answer a missing item gets. When a connected tool first tries a kind that is off, or to read a value while that is off, one card asks you: **Keep it off**, or **Open settings** to turn it on. An item in a project goes by Projects, whatever its kind.

## Access

What happens when an agent uses something.

| Answer | What it does |
|---|---|
| Asks | Puts each request to you ([How approvals work](developers/how-approvals-work.md)). It holds where you set nothing, unless the row says otherwise |
| Without asking | Gives it and records it in the [audit log](audit-log.md), until you change it, keypaste locks or a time you choose. For a tool nobody can check it also [ends when that quits](#which-program-a-setting-is-for) |
| Never | Refuses without asking, until you change it. What an agent may never use is hidden from it too |

| Row | What it covers |
|---|---|
| Everything | Commands that use anything the agent can find, except private keys and passkeys |
| All projects, Production in every project, a project, an environment | Commands that use their keys, and those you add later |
| Logins and the other kinds that are on, their folders and items | Commands that use them |
| Private keys and passkeys | Commands that use one. No wider row allows it |
| Read values | Giving the agent the value itself, or running a [command that could reveal it](#running-commands). Private keys, passkeys and setup keys have a row of their own, which starts at Never |
| Values in one request | How many a request can ask for. [Several always ask](approvals.md#linked-sets) |
| Add and change items | Saving keys the agent was given, moving items to Trash, and deleting forever an item the agent created. Replacing a value and marking an item expired never go without asking |

An agent can tag an item `needs-update`, or take the tag off, without asking, except where Move to Trash is Never. A tool keypaste [doesn't recognize](#a-tool-keypaste-doesnt-recognize) asks. A one-time code gives its current code only.

## Which setting decides

- **The narrower place wins:** an item over its project, a project over everything. Where two only overlap, such as a project and Production in every project, the stricter wins.
- **An agent's own setting wins over All agents'.** A Never for all agents still holds unless the agent's own setting is for the same place or one inside it, and so does an Asks for a narrower place.
- **A wider Without asking leaves your narrower Asks and Never.** The menu names the places that still ask and can change them with it.
- **Without asking covers only what was on in Scope when you gave it.** What you turn on or tick later asks, also when you turned it off before. With all projects on, later projects are covered.
- **For an agent with its own Scope,** All agents' wider Without asking covers projects only.
- **A value that links to another item, or includes another field** as `{PASSWORD}` does, is checked at each, and the strictest answer holds. So a linked key asks until the linked item is set to Without asking too.
- **A key you marked not secret** is read without asking once Read values is on, unless you set Asks or Never for it or a place it is in.

Settings follow the name an agent's tool was set up with, never the name the agent calls itself.

## Which program a setting is for

Any program can use a tool's name. Never and every other limit hold for all of them. What a tool may do without asking holds only for the one you mean:

| The tool | Without asking holds for |
|---|---|
| Claude Code and Codex on a Mac and Windows, and Cursor's editor on Windows, whose maker keypaste can check | The program its maker signed |
| Any other tool, and every tool on Linux | The run you confirmed or allowed something in, until it or keypaste quits |
| One of those, or Cursor, with **Any program using this name** on **Gets what you set** | Any program, unless another maker signed it |

A tool connected before keypaste 1.2.0 asks once whether it is still yours. Yes keeps its settings. No ends what it did without asking.

### A tool keypaste doesn't recognize

This is a tool with no name, one not connected in this vault, or a program that uses Claude Code's, Codex's or Cursor's name without matching its maker. It can't search or list, and is told no names. It can ask for what it names itself, within All agents' settings. Each use asks, one command included, and nothing you allow lasts.

Its card has **Connect…** and, in Details, **Never**, for that name or for every tool with no name. Never refuses without a card. To end it, pick **Asks** for that tool in Agents, on its page or under **Set to Never**.

After an update, a program that doesn't match can be the tool itself, so restart it. Cursor's command line on Windows never matches, so set **Any program using this name** to **Gets what you set** for it.

<a id="protected-stages"></a>

## Production

A stage named `prod`, `production`, `prod-…` or `production-…`, such as `env:billing:prod`, is protected in two ways: copying it as a `.env` is confirmed first, and another environment's value is never offered to fill it.

## Running commands

Every agent is offered `run`, which puts values in one command's environment. A command asks as the row for its keys says.

A command that looks like it would show, copy or send a secret also follows Read values, and so does one whose effect can't be told, such as code written inside it. It asks even where its keys need no asking. Without asking on Read values lets it through too, and Never refuses it. A script, a renamed program or code written in an unusual way can still reveal a value unnoticed.

A key that is Never, or that the agent can't find, refuses a command that names it and is left out of one that takes the whole environment.

## Disconnecting

Disconnect… on an agent's page shows the command or lines that take keypaste out of the tool, and removes them for you if you like. What the agent could use without asking, and a number of values in one request higher than all agents', end in every vault, also in one that is locked now, and it is shown nothing until you connect it there again. What you set to Never stays. [`keypaste agents rm`](cli/agents.md) does the same from a terminal, and leaves the tool's own configuration as it is.

## Where they are kept

Each vault's settings live in `~/.keypaste/agents/` on this computer. The app seals changes with a key in the vault. An unreadable file stops requests. If the file is missing or doesn't match, automatic permissions stop. After a restore, **Never** holds only where keypaste can recover the restriction. Review connected tools and restrictions before approving anything.

While the settings are ignored, keypaste leaves the file as it is, says why, and refuses every change to them. You still answer each request as it comes. A tool without a name, and one you showed less than a newly connected tool sees, is told no item names meanwhile. To set them again, unlock the vault in the app and run [`keypaste agents start-over`](cli/agents.md). The app asks you first. New settings begin as a new vault's do, but whatever saw less sees nothing until you choose what. The old file goes to `~/.keypaste/agents/old/`, which holds the last three for each vault.

After you move, rename or copy a vault, its agents' pages ask whether it is the same vault, moved. Until you answer, agents ask every time. If it moved, what you allowed stays. If it's a copy, agents ask again. A backup put back at the old path is a copy. Only restrictions keypaste can recover carry over.

Saved permissions can work again when you unlock a read-only vault. A tool can't be connected in it and its settings can't be changed until it can be written again, because each change is counted in the vault.

`~/.keypaste/agent-connections.json` holds an ID for each connected tool, and an agent is connected in a vault only while the vault's settings hold the same one. The vault itself keeps a one-way fingerprint of it, tied to this computer, which only keeps the tool connected while its settings are ignored, and whether the tool, or all agents, saw less than a new one. Disconnecting replaces the ID, so the fingerprint no longer matches. While the file is missing or can't be read, no tool is connected. Their settings stay until you give all agents more. In a vault without one, such as one that was read-only since the upgrade, an ignored file leaves no tool connected, and Agents says to connect them again.

## From 1.0.2

The first time this keypaste opens a vault, it turns each Block of an earlier version into a Never at least as wide. What an earlier version gave without asking isn't carried over: it asks again. An agent that got something from the vault before, by this computer's audit log, is connected in it already. The earlier file is kept as `~/.keypaste/agents/old/<vault>.before-1.1.0.toml`. An earlier keypaste refuses the new form, and follows its own file again once you put that copy back in its place. This keypaste doesn't, once it has written its own.

## From 1.1.0, 1.1.1 or 1.1.2

The first time this keypaste can write to a vault, it converts the agents' settings and keeps the earlier file as `~/.keypaste/agents/old/<vault>.before-1.2.0.toml`. Every Never, Asks and limit stays. Read values starts off, and what an agent could see becomes its Scope. Where a setting has no exact match, the agent asks. What a tool uses without asking stays for running commands, once you say it [is still yours](#which-program-a-setting-is-for). An earlier keypaste refuses the new file, also with the old one put back. To go back, start the settings over there.

## Limits

- Nobody reads the agent's reason for what it gets without asking, and the agent keeps what it got ([THREATS](../THREATS.md) T-12).
- keypaste checks the program at the other end of its bridge. Another program running as you that gives your tool its words gets what the tool gets. So does any program using its name, once you set **Any program using this name** to **Gets what you set** (T-3, T-14).
