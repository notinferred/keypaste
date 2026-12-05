# keypaste agents

Lists the rules agents follow on this computer, and changes them. Every agent's rules come first, then each agent's exceptions. What each rule does is in [Agent settings](../policy.md).

## Synopsis

```sh
keypaste agents [ls] [--every] [--json]
keypaste agents set <agent> --run on|off
keypaste agents set <agent> <value>=ask|block|every
keypaste agents set --every --run on|off
keypaste agents forget <agent> <key>
keypaste agents rm <agent>
```

Every verb also takes `--vault <path>`, and `set`, `forget` and `rm` take `--approver <name>`, the process holding the vault to reach, or `KEYPASTE_APPROVER`. `<agent>` is the agent's name as the list shows it, which `setup` and the app's Connect give each AI tool.

## Options

| Option | Verbs | Effect |
|---|---|---|
| `--every` | `ls` | Only Every agent's rules. |
| `--every` | `set` | Changes Every agent's run instead of one agent's. |
| `--run on\|off` | `set` | Whether it may ask to run commands. Each run is still asked. |
| `<value>=<rule>` | `set` | The agent's own rule for one kind of value: `password`, `custom`, `variable`, `totp`, `notes` or `attachment`, set to `ask`, `block`, or `every` to follow Every agent. |
| `<key>` | `forget` | The key the list shows beside an Always allow or pick kept for the agent. |
| `--json` | `ls` | Machine-readable output. |

## Behaviour

- `ls` prints a VALUE / EVERY AGENT table ending with `run commands`, then each agent's run, its own, or Every agent's marked as followed, such as `off, as every agent`, then its own rules and kept answers with their keys. With `--json`, Every agent's run is a `{"kind":"run","rule":"on|off"}` row, and each agent row has `run`, what it follows, and `run_is_its_own`.
- A `set` that would give an agent more goes to the app holding the vault, which lists what loosens and asks you to confirm it with Deny focused: turning a run on, one agent's or Every agent's, or a rule made less strict than the one that decides it now, such as `notes=ask` over its own or Every agent's Block. A refusal changes nothing, and both answers are logged. A `set` that gives less or changes nothing is made at once.
- `rm` forgets the agent, its own rules and its kept answers; it then follows Every agent. When that would give it more, because one of its own rules is stricter than Every agent's, it has an Always block, or its run is off while Every agent's is on, the app lists what loosens and asks you first, as for a `set` that loosens. A removal that loosens nothing is made at once.
- A terminal proves no person agreed, so neither `set` nor `forget` ever makes an Allow. Make an Allow, remove an Always block, or set Every agent's rule for a kind of value in the app's Agents › Every agent.
- With nothing holding the vault, turning run on, or any change that loosens, is refused. A change that gives less is written unsealed, so every agent gets the defaults, every value asked and no runs, until the rules are set again where the vault is unlocked.
- Each change made is a `rules-changed` line in the [audit log](../audit-log.md), or a `prompt` line once you allowed it in the app; one refused is logged saying why.

`keypaste clients`, its name before 1.0.1, runs nothing: it exits 1 and says `keypaste clients is now keypaste agents`.

## Examples

```sh
keypaste agents
keypaste agents set claude-code notes=block
keypaste agents set claude-code --run on
keypaste agents forget claude-code 54380d03ad11
keypaste agents rm claude-code
```
