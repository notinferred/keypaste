# keypaste for developers

Connecting AI tools, using your vault's variables in projects, and the reference for the `keypaste` command. These pages are also published at [keypaste.com/developers](https://keypaste.com/developers/), in the order below.

## Get started

- [Install the CLI](../install.md): download, check and install the `keypaste` command, or build it from source.
- [Give an AI agent its first key](../start.md): make a vault, connect an AI tool and answer its first request.
- [Connect an AI tool](../mcp-setup.md): connect Claude Code, Codex, Cursor and other tools with `keypaste setup`.
- [Demo](../demo.md): Claude asks for a key, you approve it, and the deploy runs.

## Environments

- [Use your vault's env in a project](../replace-dotenv.md): move a project's `.env` into the vault and run your app from references.
- [Run in CI](../run-in-ci.md): give a CI job an environment's variables, with a vault password or a scoped token.

## Agents

- [Set what each agent gets](set-what-each-agent-gets.md): block, ask or allow each kind of value, and let an agent run commands.
- [Sandbox your AI tool](sandbox-your-ai-tool.md): stop an agent's shell commands from reaching around keypaste.

## Reference

- [CLI commands](../cli/README.md): every `keypaste` command, the flags every command takes, and exit codes.
- [keypaste env](../cli/env.md): import, export and compare an environment's stages.
- [keypaste run](../cli/run.md): run a command with an environment's variables.
- [keypaste hook](../cli/hook.md): load an environment's variables into your terminal when you enter its folder.
- [keypaste setup](../cli/setup.md): connect AI tools, each tool's entry, and troubleshooting.
- [keypaste approve](../cli/approve.md): hold a vault unlocked in a terminal and answer agents.
- [keypaste share](../cli/share.md): make, list, revoke and open share links.
- [keypaste token](../cli/token.md): scoped tokens and bundles for CI.
- [Agent settings](../policy.md): `keypaste clients`, each kind of value, and protected stages.
- [The bridge and its tools](../mcp.md): what `keypaste mcp` reaches and the tools an agent calls.
- [kp:// references](../references.md): name a value in a file you can commit.
- [The audit log](../audit-log.md): reading, checking and archiving the log, and what a line holds.
- [Files and environment variables](../files.md): where keypaste keeps things, and what each variable changes.
- [What keypaste keeps in a KeePass file](../kdbx.md): every field, tag and hidden key keypaste writes or reads.

## Concepts

- [How approvals work](how-approvals-work.md): the bridge, the approver and what each answer does.
- [How keypaste keeps agents in check](how-keypaste-keeps-agents-in-check.md): each safeguard, and what is left to you.
- [KeePass and AI agents](../keepass-and-agents.md): what stays the same in your KeePass file and what changes.
