# keypaste run

`keypaste run <project> -- <command>` starts a command with a project's variables from your vault. keypaste reads the variables, closes the vault, then starts the command with them laid over your own environment. It writes no `.env` file, and once the command starts, its exit code is keypaste's.

[Use your vault's env in a project](../replace-dotenv.md) and [Run in CI](../run-in-ci.md) walk through it.

## Synopsis

```sh
keypaste run [<project>] [options] -- <command> [args...]
```

```sh
keypaste run dev -- npm start
keypaste run --stage staging acme-api -- ./deploy.sh
```

`<project>` names a project in the vault: the items tagged `env:<project>`, or `env:<project>:<stage>` for one stage, whose custom fields, and attachments named like a variable, are the variables. With none, keypaste uses the nearest sealed `.env.keypaste` at or above this folder, up to the repository's root or your home folder ([Which file a folder uses](../references.md#which-file-a-folder-uses)): its project's whole stage, `dev` unless you choose another, with the file's own lines. With no terminal attached and no app to ask, as in a CI job, keypaste doesn't assume `dev`: unless `keypaste stage` chose one, name it with `--stage`, or nothing starts. A folder with no such file names no project, so name one; a `.env.keypaste` without a project line, as 1.0.0 wrote, is refused and nothing starts: `keypaste project use <project>` seals it. A folder linked only in 1.0.0's `projects.json`, which keypaste no longer reads, names no project either.

## A folder's `.env.keypaste`

- **The seal comes first.** A file whose seal fails or is missing is never used as it is, and nothing starts; while the app has the vault unlocked, the run shows the file there with Seal again, and otherwise `keypaste project use` in its folder seals it, after you read it. A file keypaste can't read the same way every time, such as one with two project lines, is refused before anything else.
- **Then the folder.** The first run in a folder on this computer asks whether that folder uses that project. While the app has the vault unlocked, the app asks, Allow this folder; otherwise this terminal shows that `~/code/myapp` uses project myapp and asks `Allow this folder? [y/N]`, after the master password, and without a terminal nothing starts. A copied or moved folder asks again.
- **Then its literals** are listed, as `keypaste run: literal NAME=value`, before anything is released, and the run goes on as every run does.
- While the app has the vault unlocked, the run sends the folder and the file's bytes, at most 32 KiB, to the app, which checks the seal and resolves from those same bytes.

The desktop app starts no program itself; this command does, in your terminal. To load a stage into the terminal itself, use [keypaste hook](hook.md).

## A value the stage doesn't have

When the folder's file, or a file you name with `--env-file`, names a variable the chosen stage lacks, keypaste asks for it, at most three per run. If you don't give it, the command starts without it and the terminal says so, such as `warning: prod lacks STRIPE_KEY, so npm starts without it`.

- While the app has the vault unlocked, the app asks in its value prompt, the command in a box: **Use once** puts the value into this one command and keeps nothing; **Save as a field…** and **Link to a project variable…** keep it in the vault. A stage another stage's value could fill is offered it first, never a protected stage and never from one. When every missing value was typed with Use once and the stage holds nothing else the command names, the value prompt, which showed the command, is the run's only question; otherwise the run is then asked as every run is. A name you deny is refused for every `keypaste run`, whatever its command or folder, until the vault locks or you choose Let it ask again in Activity, and a refusal holds the next question back for a minute.
- With no app, this terminal asks, after the master password:

  ```
  ┌ npm run seed needs STRIPE_KEY, which myapp · dev doesn't have
  └ What you type isn't shown or kept in shell history.
  › STRIPE_KEY (hidden):
  › Use once, save as a field, or link? [U/s/l] s
    1 new item STRIPE_KEY
    2 Stripe (test) · Personal › Dev
  › Save in [1]: 2
    ✓ saved STRIPE_KEY · Personal/Dev/Stripe (test) · myapp dev · kp://myapp/STRIPE_KEY?id=q81mzt
  ```

  Return uses it once. The value is read without echo and never printed. With its standard input not a terminal, keypaste asks nothing and the command starts without the value. A run with the vault opened here writes no audit line, as it never has.

## Options

| Option | Effect |
|---|---|
| `--vault <path>` | Which vault to use. Or set `KEYPASTE_VAULT`. |
| `-s <stage>`, `--stage <stage>` | The stage. By default, the stage chosen in that terminal with `keypaste stage`, else `dev`; with no terminal attached and no app to ask, a sealed folder or a stage-free reference needs one named. `-p` and `--profile`, its 1.0.0 names, still work through 1.x with a one-line notice. |
| `--project <name>` | The project, even one whose name starts with `-`. |
| `--env-file <file>` | Run with the file you name instead of a project: a `.env.keypaste` with a project line, sealed or not, read through the vault opened here, or a file of `kp://` references. Its literals are listed before the vault opens. A variable the vault lacks is named and the command starts without it; any other reference that doesn't resolve starts nothing. A stage-free reference such as `kp://acme-api/DATABASE_URL` takes the stage `--stage` names, else the stage chosen in that terminal with `keypaste stage`; with none, nothing starts ([kp:// references](../references.md)). |
| `--keyfile <path>` | The vault's key file. Or set `KEYPASTE_KEYFILE`. |
| `--session` | Only ask the desktop app, and never open the vault here. |
| `--no-session` | Open the vault here with its master password, even while the app has it open. |
| `--approver <name>` | Which pipe to ask the app on, when it is not the one keypaste derives for the vault. |

## The `--`

The `--` is required. Without it, `keypaste run dev npm start` cannot be told apart from a project called `npm`. Only the first `--` is keypaste's: everything after it belongs to the command, in every shell, PowerShell included, and including flags keypaste also understands, so `keypaste run dev -- mytool --vault x` gives `mytool` its own `--vault`.

## Where the values come from

With keypaste closed, `run` in a terminal opens the keypaste app installed with it and waits on its unlock, as below. Where no app opens, `keypaste run` asks for the master password, reads the variables and closes the vault before the command starts, so a long-running server does not keep the vault unlocked. No app opens for a `keypaste` installed on its own, for piped input or for `--no-session`. With its standard input piped and no app that has the vault, it reads exactly one line there as the master password and leaves the rest to the command; when nothing comes for 3 seconds, it says what it waits for.

While the desktop app has the vault unlocked, `keypaste run` from a terminal asks the app instead, and you type no password. The prompt names the project, the variable names, the command and the directory, never a value, and the run is logged. A refusal starts nothing. Piped input changes nothing here, so a run under `concurrently` or in a script asks the app too, and the input is left for the command.

You are asked once. **Allow** also lets later runs start without asking, for that project and stage, in that folder, from the same app, such as Terminal or VS Code. **Only this time** answers for one run. The Allow holds across locks and restarts until you remove it in Settings › This vault › Your own runs, where **Ask before every run** turns it off for all of them. A yes to `dev` is never a yes to `prod`. These are always asked, with **Allow once** as the only allow:

- a run started by an AI tool keypaste knows, or in a terminal such a tool opened
- a run over SSH, or any other whose app the system doesn't name
- a run by a `keypaste` of another version than the app's
- a run with `--env-file`
- a folder whose `.env.keypaste` changed, until you seal it again

An AI tool that types into your own terminal looks like you ([THREATS](../../THREATS.md#t-30--a-run-asks-the-session-for-a-whole-stages-values)). Ask before every run is for that.

While the keypaste app has the vault locked, or once `run` has opened it, `run` from a terminal waits up to 45 seconds for you to unlock it there, with or without `--session`. It never asks for the master password then, and Ctrl+C stops the wait. If the app doesn't open within 45 seconds, or is open and can't be reached, the run is refused and names `--no-session`, which still opens the vault in the terminal.

## What the command receives

The command inherits your environment with the stage's variables laid over it, without what [keypaste hook](hook.md) loaded into the terminal: a run of `prod` gets no value of `dev`, and a value the hook replaced comes back as it was. It also inherits keypaste's standard input, output and error, so terminal prompts and output work as usual.

A Checkbox variable arrives as `true` or `false`, a Date as `yyyy-MM-dd` and a one-time code as its current code. A File variable, an attachment named like a variable such as `SSH_KEY`, arrives as a path to its content, which keypaste serves from memory while the command runs, an in-memory file on Linux and a pipe on macOS and Windows, gone when the command ends. A tool that seeks in its file, needs its size or maps it can't read a pipe; save the attachment with `keypaste get <item> --attachment <name> -o <file>` for it.

A variable named `PATH` is passed to the command, but the command itself is still found through your own `PATH`, and keypaste warns. An invalid variable name, or two names that differ only in case, stops the run before anything starts, and the error lists every such name.

A value goes to the command exactly as it is in the vault, `${NAME}` included. Two kinds of program set their own over keypaste's:

- **`dotnet run`** takes the variables in `Properties/launchSettings.json` over the environment. keypaste names each one it can see there that your stage also has; `dotnet run --no-launch-profile` uses keypaste's.
- **python-dotenv** with `load_dotenv(override=True)`, and dotenv with `override: true`, take the `.env` file's over the environment. keypaste can't see that in your code; remove the option or the `.env`.

### `.cmd` and `.bat` files on Windows

`npm`, `npx`, `pnpm` and `yarn` are `.cmd` files, and `keypaste run -- npm start` runs them. Windows has `cmd.exe` read such a file's arguments, where `&` or `%NAME%` inside one would become a command or another value. So for a tool npm installed, such as one in `node_modules\.bin`, keypaste starts the program behind the file directly, and every argument arrives as you typed it. For any other `.cmd` or `.bat` file, `npm.cmd` and `npx.cmd` themselves included, it refuses an argument holding `"`, `&`, `|`, `<`, `>`, `^`, `%`, `!`, `(`, `)` or a line break, or ending in `\`, names it, and starts nothing.

keypaste writes no file holding the values; CI checks that a run leaves the temporary folders empty. The values are in the command's environment, so the command, its child processes, crash reporters and logs can read, print or write them, and anything running as you can inspect a process's environment. Locking the vault does not take them back.

## Exit codes

| Code | Meaning |
|---|---|
| The command's own | The command started; its exit code is passed through |
| 127 | No such command |
| 126 | The command is not executable |
| 1 | Usage error, such as a missing `--` or no command after it |
| 2 | Internal or environment error, such as an invalid variable name |
| 3 | The vault, or the project in it, was not found |
| 4 | Wrong master password |
| 8 | You said no, in the keypaste app's prompt or to Allow this folder, so nothing was started |

keypaste's own failures print a line beginning `keypaste run:`.

## Signals

Ctrl+C, `docker stop` and `timeout` reach the command, and keypaste waits for it to exit and returns its status. On Linux and macOS, when keypaste's standard input is a terminal, the terminal already sends Ctrl+C to the command, so keypaste does not send it a second time. When standard input is not a terminal, as in CI, under systemd or as a container's first process, keypaste forwards SIGINT, SIGQUIT and SIGHUP itself. It always forwards SIGTERM. It never escalates to a hard kill, so a command that ignores termination keeps keypaste waiting. On Windows, closing the console can end keypaste while the command keeps running.

## Read more

- [keypaste project](project.md): importing a `.env` and sealing a folder's `.env.keypaste`
- [Run in CI](../run-in-ci.md): `--token` and `--bundle` were removed in 1.0.1
- [kp:// references](../references.md)
- [How approvals work](../developers/how-approvals-work.md), for the prompt a run shows
