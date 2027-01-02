<a id="your-keepass-vault-cant-talk-to-ai--and-everyone-is-pasting-secrets-into-chats-instead"></a>

# KeePass and AI agents

A coding agent that needs a credential often asks you to paste it into the chat, where it stays. keypaste lets the agent ask your KeePass vault for one value instead, and you decide each time.

<a id="the-stance"></a>

## What stays the same

- **Your file.** The vault is a KDBX file on your computer, with no account or network. KeePassXC opens it ([compatibility tests](FEATURES.md#keepassxc-compatibility)).
- **Your items.** They stay ordinary KeePass entries ([what KeePassXC sees](cli/project.md#what-keepassxc-sees); [every field and key keypaste keeps](kdbx.md)).
- **Where it lives.** An existing file can stay where it is ([below](#using-your-keepass-file)).

<a id="one-credential-one-question-one-line-in-a-log"></a>

## What changes

**Agents can ask.** Your AI tool starts `keypaste mcp`, a bridge that holds no vault. You unlock the vault where you approve: in the keypaste app. An agent can bring up the unlock card, which takes your master password once nothing has been typed for a second.

**A search can identify accounts.** Results can include titles, groups, field names, project and environment tags, site origins and usernames readable without asking.

**You decide each value.** The agent's [settings](policy.md) say for each place whether it asks, gets the value without asking or never gets it. Reading is off until you turn it on, and then asks. Private keys, passkeys and code setup keys start at Never. A timeout releases nothing on that call, but you can still [answer some requests later](approvals.md).

The app asks in a window of its own: it names the agent, the value it asks for and where that is kept, and shows the agent's reason as the agent's claim, not keypaste's. You choose Deny or Allow.

**The app logs decisions locally.** If it can't record one, it refuses the release. [Interrupted requests can leave gaps](audit-log.md#limits-of-the-log).

```
2 records in /home/you/.keypaste/audit.jsonl

  time (UTC)           who                  item                 decision  method
  2026-07-27 09:57:42  claude-code (agent)  -                    granted   exposure
  2026-07-27 09:57:42  claude-code (agent)  env/demo/STRIPE_KEY  granted   prompt
```

[The demo](demo.md) runs this flow in about sixty seconds.

## Using your KeePass file

keypaste can keep editing an existing KeePass file where it is, or copy it into the vault you already use. The source file is only read when copied. [Import](import.md) shows both.

## Why approve locally

Credentials leak through AI prompts and [MCP configuration files](https://blog.gitguardian.com/the-state-of-secrets-sprawl-2026/), and malware has run installed coding agents to search for more, as in the [2025 `nx` compromise](https://blog.gitguardian.com/the-nx-s1ngularity-attack-inside-the-credential-leak/). keypaste applies KeePassXC's browser model, another program asking over a local channel and you confirming, to agents.

<a id="your-password-manager-probably-can-actually"></a>

Other password managers offer agent access with their own approval and delivery models. keypaste is an account-free, local approval bridge over a KDBX file.

<a id="what-this-does-not-do"></a>

## Limits

- A released value goes to the agent's AI tool, which may send it to a remote model or keep it. keypaste cannot erase those copies or revoke the credential.
- The log records the release, not later use.
- keypaste cannot verify the agent's reason.

See [what agents may do](security-model.md#what-agents-may-do) and [what can go wrong](../THREATS.md#a-tool-learns-more-than-you-expected).
