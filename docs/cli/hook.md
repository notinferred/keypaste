# keypaste hook

`keypaste hook` puts a project's variables into your terminal when you `cd` into its folder, and takes them out when you leave or keypaste locks. It is keypaste's answer to direnv, with the values coming from your vault instead of a file.

## Install

Print the line for your shell and add it to the file it names. keypaste never edits that file.

```sh
keypaste hook zsh
```

| Shell | Line | File |
| --- | --- | --- |
| zsh | `eval "$(keypaste hook init zsh)"` | `~/.zshrc` |
| bash, Git Bash too | `eval "$(keypaste hook init bash)"` | `~/.bashrc` |
| fish | `keypaste hook init fish \| source` | `~/.config/fish/config.fish` |
| PowerShell 5.1 and 7 | `keypaste hook init pwsh \| Out-String \| Invoke-Expression` | `$PROFILE` |

Open a new terminal. The line runs `keypaste hook init`, which prints the hook with the absolute path of that `keypaste` in it, so a later change to `PATH` can't swap what the hook runs. cmd.exe has no hook. To remove the hook, delete the line.

## Choose folders

In the project's allowed folders, **Load automatically in the terminal** controls just that folder on this computer. New links made in **Use it in your code** start with it off. Earlier links keep working. With it off you can still run one command with `keypaste run -- <command>`. The usual checks and approvals apply.

Turning it off unloads the stage at the next prompt. Programs already running keep their environment. The hook still contacts the app to check this setting, so it can open a locked app. After turning it on, leave and re-enter the folder or choose a stage to try a previously refused load again. Each terminal still needs permission.

## What happens

The hook runs at each prompt, and acts only while the app has the vault unlocked. It acts in a folder with a sealed `.env.keypaste` at or above it, up to the repository's root or your home folder ([Which file a folder uses](../references.md#which-file-a-folder-uses)). `keypaste project use <project>` in a folder writes its sealed file. A `.env.keypaste` without a project line loads nothing, and says to run `keypaste project use <project>` there.

The hook never reads the lines of a folder's `.env.keypaste`. It sends the folder and the file's bytes, at most 32 KiB, to the app, which checks the seal, asks Allow this folder the first time this computer sees the folder, and shows a changed or unsealed file with Seal again before anything loads. A file that is too large, or that keypaste can't read the same way every time, loads nothing, said once. The terminal keeps a digest of the file, so a file that changes after its stage loaded unloads and asks again: Allow in this terminal covers only the file's text it was given, so a changed literal value is asked about even with the same names.

- **Entering an enabled folder or a folder inside it** loads its project's `dev` stage, unless you chose another with `keypaste stage`. The first time in each terminal, keypaste asks you in its window: Deny, or Allow in this terminal. While it waits, the terminal shows `if asked, allow in the keypaste window, Ctrl+C to skip`, for up to 45 seconds.
- **A value you change in the vault** reaches the terminal at its next prompt or command, without asking again. A variable that is new to the stage is asked about.
- **After you allow,** that terminal reloads the stage without asking each time it comes back to the folder, until the vault providing the variables locks. Opening it again requires fresh terminal approval, even if another vault stayed open.
- **Deny, Ctrl+C or no answer** loads nothing, and that terminal doesn't ask again until it leaves the folder.
- **Another question open in keypaste,** or a refusal of the same load a moment ago, loads nothing yet, and the terminal asks again at a later prompt.
- **A vault that differs from its file,** because another program saved it and keypaste has not reloaded it, or because a change is not saved yet, loads nothing yet. The terminal says so once, and loads at the first prompt after that has passed.
- **Leaving the folder** unloads the variables and puts back any value a name had before.
- **Locking keypaste,** or quitting it, unloads them at the terminal's next prompt, or before the next command you type. A command that starts there without its values is told so first, such as `keypaste is locked or not running, so npm starts without acme-api's values`. Commands that only look around, such as `ls` and `git`, are not. Entering a project folder while the vault is locked puts a row on its unlock screen, without holding your prompt. With keypaste closed, entering the folder opens the keypaste installed with the hook, once, and the next prompt puts the row up. The first prompt after you unlock checks whether this folder can load.
- **A protected stage** such as `prod` never loads into a terminal. Use `keypaste run --stage prod -- <command>` for one command, which gets nothing this terminal's stage loaded.
- **A File variable,** an attachment named like a variable, never loads into a terminal. Use `keypaste run` for a command that needs it.

- **A variable the folder's file names and the stage lacks** opens keypaste's value prompt, which names the folder the terminal is entering. **Use in this terminal** loads the value into this terminal until it leaves the folder; Save as a field… and Link to a project variable… keep it in the vault. Deny loads nothing and is not asked again for that terminal until keypaste locks. The terminal waits for these answers too, up to a few minutes in all.

Every load is recorded in the audit log, as `prompt` when you were asked and `shell-grant` when it reloaded under your allow. The hook itself never opens the vault or asks for the master password.

## Switch the stage

```sh
keypaste stage staging
```

This asks for that stage in an enabled folder and unloads the stage loaded before. In a folder with automatic loading off it only sets your terminal's choice. The choice is this terminal's alone: it holds as the terminal moves between folders, and you can make it outside a project's folder, where it loads once you enter one. Other terminals keep loading `dev`. A `keypaste run` typed in that terminal uses the chosen stage, for the project and for a stage-free reference such as `kp://acme-api/DATABASE_URL` ([kp:// references](../references.md)).

