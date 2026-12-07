<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/keypaste-wordmark-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/brand/keypaste-wordmark-light.svg">
    <img alt="keypaste" src="assets/brand/keypaste-wordmark-light.svg" width="240">
  </picture>
</h1>

<p align="center">One place for all your access, on a KeePass file you own.</p>

keypaste is a password manager for your logins, API keys and project values. They live in one KeePass (KDBX) file on your computer, with no account, and KeePassXC opens the same file. One app fills your logins in the browser, hands a project's values to the commands you run, sends an item through a link that opens a set number of times, and answers the AI agents you connect.

<p align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/items-dark.png"><img src="assets/screenshots/items-light.png" width="720" alt="The keypaste window: a vault's items in a list, and a GitHub login open beside it with its username, a masked password, custom fields and tags."></picture><br><sub>The desktop app</sub></p>

## What it does

- **Your vault, your file.** A standard KDBX file with no account or cloud. keypaste writes no cryptography of its own, and CI checks every file it writes against KeePassXC.
- **Logins in your browser.** keypaste's extension for Chrome, Edge and Firefox fills the login you pick, and the app sets browser fill up in each browser where the extension is installed. From the extension's next store version, a sign-in split across pages continues from that one pick.
- **Projects without `.env`.** Items tagged for a project hold its variables. `keypaste run -- npm start` gives them to one command, the shell hook loads them as you `cd` in, and a folder's sealed `.env.keypaste` names its project without holding a value.
- **AI agents ask, you answer.** An agent asks for one value at a time, and the app asks you, unless a rule you set for every agent, or for that one, already answers. A value the vault lacks you type in keypaste, not the chat, and keypaste puts it into one command or your vault without returning it to the agent. Every request, allowed or refused, goes in a local log.
- **Share into a vault, not a chat.** A share link is encrypted on your computer and opens in the other person's keypaste a set number of times.
- **Local.** Using your vault sends nothing. The app checks for updates unless you turn that off; [What keypaste sends](docs/network.md) lists every request it can make.

What an agent is given goes to that AI tool and its model's provider. A run hands a project's values to one command once, not to the agent, and keypaste doesn't track the command afterwards: it can print or send them, a run is no sandbox, and locking stops only future releases; [Running agents safely](docs/safe-agents.md) sets up your tool's sandbox, and [Security features](docs/security-features.md) says what each safeguard gives you and where it stops.

## Install

[Download the desktop app](https://keypaste.com/download/) for macOS, Windows or Linux; it includes the `keypaste` command. Each version's files, with a `.sha256` checksum for each, are at `https://dl.keypaste.com/v<version>/`, and [Verifying a release](SECURITY.md#verifying-a-release) checks a download's checksum and build attestation. The command-line tool on its own: [install it](docs/install.md), or [build it from source](docs/install.md#building-from-source). The browser extension: [Chrome](https://chromewebstore.google.com/detail/keypaste/kabnajpeogcbndlfgibmhiichfkgpdla), [Edge](https://microsoftedge.microsoft.com/addons/detail/fnecgepocmpbfaplbgmoolfkaphlbfpc), [Firefox](https://addons.mozilla.org/firefox/addon/keypaste/).

## Start

1. Open keypaste and click **Create a vault…**, or open a KeePass file you already use. The first time, a short tour shows an item, a project, connecting an agent and locking.
2. Put the `keypaste` command on your `PATH` from Settings › keypaste in a terminal.
3. Keep a value for a project, then run a command with it. While the app has the vault open, it asks you before the run gets anything:

   ```sh
   keypaste project set demo STRIPE_KEY
   keypaste run demo -- npm start
   ```

4. In **Agents**, click **+** (Connect an AI tool…), or run `keypaste setup`. Leave the app open with the vault unlocked: it answers your agents, and with it closed, an agent is told to ask you to open keypaste.

[Help](docs/help/README.md) walks through each step in the app, and [Give an AI agent its first key](docs/start.md) does it from a terminal.

## Docs

[Guides](docs/) · [Features](docs/FEATURES.md) · [Security features](docs/security-features.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md) · [keypaste.com](https://keypaste.com)

Report a bug or ask for a feature in [GitHub issues](https://github.com/notinferred/keypaste/issues). Report a security problem privately to <security@keypaste.com>, never in an issue ([how to report](SECURITY.md#reporting-a-vulnerability)).

[AGPL-3.0](LICENSE)
