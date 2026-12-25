<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/keypaste-wordmark-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/brand/keypaste-wordmark-light.svg">
    <img alt="keypaste" src="assets/brand/keypaste-wordmark-light.svg" width="240">
  </picture>
</h1>

<p align="center"><b>One place for all your access, on a KeePass file you own.</b><br>Logins, API keys and project values, for you and the AI agents you work with.</p>

<p align="center">
  <a href="https://keypaste.com/download/">Download</a> |
  <a href="docs/">Docs</a> |
  <a href="docs/security-features.md">Security features</a> |
  <a href="https://keypaste.com">Website</a>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-AGPL--3.0-blue.svg" alt="keypaste is released under the AGPL-3.0 license."></a>
  <a href="https://github.com/notinferred/keypaste/releases"><img src="https://img.shields.io/github/v/release/notinferred/keypaste?label=release&color=brightgreen" alt="Latest keypaste release"></a>
</p>

<p align="center"><img src="docs/demo/keypaste-demo.gif" width="720" alt="./deploy.sh stops because STRIPE_KEY is not set. An agent asks keypaste for it; in the app's prompt you type the value and choose Use once, then let the agent run ./deploy.sh once with it. keypaste keeps nothing."></p>

## Introduction

keypaste is a password manager for your logins, API keys and project values. They live in one KeePass (KDBX) file on your computer, with no account, and KeePassXC opens the same file. One app fills your logins in the browser, hands a project's values to the commands you run, sends an item through a link that opens a set number of times, and answers the AI agents you connect.

## Features

### Your vault

Your secrets stay in a file you own, readable by any KeePass app.

- **[A standard KeePass file](docs/kdbx.md)**: KDBX 4, with no account or cloud. keypaste writes no cryptography of its own, and CI checks every file it writes against KeePassXC.
- **Unlock your way**: a master password, a key file, a YubiKey (not yet tested on a physical key), or Touch ID and Windows Hello after the first unlock.
- **Items, folders and saved searches**: templates for each kind of item, custom fields, attachments, tags, one-time codes, and one search from the title bar or any app.
- **History, Trash and backups**: restore an earlier value, recover a deleted item, and restore a backup from the unlock screen.
- **[Import](docs/import.md)**: from KeePass and other password managers, with a plan you can edit first.
- **Security report**: weak, reused or expiring passwords, and secrets left in notes.

### Browser fill

- **[Logins in your browser](docs/browser-fill.md)**: keypaste's extension for [Chrome](https://chromewebstore.google.com/detail/keypaste/kabnajpeogcbndlfgibmhiichfkgpdla), [Edge](https://microsoftedge.microsoft.com/addons/detail/fnecgepocmpbfaplbgmoolfkaphlbfpc) and [Firefox](https://addons.mozilla.org/firefox/addon/keypaste/) fills the login you pick.
- **Set up for you**: the app connects browser fill in each browser where the extension is installed.

### Projects without `.env` files

A project's variables are fields on items tagged for that project, so a value lives once in your vault and no plaintext `.env` is written.

- **[Run a command](docs/cli/run.md)**: `keypaste run -- npm start` gives a project's values to that one command.
- **[Load as you `cd`](docs/cli/hook.md)**: the shell hook loads a project's values when you enter its folder.
- **[A sealed link per folder](docs/references.md)**: `.env.keypaste` names the folder's project and holds no value; it is safe to commit, and nothing in it is used unless its seal holds.
- **Stages**: dev, staging and production values for each variable, with the stage chosen per command.
- **[Import a `.env`](docs/cli/project.md)**: move an existing file into keypaste, and undo it within 7 days.

### AI agents ask, you answer

- **[Connect your AI tools](docs/mcp.md)**: Claude Code, Codex, Cursor, Claude Desktop, VS Code, Gemini CLI and Devin, from the app or `keypaste setup`.
- **[One value per request](docs/approvals.md)**: an agent asks for one value at a time, and keypaste asks you, unless a rule you set already answers. Each field type is Ask, Allow or Block, for every agent or for one.
- **Allow until you lock**: Always allow lasts until the vault locks, unless you choose until you remove it.
- **Values the agent never sees**: a value the vault lacks you type in keypaste, not the chat, and keypaste puts it into one command or your vault without returning it to the agent.
- **[A local log](docs/audit-log.md)**: every request, allowed or refused, is recorded before keypaste answers, and `keypaste log verify` shows that no line was changed.

What an agent is given goes to that AI tool and its model's provider. A run hands a project's values to one command, not to the agent, and keypaste doesn't follow the command afterwards: it can print or send them, a run is no sandbox, and locking stops only future releases. [Running agents safely](docs/safe-agents.md) sets up your tool's sandbox, and [Security features](docs/security-features.md) says what each safeguard gives you and where it stops.

### Sharing

- **[Share links](docs/share-links.md)**: a link to a login or key, encrypted on your computer, that opens a set number of times in the other person's keypaste. keypaste.com stores the item only encrypted, so it can't read it.

### Local by default

- **No account, no network**: using your vault needs neither. The app asks for the icons of your items' websites by the site's name alone, checks for updates and sends a crash report if it stops working; Offline mode in Settings stops every request, updates and reports each have their own switch, and [What keypaste sends](docs/network.md) lists every request it can make.

## Getting started

[Download the desktop app](https://keypaste.com/download/) for macOS, Windows or Linux; it includes the `keypaste` command. The command-line tool on its own: [install it](docs/install.md), or [build it from source](docs/install.md#building-from-source).

1. Open keypaste and create a vault, or open a KeePass file you already use.
2. Put the `keypaste` command on your `PATH` from Settings › General › keypaste in a terminal.
3. Keep a value for a project, then run a command with it. While the app has the vault open, it asks you before the run gets anything:

   ```sh
   keypaste project set demo STRIPE_KEY
   keypaste run demo -- npm start
   ```

4. In **Agents**, click **+** (Connect an AI tool…), or run `keypaste setup`. Leave the app open with the vault unlocked: it answers your agents.

[Help](docs/help/README.md) walks through each step in the app, and [Give an AI agent its first key](docs/start.md) does it from a terminal.

## Open source

keypaste is free and open source under [AGPL-3.0](LICENSE): the app, the `keypaste` command and the MCP bridge. Its browser extension, a fork of KeePassXC-Browser, is GPL-3.0 in [keypaste-extension](https://github.com/notinferred/keypaste-extension). Local use needs no account.

Each version's files, with a checksum for each, are at `https://dl.keypaste.com/v<version>/`; [Verifying a release](SECURITY.md#verifying-a-release) checks a download's checksum and build attestation.

## Security

Report a security problem privately to <security@keypaste.com>, never in an issue or a pull request ([how to report](SECURITY.md#reporting-a-vulnerability)). [SECURITY](SECURITY.md) holds the laws every feature keeps, and [THREATS](THREATS.md) the threat model.

## Contributing

Report a bug or ask for a feature in [GitHub issues](https://github.com/notinferred/keypaste/issues). To change the code, start with [CONTRIBUTING](CONTRIBUTING.md) and the [code map](docs/ARCHITECTURE.md).
