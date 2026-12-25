# keypaste agents

Lists the rules agents follow on this computer, and changes them. Every agent's rules come first, then each agent's exceptions. What each rule does is in [Agents' rules](../policy.md).

## Synopsis

```sh
keypaste agents [ls] [--every] [--json]
keypaste agents set <agent> --run on|off
keypaste agents set <agent> <type>=ask|block|every
keypaste agents set --every --run on|off
keypaste agents forget <agent> <key>
keypaste agents rm <agent>
keypaste agents start-over
```

Every verb also takes `--vault <path>`, and `set`, `forget`, `rm` and `start-over` take `--approver <name>`, the pipe to reach the app on, or `KEYPASTE_APPROVER`. `<agent>` is the agent's name as the list shows it, which `setup` and the app's Connect give each AI tool.

## Options

| Option | Verbs | Effect |
|---|---|---|
| `--every` | `ls` | Only Every agent's rules. |
| `--every` | `set` | Changes Every agent's run instead of one agent's. |
| `--run on\|off` | `set` | Whether it may ask to run commands. Each run is still asked. |
| `<type>=<rule>` | `set` | The agent's own rule for one field type: `text`, `url`, `email`, `date`, `checkbox`, `secret`, `note`, `file`, `certificate`, `otp` (a one-time code's current code), `setup-key` (its setup key), `private-key` or `passkey`, set to `ask`, `block`, or `every` to remove it so a broader rule or the type's default decides. |
| `<key>` | `forget` | The key the list shows beside an Always allow or pick kept for the agent. |
| `--json` | `ls` | Machine-readable output. |

## Behaviour

- `ls` prints a TYPE / EVERY AGENT / GIVES table, what decides each type for every agent and what a release of it gives, such as `otp  ask  current code only`, ending with `run commands`; then each rule set, by type, agent, project and vault; then each agent's run, its own, or Every agent's marked as followed, such as `off, as every agent`, then each Always allow, Always block and pick kept, with its key. With `--json`, each type is a `{"kind":"type","type":…,"rule":…,"release":"value|current-code|never"}` row, each rule a `{"kind":"rule","type":…,"agent":…,"project":…,"this_vault":…,"rule":…}` row, Every agent's run a `{"kind":"run","rule":"on|off"}` row, and each agent row has `run`, what it follows, and `run_is_its_own`.
- A `set` that would give an agent more goes to the app holding the vault, which lists what loosens and asks you to confirm it with Deny focused: turning a run on, one agent's or Every agent's, or a rule made less strict than the one that decides it now, such as `note=ask` over its own or Every agent's Block. A refusal changes nothing, and both answers are logged. A `set` that gives less or changes nothing is made at once.
- `rm` forgets the agent, its own rules and its kept Always allows, Always blocks and picks; it then follows Every agent. When that would give it more, because one of its own rules is stricter than Every agent's, it has an Always block, or its run is off while Every agent's is on, the app lists what loosens and asks you first, as for a `set` that loosens. A removal that loosens nothing is made at once.
- A terminal proves no person agreed, so neither `set` nor `forget` ever makes an Allow, nor lets a setup key, a Private key or a Passkey leave. Make an Allow, remove an Always block, or set Every agent's rule for a type in the app's Agents › Every agent, which names what it allows.
- With the vault open in no app, turning run on, or any change that loosens, is refused. So is any change to rules the app has sealed. A change that gives less, where there are none yet, is written unsealed, so keypaste asks about every value and no agent runs commands, until you run `start-over` with the vault unlocked in the app. When the app is open and can't be reached, nothing is changed, and the command says so and exits 2.
- While keypaste [isn't using the rules](../policy.md#where-they-are-kept), every change to them is refused with the reason. `start-over` begins new ones: the app asks you first, nothing allowed before holds, and the old file is kept. In a vault you moved or copied, and in an older copy of one, what its earlier rules block stays blocked. Rules in use are never started over.
- Each change made is a `rules-changed` line in the [audit log](../audit-log.md), or a `prompt` line once you allowed it in the app; one refused is logged saying why.

`keypaste clients`, its name before 1.0.1, runs nothing: it exits 1 and says `keypaste clients is now keypaste agents`.

## Examples

```sh
keypaste agents
keypaste agents set claude-code note=block
keypaste agents set claude-code --run on
keypaste agents forget claude-code 54380d03ad11
keypaste agents rm claude-code
```
