# How keypaste keeps agents in check

An agent gets a value only when you, or a setting you confirmed, say so. Each layer below holds that line; the last one is yours to set up.

## An agent sees names, not values

The bridge an AI tool starts lists item titles, groups, tags and websites, and usernames unless you hide them. What it can see at most is set when the tool is connected ([what it can see](../mcp.md#what-the-agent-can-see)). Item names are data, and whoever can edit the vault can write words into them for an agent to read.

## Each value passes the approver

Every value goes through the process holding the vault unlocked: the desktop app or `keypaste approve`. It asks you, or applies the agent's settings. An agent can't make keypaste ask for the master password, so a password window an agent caused is never keypaste's ([How approvals work](how-approvals-work.md)).

## Only a person loosens a setting

An Allow, or removing an Always block, is made in the app and confirmed there. `keypaste clients` in a terminal makes only changes that release nothing more, because a terminal can't prove a person agreed. Settings live on this computer, never in the vault, sealed with a key the vault holds: a settings file that was edited, copied or restored is ignored, and every kind is asked again ([agent settings](../policy.md#where-they-are-kept)).

## Some things are always asked

A value from a protected stage such as `prod`, a command run with an environment's variables, a linked set of fields, and moving, expiring or deleting an item are asked every time, whatever the settings say.

## Everything is recorded

Each answer is a line in a hash-chained audit log, written before the value leaves. A line never holds the value. `keypaste log verify` finds a line that was edited, and a hash you keep elsewhere catches lines cut from the end ([the audit log](../audit-log.md#knowing-it-has-not-been-edited)).

## What's yours to do

keypaste can't control an agent's shell. An agent's commands run as you, so unconfined they could rewrite the tool's configuration, replace the `keypaste` it starts, or read another program's environment.

- Turn on your AI tool's sandbox, and don't use modes that skip it ([Sandbox your AI tool](sandbox-your-ai-tool.md)).
- Treat a released value as the AI tool's, and its model provider's. Rotate a credential at its provider when that matters; locking keypaste doesn't take a value back.
- Read an agent's reason as a claim, and allow only what you expected.

## Next steps

- [Sandbox your AI tool](sandbox-your-ai-tool.md)
- [KeePass and AI agents](../keepass-and-agents.md)
- The full guarantees are [SECURITY](../../SECURITY.md)'s laws and limits, and each threat with what it leaves open is in [THREATS](../../THREATS.md).
