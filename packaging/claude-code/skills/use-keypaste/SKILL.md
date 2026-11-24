---
description: Use when a task needs a password, API key, token or other secret, such as a credential for a command, a value for a project's configuration or a login. Gets it through keypaste, the user's password vault, instead of asking the user for it.
---

# Use keypaste for secrets

The user keeps their secrets in keypaste. keypaste's tools ask the user, in keypaste, before any value reaches you, and record every request.

- Never ask the user to paste or type a secret into the conversation.
- Don't read `.env` files, KeePass files (`.kdbx`) or `~/.keypaste` to find one.
- Find what the task needs with `find_access` or `list_entry_names`, then ask for it with `request_credential`, `request_linked_set` or, for a command, `run`. Follow what those tools say.
- If no keypaste tools are available, keypaste isn't connected to Claude Code. Tell the user to run `keypaste setup --client claude-code`, or to use Agents › Connect in the keypaste app, then restart Claude Code. Don't run either yourself: what an agent may reach is the user's choice.