## AI agents' tools

Just before you start `claude`, `codex`, `cursor-agent` or `aider` from a terminal with variables loaded, zsh, bash and fish stop exporting them, so the tool doesn't inherit them, and export them again at the next prompt. To change the list, set `KEYPASTE_HOOK_STRIP` before the hook's line, such as `KEYPASTE_HOOK_STRIP='claude codex my-agent'`. Set it to empty to turn this off.

It reads the command as you typed it, so a tool started any other way, through a script, `npx`, an alias of a different name or another program, still inherits the values. bash keeps an existing `DEBUG` trap, and then nothing is stripped or checked before a command. PowerShell never strips.

The hook loads nothing into a terminal an AI agent runs: it refuses when a variable an AI tool sets, such as `CLAUDECODE` or `CODEX_SANDBOX`, is there, or when the terminal isn't interactive.

## Names it never loads

A variable that changes how the shell runs or finds programs is never loaded, and the terminal names it: `PATH`, `PROMPT_COMMAND`, `PS0` to `PS4`, `PROMPT`, `RPROMPT`, `IFS`, `BASH_ENV`, `ENV`, `ZDOTDIR`, `HOME`, `SHELL`, `NODE_OPTIONS`, `PSModulePath`, and every name starting `LD_`, `DYLD_`, `fish_` or `KEYPASTE_`, in any case. `keypaste run` passes such a name to one command. A value holding a NUL character isn't loaded either.

## Where the values go

The values go only into the shell's memory. The hook writes no file and uses no here-document, which some shells write to a temporary file. It turns tracing off while it runs, so `set -x` shows no value, and nothing it does enters your history. PowerShell reads keypaste's answer as data and sets each variable with `[Environment]::SetEnvironmentVariable`; nothing in a value is run.

## Limits

- Everything the terminal starts inherits the values, as it would from a `.env` loaded by direnv. A program started from the terminal keeps them after you leave or lock.
- A shell started inside a loaded terminal inherits the values and doesn't unload them.
- Any program running as you can read a process's environment or type into your terminal ([THREATS](../../THREATS.md#t-65--a-terminal-allowed-to-load-a-stage-keeps-loading-it)).
- The hook follows the vault `keypaste` uses, from `KEYPASTE_VAULT` or `keypaste use`, and the folder with links resolved, so a folder reached through a link, such as macOS's `/tmp`, matches either way.
- A terminal left idle keeps its values after a lock until its next prompt or command. bash with a `DEBUG` trap of its own, and PowerShell without PSReadLine, check only at the prompt.
- The hook runs `keypaste` at each prompt, and before each command in a project folder, which takes a few milliseconds.
