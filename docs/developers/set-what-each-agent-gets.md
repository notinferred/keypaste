# Set what each agent gets

You'll have an agent that uses a project's development keys without asking, asks about production, and never sees one item's value.

## Prerequisites

- An AI tool [connected](../mcp-setup.md), such as Claude Code.
- The vault unlocked in the keypaste app. Settings are seen and changed there only.

## 1. Open its page

In Agents, choose Claude Code. With one agent connected, its page holds every setting, and an agent you connect later asks each time unless you pick the same for it as you connect it. With several, All agents holds what they share, and an agent's page holds what is only for it.

By default most reads ask. Private keys, passkeys and setup keys start at **Never**.

## 2. Let it use development keys

1. Under **Can use**, press **Development**. On an agent's page beside others, choose **Add an override**, then **A project or item…**, and pick the environment instead.
2. Choose **Without asking**.

The row says **Without asking, until lock**. Choose **Until I remove it** to keep it longer. Each use is in the [audit log](../audit-log.md).

A key linked to another item, such as a login, still asks every time. To end that, set the linked item to **Without asking** as well.

## 3. Refuse one item

1. Choose **Add a project or item**, find the item and tick it.
2. Set the answer to **Never** and press **Add**.

Commands that need its values are refused, and nothing asks you. A setting for an item wins over one for its project.

## 4. Check what happened

The agent's page lists what it did **Today**, and **Security › Activity log** shows [decisions and refusals](../audit-log.md#limits-of-the-log) without the released values.

## 5. Take it back

Press the row again and choose **Asks**. On an agent's page beside others, **Follow all agents** removes what is set for it alone. To end everything an agent may do, choose **Disconnect…** on its page, or from a terminal:

```sh
keypaste agents rm claude-code
```

## Next steps

- [Agents' settings](../policy.md): which setting decides, and where they are kept
- [How approvals work](how-approvals-work.md)
- [Sandbox your AI tool](sandbox-your-ai-tool.md)
