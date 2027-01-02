# keypaste agents

Disconnects an agent from every vault on this computer, or starts a vault's agent rules over. What each agent may see and do is seen and changed in the app, under Agents. What each rule does is in [Agents' settings](../policy.md).

## Synopsis

```sh
keypaste agents rm <agent>
keypaste agents start-over [--vault <path>] [--approver <name>]
```

`<agent>` is the agent's name as the Agents page shows it, which `setup` and the app's Connect give each AI tool. `--approver` is the pipe to reach the app on, or `KEYPASTE_APPROVER`.

## Behaviour

- `rm` ends what the agent was allowed, in every vault on this computer, and it finds nothing until you connect it again in the app. It needs neither the app nor an unlocked vault: a vault that is locked now shows the agent nothing from its next unlock on. What you set to Never stays, also once the agent is connected again. It changes nothing in the AI tool's own configuration.
- `rm` of a name no vault opened here has connected works too, and says so, in case the name is mistyped.
- While keypaste [isn't using a vault's rules](../policy.md#where-they-are-kept), `start-over` begins new ones: the app asks you first, nothing allowed before holds, and the old file is kept. In a vault you moved or copied, and in an older copy of one, what its earlier rules block stays blocked. Rules in use are never started over.
- Each change made is a `rules-changed` line in the [audit log](../audit-log.md), or a `prompt` line once you allowed it in the app; one refused is logged saying why.

`keypaste clients`, its name before 1.0.1, runs nothing: it exits 1 and says `keypaste clients is now keypaste agents`.

## Examples

```sh
keypaste agents rm claude-code
keypaste agents start-over
```
