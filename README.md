<h1 align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/keypaste-wordmark-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/brand/keypaste-wordmark-light.svg">
    <img alt="keypaste" src="assets/brand/keypaste-wordmark-light.svg" width="240">
  </picture>
</h1>

<p align="center">AI agents get your secrets only when you say yes.</p>

keypaste keeps your passwords, API keys and project values in a KeePass file on your computer, with no account. When an AI agent such as Claude Code needs a secret, it asks for that one value, and you allow or deny it. Every request is logged, and KeePassXC opens the same file.

<p align="center"><img src="docs/demo/keypaste-demo.gif" width="720" alt="./deploy.sh stops because STRIPE_KEY is not set. An agent asks keypaste for it; in the app's prompt you type the value and choose Use once, then let the agent run ./deploy.sh once with it. keypaste keeps nothing."></p>

<p align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/approval-dark.png"><img src="assets/screenshots/approval-light.png" width="360" alt="An agent's request: claude-code asks for STRIPE_SECRET_KEY, with its reason quoted and the choices Deny, Always allow and Allow once."></picture><br><sub>The desktop app</sub></p>

## Why keypaste

- **Your vault, your file.** A standard KDBX file with no account or cloud. KeePassXC opens it too, and keypaste writes no cryptography of its own.
- **Agents ask, you decide.** An agent gets one field per request, only after you allow it. Every request, allowed or refused, goes in a local log.
- **Your env lives in your vault.** Your terminal loads a project's values when you `cd` in (`keypaste hook`), or `keypaste run -- npm start` gives them to one command. Nothing is written to disk.
- **Share into a vault, not a chat.** A share link sends a login or key straight into someone else's keypaste, and opens once.
- **Works with your tools.** The app connects Claude Code, Cursor, Codex and other MCP tools, and the browser extension fills logins in Chrome, Edge and Firefox.

## Install

keypaste 1.0 is out for macOS, Windows and Linux: [download the desktop app](https://keypaste.com/download/), which includes the `keypaste` command. The command-line tool on its own: [install it](docs/install.md). Browser extension: [Chrome](https://chromewebstore.google.com/detail/keypaste/kabnajpeogcbndlfgibmhiichfkgpdla), [Edge](https://microsoftedge.microsoft.com/addons/detail/fnecgepocmpbfaplbgmoolfkaphlbfpc), [Firefox](https://addons.mozilla.org/firefox/addon/keypaste/).

## Start

```sh
keypaste init ~/vault.kdbx
keypaste setup --vault ~/vault.kdbx
keypaste agent --vault ~/vault.kdbx
```

Create a vault, connect your AI tools, then answer their requests in this terminal.

## Docs

[Guides](docs/) · [Features](docs/FEATURES.md) · [Security features](docs/security-features.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md) · [keypaste.com](https://keypaste.com)

Report security problems privately to <security@keypaste.com>.

[AGPL-3.0](LICENSE)
