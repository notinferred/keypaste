<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/keypaste-wordmark-dark.svg">
    <img alt="keypaste" src="assets/brand/keypaste-wordmark-light.svg" width="260">
  </picture>
</p>

<p align="center"><b>One place for all your access, on a KeePass file you own.</b></p>

<p align="center">
  <a href="https://keypaste.com/download/">Download</a> ·
  <a href="docs/help/README.md">Help</a> ·
  <a href="docs/README.md">Docs</a> ·
  <a href="SECURITY.md">Security</a> ·
  <a href="CHANGELOG.md">What's new</a> ·
  <a href="https://keypaste.com">Website</a> ·
  <a href="LICENSE">AGPL-3.0</a>
</p>

<p align="center"><img src="assets/screenshots/items-dark.png" width="900" alt="keypaste's main window: projects and folders on the left, a list of items, and a GitHub login open with its one-time code and who used it"></p>

[![Indexed on TensorBlock MCP Index](https://mcp-index.tensorblock.co/v1/servers/github-notinferred-keypaste-ab663bae/badge.svg)](https://www.tensorblock.co/mcp/servers/github-notinferred-keypaste-ab663bae)

Your passwords are in one app, your API keys are in `.env` files, and your AI agent can read those files. keypaste keeps them all in one vault on your computer, and you decide what each agent can use.

## What you get

| Feature | What it does |
|---|---|
| **A vault you own** | One KeePass file, with no account. KeePassXC opens it too. |
| **Logins in your browser** | Fill logins and one-time codes in [Chrome](https://chromewebstore.google.com/detail/keypaste/kabnajpeogcbndlfgibmhiichfkgpdla), [Edge](https://microsoftedge.microsoft.com/addons/detail/fnecgepocmpbfaplbgmoolfkaphlbfpc) and [Firefox](https://addons.mozilla.org/firefox/addon/keypaste/). |
| **Keys for every environment** | See dev, staging and production side by side, and write the `.env` your program loads. |
| **Share links** | Send a login or key through a link that opens only as often as you allow, then expires. |

## Your agent asks. You decide.

<p align="center"><img src="assets/screenshots/approval-dark.png" width="460" alt="Claude Code asks to use a project's dev keys to run one command, with Deny, Allow once and Always allow"></p>

When Claude Code, Codex or Cursor needs a key, keypaste shows you who is asking, for what and why. You can let development keys through and keep production out of reach. Every request is in a log on your computer.

It also works with Claude Desktop, VS Code, Gemini CLI and Devin. [Connect your AI tools](docs/help/connect-an-ai-tool.md)

## Install

| System | How |
|---|---|
| **macOS** | [Download](https://keypaste.com/download/) or `brew install --cask notinferred/keypaste/keypaste` |
| **Windows** | [Download](https://keypaste.com/download/) or use [Scoop](docs/install.md#windows) |
| **Linux** | [Download](https://keypaste.com/download/) or use [apt and dnf](docs/install.md#linux) |

Each one includes the `keypaste` command. [Every way to install](docs/install.md)

## Read more

| If you want to | Go to |
|---|---|
| Take the first steps | [Help](docs/help/README.md) |
| Give an agent its first key | [Start from a terminal](docs/start.md) |
| Know what keypaste protects, and what it doesn't | [Security features](docs/security-features.md) and [threat model](THREATS.md) |
| See what keypaste sends | [Network](docs/network.md) |
| Report a security problem | <security@keypaste.com>, privately ([how](SECURITY.md#reporting-a-vulnerability)) |
| Report a bug, or change the code | [Issues](https://github.com/notinferred/keypaste/issues) and [contributing](CONTRIBUTING.md) |
