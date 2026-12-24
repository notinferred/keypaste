using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using Keypaste.Cli.Prompting;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;
using Keypaste.Core.Shell;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste hook &lt;shell&gt;</c> prints the line that installs the shell hook, <c>hook init</c> prints the hook, and
/// <c>hook export</c> is what the hook runs at each prompt: it loads the project the nearest sealed <c>.env.keypaste</c> names, in
/// the stage <c>keypaste stage</c> chose in this terminal or dev, through the app, and unloads it when the shell leaves or keypaste locks.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here opens the vault or reads a password: a stage loads only as the process holding the vault unlocked
/// releases it, under the grant the person gives that one shell, and with nothing holding it unlocked the hook loads
/// nothing and unloads what it loaded. Nothing is written to disk; the values go only to the shell, on standard output,
/// which the shell reads into its own memory.
/// </para>
/// <para>
/// It answers only an interactive terminal, with a terminal on standard input and standard error, and refuses one an AI
/// agent's markers say it runs: those are the person's, and an agent asks for values through its own bridge.
/// </para>
/// </remarks>
internal static class HookCommand
{
    // Commands of a shell or that only look at files, which need no project values, so nobody is asked or warned before one.
    private static readonly HashSet<string> _needNoValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "pushd", "popd", "ls", "ll", "la", "dir", "tree", "pwd", "echo", "printf", "cat", "bat", "less", "more", "head", "tail", "wc", "grep", "rg",
        "find", "fd", "which", "where", "type", "man", "help", "history", "clear", "cls", "exit", "logout", "alias", "unalias", "export", "set", "unset",
        "source", ".", "bg", "fg", "jobs", "kill", "sleep", "touch", "mkdir", "rmdir", "rm", "cp", "mv", "ln", "chmod", "chown", "du", "df", "ps", "date",
        "git", "gh", "code", "cursor", "vi", "vim", "nvim", "nano", "emacs", "open", "start", "ssh", "keypaste",
        "Get-ChildItem", "Get-Content", "Set-Location", "Get-Location", "Get-History", "Get-Command", "Get-Help", "Get-Process", "Clear-Host",
        "Copy-Item", "Move-Item", "Remove-Item", "New-Item", "Write-Host", "Write-Output",
    };

    /// <summary>How long a load waits for the person's answers: the load's own prompt, and for each missing variable another stage's offer and the value prompt.</summary>
    private static readonly TimeSpan _answerBound = TimeSpan.FromSeconds((Core.Approval.ApprovalLimits.MaximumWindowSeconds * ((2 * Core.Ownership.SessionValues.MaximumAskedPerRequest) + 1)) + 15);

    private const string _outOfReach = $"{ApproverEndpoint.OutOfReach}; `keypaste doctor` says what to do";

    /// <summary>How long reaching the approver and asking whether a grant stands may take.</summary>
    private static readonly TimeSpan _checkBound = TimeSpan.FromSeconds(5);

    private static readonly Argument<string> _shell = Syntax.Operand("shell", "zsh, bash, fish or pwsh");
    private static readonly Option<string> _shellPid = Syntax.Value("--shell-pid", "pid", "the shell's process id, its $$");
    private static readonly Option<string> _state = Syntax.Value("--state", "state", "what the hook last did, as the shell keeps it");
    private static readonly Option<string> _stage = Syntax.Value("--stage", "stage", "load this stage in this terminal in place of dev");
    private static readonly Option<string> _before = Syntax.Value("--before", "command", "the command about to start, whose values are checked first");
    private static readonly Argument<string> _stageName = Syntax.Operand("stage", "the stage, such as staging");

    internal static CliVerb Command { get; } = new(
        "hook",
        "load a folder's project values into your terminal\n\n"
            + "prints the line to add to your shell's startup file. keypaste never edits it. with automatic loading on for a folder, "
            + "entering it loads the dev stage of the project its sealed .env.keypaste names, or the stage `keypaste stage` picked, "
            + "while the keypaste app has the vault unlocked. the first time, it asks you there. that terminal keeps its answer until the vault locks. "
            + "a value changed in the vault reaches that terminal at its next command. "
            + "leaving the folder, turning off automatic loading or locking unloads it and puts back any earlier values, and a command started "
            + "there while keypaste is locked is told what it starts without. a protected stage such as prod never "
            + "loads on its own. shells: zsh, bash (Git Bash too), fish and pwsh (PowerShell 5.1 and 7).",
        PrintLine)
    {
        _shell,
        new CliVerb("init", "print the hook itself, which the startup file's line runs", PrintHook) { _shell },
        new CliVerb("export", "what the hook runs at each prompt; prints what the shell applies", Export)
        {
            _shell, _shellPid, _state, _stage, _before, CliOptions.Vault,
        },
    };

    internal static CliVerb Stage { get; } = new(
        "stage",
        "switch the stage loaded in this terminal\n\n"
            + "this terminal then loads the stage named in place of dev, in the project folder it is in and the ones it enters, "
            + "asking as entering a folder asks; a protected stage such as prod never loads into a terminal. `keypaste run` in this "
            + "terminal takes this stage too. it needs keypaste's shell "
            + "hook, which `keypaste hook <shell>` installs.",
        SwitchStage)
    {
        _stageName,
    };

    private static int PrintLine(ParseResult line, CliContext context)
    {
        if (!TryShell(line, "keypaste hook", context, out var shell))
        {
            return ExitCode.UsageError;
        }

        context.Stdout.WriteLine(ShellScripts.InstallLine(shell));
        context.Stderr.WriteLine(Muted(context, $"add this line to {ShellScripts.RcFile(shell)}; keypaste never edits it"));
        return ExitCode.Success;
    }

    private static int PrintHook(ParseResult line, CliContext context)
    {
        if (!TryShell(line, "keypaste hook init", context, out var shell))
        {
            return ExitCode.UsageError;
        }

        if (context.ProcessPath is not { } path || !Path.IsPathFullyQualified(path))
        {
            context.Refuse("keypaste hook init: cannot tell where this keypaste is, so the hook could not name it");
            return ExitCode.InternalError;
        }

        context.Stdout.Write(ShellScripts.Hook(shell, path));
        return ExitCode.Success;
    }

    /// <summary>
    /// Reached without the hook, or in PowerShell, where the hook reads <c>keypaste stage</c> from the typed line and this then has nothing
    /// left to do. Elsewhere the hook's own <c>keypaste</c> function answers <c>stage</c>.
    /// </summary>
    private static int SwitchStage(ParseResult line, CliContext context)
    {
        if (!EnvProfileNames.IsValid(line.GetValue(_stageName)!, out var error))
        {
            context.Refuse($"keypaste stage: {error}");
            return ExitCode.UsageError;
        }

        if (HookState.Parse(context.Environment.Get(HookState.EnvironmentVariable)) is { Shell: { } hooked } state
            && hooked.StartsWith(ShellKind.PowerShell.Wire(), StringComparison.Ordinal))
        {
            if (!string.Equals(state.Chosen, line.GetValue(_stageName), StringComparison.Ordinal))
            {
                context.Stderr.WriteLine(Muted(context, $"keypaste: this terminal uses {line.GetValue(_stageName)} from its next prompt"));
            }

            return ExitCode.Success;
        }

        context.Refuse(
            "keypaste stage: this terminal doesn't run keypaste's shell hook, which loads a stage; "
            + $"`keypaste hook zsh` (or bash, fish, pwsh) prints the line that adds it, and `keypaste run --stage <stage>` runs one command with a stage");
        return ExitCode.UsageError;
    }

    private static int Export(ParseResult line, CliContext context)
    {
        if (!TryShell(line, "keypaste hook export", context, out var shell))
        {
            return ExitCode.UsageError;
        }

        if (!int.TryParse(line.GetValue(_shellPid), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 1)
        {
            context.Refuse("keypaste hook export: --shell-pid takes the shell's process id");
            return ExitCode.UsageError;
        }

        var chosen = line.GetValue(_stage);

        if (chosen is not null && !EnvProfileNames.IsValid(chosen, out var stageError))
        {
            context.Refuse($"keypaste stage: {stageError}");
            return ExitCode.UsageError;
        }

        var turn = new HookTurn(shell, HookState.Parse(line.GetValue(_state)), $"{shell.Wire()}:{pid.ToString(CultureInfo.InvariantCulture)}", context.Environment);
        var before = line.GetValue(_before);
        turn.Before = before is not null && !_needNoValues.Contains(before) ? before : null;

        // Refusing unloads: it never releases anything, and leaves no value in a shell the hook will not answer.
        if (!context.Prompt.IsInteractive || !context.StderrIsTerminal)
        {
            return turn.Refuse(context, "keypaste hook: loads only into an interactive terminal; `keypaste run` runs one command with a stage");
        }

        if (AgentTools.MarkerIn(context.Environment.Get) is { } marker)
        {
            return turn.Refuse(context, $"keypaste hook: this terminal belongs to an AI agent ({marker} is set), so nothing loads here");
        }

        var target = TargetOf(line, context, out var unusable);

        if (unusable is not null)
        {
            return turn.Refuse(context, $"keypaste hook: {unusable}, so nothing loads here");
        }

        if (turn.State.Folder is not null && (target is null || !Belongs(turn.State, target)))
        {
            turn.Leave();
        }

        if (target is null)
        {
            // The terminal keeps the stage for the project folders it enters later.
            if (chosen is not null)
            {
                turn.State = turn.State with { Chosen = chosen };
                context.Stderr.WriteLine(Muted(context, $"keypaste: this terminal uses {chosen} in the project folders it enters"));
            }

            return turn.Emit(context);
        }

        var folder = target.Folder;

        if (turn.State.Folder is null)
        {
            turn.State = HookState.Empty with { Shell = turn.State.Shell, Folder = folder, Vault = target.Vault, Project = target.Project, Chosen = turn.State.Chosen };
        }

        // A sealed file that changed since its names loaded is asked about again, its denial included.
        if (!string.Equals(turn.State.File, target.Digest, StringComparison.Ordinal) && (turn.State.Loaded.Count > 0 || turn.State.Declined || turn.State.Held is not null))
        {
            turn.Unload();
            turn.State = turn.State with { Declined = false, Noted = false, File = null, Held = null };
        }

        if (chosen is not null)
        {
            turn.State = turn.State with { Chosen = chosen, Declined = false, Noted = false, Held = null };
        }

        var stage = turn.State.Chosen ?? EnvProfileNames.Default;

        if (turn.State.Loaded.Count > 0 && !string.Equals(turn.State.Stage, stage, StringComparison.Ordinal))
        {
            turn.Unload();
        }

        // The approver refuses these too; refusing here first asks nothing and says why once.
        if (EnvProfileNames.IsProtected(stage))
        {
            if (!turn.State.Noted || chosen is not null)
            {
                context.Stderr.WriteLine(Muted(
                    context, $"keypaste: {stage} is protected and never loads into a terminal; `keypaste run -s {stage} -- <command>` runs one command with it"));
            }

            turn.State = turn.State with { Noted = true, Stage = stage };
            return turn.Emit(context);
        }

        // A command that needs nothing asks for nothing; only what is loaded is still checked.
        if (before is not null && turn.Before is null && turn.State.Loaded.Count == 0)
        {
            return turn.Emit(context);
        }

        if (turn.State.Declined && string.Equals(turn.State.Stage, stage, StringComparison.Ordinal))
        {
            return turn.Emit(context);
        }

        var request = new ShellLoadRequest(target.Project, stage, folder, shell, pid)
        {
            Vault = target.Vault,
            ShellStart = ShellProcesses.StartOf(pid),
            Folder = folder,
            SealedFile = target.Sealed,
        };

        try
        {
            AskAsync(request, target, turn, context).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Fails closed: a pipe that cannot be reached is no grant, and what was loaded unloads.
            Unavailable(turn, _outOfReach, context);
        }

        return turn.Emit(context);
    }

    /// <summary>Asks the process holding the vault whether the shell's grant stands, or for the stage, and records what came of it in <paramref name="turn"/>.</summary>
    private static async Task AskAsync(ShellLoadRequest request, HookTarget target, HookTurn turn, CliContext context)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        string pipe;

        try
        {
            pipe = ApproverEndpoint.Resolve(null, context.Environment.Get(ApproverEndpoint.EnvironmentVariable), VaultIdentity.Of(home, request.Vault))!;
        }
        catch (ArgumentException ex)
        {
            context.Stderr.WriteLine($"keypaste hook: {ApproverEndpoint.EnvironmentVariable}: {ex.Message}");
            turn.Unload();
            return;
        }

        using var reach = new CancellationTokenSource(_checkBound);
        var attachment = await SessionPipe.AttachAsync(pipe, request.Vault, context, reach.Token);

        var outOfReach = attachment.OutOfReach;

        // Nothing loaded yet and not yet said: entering the folder puts a row on the locked app's unlock screen and returns at once, so the
        // prompt never waits; the first prompt after the unlock loads the stage.
        if (!outOfReach && attachment is { Client: null, Refusal: null } && turn.State.Loaded.Count == 0 && !turn.State.Noted
            && await LockedVault.TellAsync(request.Vault, $"load {target.Shown} ({request.Stage})", context, () => outOfReach = true, reach.Token))
        {
            Unavailable(turn, "keypaste is locked; unlock it in the keypaste app and the next prompt here loads it", context);
            return;
        }

        // With keypaste closed, entering the folder starts the app installed with this keypaste at its unlock, once, and returns at once.
        if (!outOfReach && attachment is { Client: null, Refusal: null } && turn.State.Loaded.Count == 0 && !turn.State.Noted
            && LockedVault.StartApp(request.Vault, context))
        {
            Unavailable(turn, "keypaste is opening; unlock it in the keypaste app and the next prompt here loads it", context);
            return;
        }

        await using var attached = attachment;

        if (attachment is not { Client: { } client, Session: { } session })
        {
            var chosen = context.Environment.Get(KeypasteHome.EnvironmentVariable);
            Unavailable(turn, attachment.Refusal is { } refusal ? Shown(refusal) : outOfReach ? _outOfReach
                : KeypasteHome.Using(chosen) is null ? "keypaste is locked or not running" : KeypasteHome.NoApp(chosen, "the vault unlocked"), context);
            return;
        }

        request = request with { Session = session };

        if (turn.State.Loaded.Count > 0)
        {
            var alive = await client.IsShellGrantAliveAsync(request, reach.Token);

            if (alive is { Alive: true, Changed: false } or { Alive: true, Held: true })
            {
                return;
            }

            if (alive is not { Alive: true })
            {
                var names = string.Join(", ", turn.State.Loaded);
                turn.Unload();
                turn.State = turn.State with { Noted = false };
                context.Stderr.WriteLine(Warned(context, $"keypaste: unloaded {names}: {(alive is { Reason.Length: > 0 } ? Shown(alive.Reason) : "this terminal's answer ended")}"));

                // The next prompt asks for them again; a command about to start asks first, so it does not start without them.
                if (turn.Before is null)
                {
                    return;
                }
            }
        }

        // What is loaded stays until its new values come, which the terminal's own answer covers.
        var reloads = turn.State.Loaded.Count > 0;

        // Asked first without a load, which would be refused, and recorded as refused, at every prompt.
        if (!reloads && turn.State.Held is { } stillHeld && await client.IsShellGrantAliveAsync(request, reach.Token) is { Held: true })
        {
            SayStartsWithout(turn, stillHeld, context);
            return;
        }

        var asking = $"keypaste: {Shown(target.Shown)} ({request.Stage}): if asked, allow in the keypaste window, Ctrl+C to skip";
        var saidAsking = 0;

        void SayAsking()
        {
            if (Interlocked.Exchange(ref saidAsking, 1) == 0)
            {
                context.Stderr.WriteLine(Muted(context, asking));
                context.Stderr.Flush();
            }
        }

        // A load that was put off, or that brings changed values, says this only once its card is up.
        if (turn.State.Held is null && !reloads)
        {
            SayAsking();
        }
        else
        {
            LinePlaces.Heard = _ => SayAsking();
        }

        using var answer = new CancellationTokenSource(_answerBound);
        EnvReply? reply;

        using (context.OnInterrupt(answer.Cancel))
        {
            try
            {
                reply = await client.LoadShellAsync(request, answer.Token);
            }
            catch (OperationCanceledException)
            {
                reply = null;
            }
        }

        // Put off, not refused: the terminal keeps what it has, and the next prompt tries again.
        if (reloads && (reply is null || IsPutOff(reply)))
        {
            return;
        }

        if (reloads)
        {
            turn.Unload();
        }

        var held = turn.State.Held;
        turn.State = turn.State with { Stage = request.Stage, Noted = false, File = target.Digest, Held = null };

        if (reply is null)
        {
            turn.State = turn.State with { Declined = true };
            context.Stderr.WriteLine(Muted(context, answer.IsCancellationRequested
                ? "keypaste: skipped; asks again when this terminal comes back to this folder"
                : "keypaste: no answer came; asks again when this terminal comes back to this folder"));
            return;
        }

        switch (reply.Set.Outcome)
        {
            // A sealed folder's project is the one the app verified its file names, so only the stage is held to the request.
            case EnvOutcome.Resolved when string.Equals(reply.Set.Profile, request.Stage, StringComparison.Ordinal):
                Load(reply.Set, turn, request.Stage, reloads, context);
                return;

            case EnvOutcome.Resolved:
                turn.State = turn.State with { Declined = true };
                context.Stderr.WriteLine($"keypaste hook: the keypaste process released another set than {Shown(target.Shown)} ({request.Stage}), so nothing loaded");
                return;

            // The prompt never waits: not for its turn in the line, for a reload of a vault another program saved, or for a change still to be saved.
            case var _ when IsPutOff(reply):
                // Asked again at a later prompt, said once.
                var putOff = Shown(reply.Reason.Length > 0 ? reply.Reason : reply.Set.Refusal);

                if (turn.Before is not null)
                {
                    SayStartsWithout(turn, putOff, context);
                }
                else if (!string.Equals(putOff, held, StringComparison.Ordinal))
                {
                    context.Stderr.WriteLine(Muted(context, $"keypaste: not loaded yet: {putOff}"));
                }

                turn.State = turn.State with { Held = putOff };
                return;

            case EnvOutcome.Declined:
                turn.State = turn.State with { Declined = true };
                context.Stderr.WriteLine(Muted(context, "keypaste: not loaded; denied until this terminal leaves this folder"));
                return;

            case EnvOutcome.Unauthorized:
                turn.State = turn.State with { Declined = true };
                context.Stderr.WriteLine($"keypaste hook: {Shown(target.Shown)} ({request.Stage}) not loaded: {Shown(reply.Reason)}");
                return;

            case EnvOutcome.Locked or EnvOutcome.NoSession:
                Unavailable(turn, "keypaste is locked", context);
                return;

            default:
                turn.State = turn.State with { Declined = true };
                var why = reply.Reason.Length > 0 ? reply.Reason : reply.Set.Refusal;
                context.Stderr.WriteLine($"keypaste hook: {Shown(target.Shown)} ({request.Stage}) not loaded: {Shown(why)}");
                return;
        }
    }

    /// <summary>Whether a load was put off to a later prompt: its turn in the line, a reload of a vault another program saved, or a change still to be saved.</summary>
    private static bool IsPutOff(EnvReply reply) =>
        reply.Set.Outcome is EnvOutcome.ChangedOnDisk or EnvOutcome.Unsaved
        || (reply.Set.Outcome == EnvOutcome.Declined && reply.Refusal is AuditMethod.Busy or AuditMethod.Cooldown);

    /// <summary>Says, where the person looks as they start a command, that it starts without the folder's values.</summary>
    private static void SayStartsWithout(HookTurn turn, string why, CliContext context)
    {
        if (turn.Before is { } command)
        {
            context.Stderr.WriteLine(Warned(context, $"keypaste: {Shown(why)}, so {Shown(command)} starts without {Shown(FolderName(turn.State))}'s values"));
        }
    }

    private static string FolderName(HookState state) => Path.GetFileName(state.Folder) is { Length: > 0 } name ? name : "this folder";

    private static void Load(EnvResolved released, HookTurn turn, string stage, bool reloads, CliContext context)
    {
        var project = released.Project;
        var loaded = ShellExport.Admit(released.Variables, out var refused);

        foreach (var refusal in refused)
        {
            context.Stderr.WriteLine($"keypaste hook: {Shown(refusal.Name)} not loaded: it {refusal.Why}; `keypaste run` can pass it to one command");
        }

        var changed = loaded.Where(variable => !string.Equals(context.Environment.Get(variable.Key), variable.Value, StringComparison.Ordinal)).Select(variable => variable.Key)
            .Concat(turn.Unloading.Except(loaded.Select(variable => variable.Key), StringComparer.Ordinal)).ToList();

        turn.Load(loaded);
        context.Stderr.WriteLine(Muted(context, loaded.Count == 0
            ? $"keypaste: {Shown(project)} ({stage}) has nothing this terminal can load"
            : reloads ? $"keypaste: {Shown(project)} ({stage}) changed: {string.Join(", ", changed)}"
            : $"keypaste: loaded {Shown(project)} ({stage}): {string.Join(", ", loaded.Select(variable => variable.Key))}"));

        if (released.Lacks.Count > 0 && !reloads)
        {
            context.Stderr.WriteLine(Warned(context, $"keypaste: {Shown(project)} ({stage}) lacks {Shown(string.Join(", ", released.Lacks))}; commands here start without"));
        }
    }

    /// <summary>Nothing holds the vault unlocked: what was loaded unloads, and the shell is told once per folder.</summary>
    private static void Unavailable(HookTurn turn, string why, CliContext context)
    {
        if (turn.State.Loaded.Count > 0)
        {
            var names = string.Join(", ", turn.State.Loaded);
            turn.Unload();
            context.Stderr.WriteLine(Warned(context, $"keypaste: unloaded {names}: {why}"));
            SayStartsWithout(turn, why, context);
        }
        else if (turn.Before is not null)
        {
            SayStartsWithout(turn, why, context);
        }
        else if (!turn.State.Noted)
        {
            context.Stderr.WriteLine(Warned(context, $"keypaste: {Shown(FolderName(turn.State))} not loaded: {why}"));
        }

        turn.State = turn.State with { Noted = true, Held = null };
    }

    /// <summary>
    /// What the shell's directory loads: the nearest <c>.env.keypaste</c>, whose bytes the app verifies; null when there is none, with
    /// why when a file is there but cannot be sent, one with no project line included.
    /// </summary>
    /// <remarks>Nothing under a file's header is read here: the project is named by the ID the app checks against the seal.</remarks>
    private static HookTarget? TargetOf(ParseResult line, CliContext context, out string? unusable)
    {
        unusable = null;

        if (!VaultLocator.TryResolve(line, context.Environment, out var vault, out _))
        {
            return null;
        }

        if (EnvFileDiscovery.Find(context.WorkingDirectory, RunCommand.HomeOf(context)) is { } found)
        {
            if (!EnvFileDiscovery.TryRead(found, out var bytes, out var problem))
            {
                unusable = problem;
                return null;
            }

            switch (SealedEnvFile.TryRead(bytes, out var frame, out problem))
            {
                case SealedEnvFileRead.Refused:
                    unusable = $"{found.Path} cannot be used: {problem}";
                    return null;

                case SealedEnvFileRead.NoHeader:
                    unusable = $"{found.Path} names no project (run `keypaste project use <project>` in {found.Folder} to give it one)";
                    return null;

                case SealedEnvFileRead.Read when bytes.Length > ApproverWire.MaximumSealedFileBytes:
                    unusable = $"{found.Path} is larger than the {ApproverWire.MaximumSealedFileBytes / 1024} KiB the keypaste app takes";
                    return null;

                case SealedEnvFileRead.Read:
                    return new HookTarget(
                        Normal(found.Folder), vault, frame!.ProjectId, bytes,
                        Convert.ToHexStringLower(SHA256.HashData(bytes))[..32], $"{Path.GetFileName(found.Folder)}'s {EnvReferenceFile.FileName}");
            }
        }

        return null;
    }

    private static bool Belongs(HookState state, HookTarget target) => Belongs(state, target.Folder, target.Vault, target.Project);

    private static bool Belongs(HookState state, string folder, string vault, string project) =>
        string.Equals(state.Folder, folder, PathIdentity.Comparison)
        && state.Vault is not null
        && PathIdentity.SameFile(state.Vault, vault)
        && string.Equals(state.Project, project, StringComparison.Ordinal);

    /// <summary>What a shell's folder loads.</summary>
    /// <param name="Folder">The folder holding the sealed file, as a full path.</param>
    /// <param name="Vault">The vault asked.</param>
    /// <param name="Project">The sealed file's project ID.</param>
    /// <param name="Sealed">The sealed file's bytes, sent to the app as read.</param>
    /// <param name="Digest">A digest of those bytes, which the shell keeps.</param>
    /// <param name="Shown">How the terminal names it before the app has verified anything.</param>
    private sealed record HookTarget(string Folder, string Vault, string Project, byte[] Sealed, string Digest, string Shown);

    private static string Normal(string directory) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

    private static bool TryShell(ParseResult line, string verb, CliContext context, out ShellKind shell)
    {
        shell = ShellScripts.Parse(line.GetValue(_shell));

        if (shell != ShellKind.Unknown)
        {
            return true;
        }

        context.Stderr.WriteLine($"{verb}: the shell is zsh, bash, fish or pwsh; cmd.exe has no hook");
        return false;
    }

    private static string Muted(CliContext context, string text) => context.ConsoleStyle.Paint(context.Stderr, Tone.Muted, text);

    private static string Warned(CliContext context, string text) => context.ConsoleStyle.Paint(context.Stderr, Tone.Warn, text);

    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;

    /// <summary>One prompt's work: the names to unload and load, and the state the shell keeps afterwards.</summary>
    private sealed class HookTurn
    {
        private readonly ShellKind _shell;
        private readonly HookState _before;
        private readonly IEnvironmentProbe _environment;
        private readonly List<string> _unload = [];
        private IReadOnlyList<EnvVariable> _load = [];

        /// <param name="shell">The shell the turn is for.</param>
        /// <param name="before">The state it passed.</param>
        /// <param name="self">What names this shell in a state.</param>
        /// <param name="environment">What it exports.</param>
        internal HookTurn(ShellKind shell, HookState before, string self, IEnvironmentProbe environment)
        {
            _shell = shell;
            _before = before;
            _environment = environment;
            State = before;

            // Inherited from the shell that started this one, whose answer does not reach here: its values go and this shell loads its own.
            if (before.Shell is not null && !string.Equals(before.Shell, self, StringComparison.Ordinal))
            {
                Leave();
            }

            State = State with { Shell = self };
        }

        internal HookState State { get; set; }

        /// <summary>The command about to start that may need the values, or null at a prompt and before one that needs none.</summary>
        internal string? Before { get; set; }

        /// <summary>The names this turn unloads.</summary>
        internal IReadOnlyList<string> Unloading => _unload;

        /// <summary>Unloads what is loaded, keeping the folder's decisions.</summary>
        internal void Unload()
        {
            _unload.AddRange(State.Loaded);
            State = State with { Loaded = [] };
        }

        /// <summary>Unloads and forgets the folder, its denial ending as the shell leaves it; the stage this terminal chose stays.</summary>
        internal void Leave()
        {
            Unload();
            State = HookState.Empty with { Shell = State.Shell, Chosen = State.Chosen };
        }

        internal void Load(IReadOnlyList<EnvVariable> variables)
        {
            _load = variables;
            State = State with { Loaded = [.. variables.Select(variable => variable.Key)], Declined = false };
        }

        /// <summary>Unloads everything and forgets the folder, saying why once rather than at every prompt.</summary>
        internal int Refuse(CliContext context, string why)
        {
            if (!State.Noted || State.Loaded.Count > 0)
            {
                context.Stderr.WriteLine(why);
            }

            Leave();
            State = State with { Noted = true };
            Emit(context);
            return ExitCode.UsageError;
        }

        // What a name already loaded held before is in its kept earlier value; what another holds is still in the name itself.
        private HashSet<string> Exported() =>
            _unload.Concat(_load.Select(variable => variable.Key))
                .Where(name => _environment.Get(_unload.Contains(name, StringComparer.Ordinal) ? HookState.EarlierPrefix + name : name) is not null)
                .ToHashSet(StringComparer.Ordinal);

        /// <summary>Prints what the shell applies, or nothing when nothing changed.</summary>
        internal int Emit(CliContext context)
        {
            // Which shell it is changes nothing on its own, so a terminal outside project folders is left as it is.
            if (_unload.Count > 0 || _load.Count > 0 || !string.Equals((State with { Shell = _before.Shell }).Encode(), _before.Encode(), StringComparison.Ordinal))
            {
                context.Stdout.Write(ShellExport.Script(_shell, _unload, _load, State, Exported()));
                context.Stdout.Flush();
            }

            return ExitCode.Success;
        }
    }
}
