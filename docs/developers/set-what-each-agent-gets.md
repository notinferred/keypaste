# Set what each agent gets

You'll have an agent that uses a project's development keys without asking, asks about production, and never sees one item's value.

## Prerequisites

- An AI tool [connected](../mcp-setup.md), such as Claude Code.
- The vault unlocked in the keypaste app. Settings are seen and changed there only.

## 1. Open its page

In Agents, choose Claude Code. With several agents, choose All agents for what they share, or an agent's page and **Add an override** for what is only for it.

## 2. Choose what it can find

On **Scope**, leave **Projects** on. Press **All** beside it to choose only some. Turn on another kind, such as **Logins**, when a task needs it.

## 3. Let it use development keys

1. On **Access**, open the project.
2. Press **dev** and choose **Without asking**. The menu says what that covers. Press the row again to choose when it ends.

On Linux, start Claude Code before this step. What you allow there [ends when it quits](../policy.md#which-program-a-setting-is-for).

Each use is in the [audit log](../audit-log.md). A key linked to another item still asks until that item is on **Without asking** as well.

## 4. Refuse one item

1. Choose **Add an item**, find it and tick it.
2. Set the answer to **Never** and press **Add**.

A command that names it is refused. One that takes the whole environment runs without it. Neither asks you about that key.

## 5. Check what happened

The agent's page lists what it did **Today**, and **Security › Activity log** shows [decisions and refusals](../audit-log.md#limits-of-the-log) without the released values.

## 6. Take it back

Open the row's menu and choose **Remove**, or **Follow All agents** on an agent's own list. The row then goes by the [wider answer](../policy.md#which-setting-decides), which might be **Without asking**. Choose **Asks** instead to be asked there. To end everything an agent gets without asking, and show it no names, choose **Disconnect…** on its page, or use the command below. It can still ask for something it names itself. What you set to **Never** stays refused.

```sh
keypaste agents rm claude-code
```

## Next steps

- [Agents' settings](../policy.md): which setting decides, and where they are kept
- [How approvals work](how-approvals-work.md)
- [Sandbox your AI tool](sandbox-your-ai-tool.md)
