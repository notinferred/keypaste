# Connect an AI tool

Let an AI tool such as Claude Code, Codex or Cursor ask keypaste for a key, and decide each time whether it gets it.

**Before you start:**

- keypaste open, with your vault unlocked.
- The AI tool installed on this computer.

## Connect it

1. Click **Agents** at the left of keypaste's window, then click **+** (Connect an AI tool…).
2. Tick your tool. You can tick several to connect them at once.
3. keypaste shows the lines it will add to each tool's settings and the file they go in, or the command it will run. With several tools ticked, each has a row naming what keypaste changes; click **Show lines** to read its exact lines or command. If you have more than one vault, choose which ones it can reach: **All vaults**, which includes vaults you add later, or **Only these**, and tick them.
4. Click **Connect**, which names your tool, such as **Connect Cursor**, or says how many you ticked.
5. If keypaste says to restart the tool, quit it and open it again.

![The Connect an AI tool sheet listing the tools found on this computer](images/connect-ai-tool.png)

To change which vaults a connected tool reaches, choose it in **Agents**, click **Change…** beside **Vaults**, choose again and click **Save**.

## Answer its first request

1. Leave keypaste running with your vault unlocked, and ask your AI tool to do something that needs a key.
2. keypaste shows which tool is asking, for which item, and the reason the tool gave.
3. Click **Deny** to send nothing, **Allow once** to send this one value, or **Always allow** to keep sending that field to that tool without asking. A line under the answers says how long Always allow lasts.

By default **Always allow** lasts until the vault locks. It also ends when keypaste quits or you change that tool's rules, and you can remove it sooner from the tool's page in **Agents**. To make it last until you remove it instead, choose Until I remove it under Always allow lasts in **Agents › Every agent**. **Security › Activity log** lists every request and its answer, never the value.

![keypaste asking whether to give Claude Code a key, with Deny, Allow once and Always allow](images/agent-request.png)

## If it doesn't work

- **Your tool isn't listed.** Open **Set it up by hand** and add what it shows to your tool's MCP settings. The tool then starts the `keypaste` command, so on a Mac or Linux link the command first in **Settings › General**.
- **keypaste says the tool's command doesn't start.** The tool is on this computer but its installation is broken. Reinstall it, then tick it again.
- **The tool says keypaste is locked or not running.** Every request is refused while your vault is locked. Unlock it in keypaste and ask again.
- **The tool says it can't reach the keypaste app.** Quit keypaste, open it again and unlock your vault, then ask again. If it still can't, restart the tool.
- **The tool doesn't see keypaste.** Restart the tool, then start a new conversation in it.

## Related

- [Unlock your vault](unlock-your-vault.md)
- [How approvals work](../developers/how-approvals-work.md)
- [Connect an AI tool from a terminal](../mcp-setup.md)
