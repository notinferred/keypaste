# Connect an AI tool

Let an AI tool such as Claude Code, Codex or Cursor ask keypaste for a key, and decide each time whether it gets it.

**Before you start:**

- keypaste open, with your vault unlocked.
- The AI tool installed on this computer.

## Connect it

1. Click **Agents** at the left of keypaste's window, then click **+** (Connect an AI tool…).
2. Pick your tool and click **Continue**. For one that isn't listed, pick **Another** and give it a name.
3. keypaste shows the command it will run, or the lines it will add and the file they go in.
4. Click **Run it for me**. For a tool you named yourself, copy the lines into its MCP settings.
5. Start a new session in the tool, or restart it. Until it first asks, Agents says **Not loaded yet**.

A tool that is already set up but has not been used with this vault says so. One click connects it here. If the vault is read-only, make its file writable first.

![The Connect an AI tool sheet listing the tools found on this computer](images/connect-ai-tool.png)

To choose what the tool may use without asking, or never, choose it in **Agents** ([Set what each agent gets](../developers/set-what-each-agent-gets.md)).

## Answer its first request

1. Leave keypaste running with your vault unlocked, and ask your AI tool to do something that needs a key.
2. keypaste shows which tool is asking, for which item, and the reason the tool gave.
3. Click **Deny** to send nothing, **Allow once** to send this one value, or **Always allow** to keep sending that field to that tool without asking. A line under the answers says how long Always allow lasts.

By default **Always allow** lasts until the vault locks. It also ends when keypaste quits or you change that tool's rules, and you can remove it sooner from the tool's page in **Agents**. To make it last until you remove it instead, choose Until I remove it under Always allow lasts in **Agents › Every agent**. **Security › Activity log** lists every request and its answer, never the value.

![keypaste asking whether to give Claude Code a key, with Deny, Allow once and Always allow](images/agent-request.png)

## If it doesn't work

- **Your tool isn't listed.** Pick **Another**, name it, and add what keypaste shows to your tool's MCP settings. The tool then starts the `keypaste` command, so on a Mac or Linux link the command first in **Settings › General**.
- **keypaste says the tool's command doesn't start.** The tool is on this computer but its installation is broken. Reinstall it, then connect it again.
- **The tool says keypaste is locked or not running.** Every request is refused while your vault is locked. Unlock it in keypaste and ask again.
- **The tool says it can't reach the keypaste app.** Quit keypaste, open it again and unlock your vault, then ask again. If it still can't, restart the tool.
- **The tool doesn't see keypaste.** Restart the tool, then start a new conversation in it.

## Related

- [Unlock your vault](unlock-your-vault.md)
- [How approvals work](../developers/how-approvals-work.md)
- [Connect an AI tool from a terminal](../mcp-setup.md)
