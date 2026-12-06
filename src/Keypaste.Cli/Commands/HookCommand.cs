using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Shell;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste hook &lt;shell&gt;</c> prints the line that installs the shell hook, <c>hook init</c> prints the hook, and
/// <c>hook export</c> is what the hook runs at each prompt: it loads the stage of the folder <c>projects.json</c> maps the
/// shell's directory to, through the app, and unloads it when the shell leaves or keypaste locks.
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
    /// <summary>The variables AI agents' command line tools set in the shells they run, which the hook takes as theirs.</summary>
    internal static IReadOnlyList<string> AgentMarkers { get; } = ["CLAUDECODE", "CODEX_SANDBOX", "CODEX_SANDBOX_NETWORK_DISABLED"];

    /// <summary>How long a load waits for the person's answer, the approver's own prompt window.</summary>
    private static readonly TimeSpan _answerBound = TimeSpan.FromSeconds(45);

    /// <summary>How long reaching the approver and asking whether a grant stands may take.</summary>
    private static readonly TimeSpan _checkBound = TimeSpan.FromSeconds(5);

    private static readonly Argument<string> _shell = Syntax.Operand("shell", "zsh, bash, fish or pwsh");
    private static readonly Option<string> _shellPid = Syntax.Value("--shell-pid", "pid", "the shell's process id, its $$");
    private static readonly Option<string> _state = Syntax.Value("--state", "state", "what the hook last did, as the shell keeps it");
    private static readonly Option<string> _stage = Syntax.Value("--stage", "stage", "load this stage in place of the folder's");
    private static readonly Argument<string> _stageName = Syntax.Operand("stage", "the stage, such as staging");

    internal static CliVerb Command { get; } = new(
        "hook",
        "load a folder's project values into your terminal\n\n"
            + "prints the line to add to your shell's startup file; keypaste never edits it. once added, entering a folder "
            + "projects.json maps to a project loads its stage into that terminal while the keypaste app "
            + "has the vault unlocked: the first time, it asks you there, and then that terminal keeps its answer until the vault locks. "
            + "leaving the folder or locking unloads it and puts back any earlier values. a protected stage such as prod never "
            + "loads on its own. shells: zsh, bash (Git Bash too), fish and pwsh (PowerShell 5.1 and 7).",
        PrintLine)
    {
        _shell,
        new CliVerb("init", "print the hook itself, which the startup file's line runs", PrintHook) { _shell },
        new CliVerb("export", "what the hook runs at each prompt; prints what the shell applies", Export)
        {
            _shell, _shellPid, _state, _stage, CliOptions.Vault,
        },
    };

    internal static CliVerb Stage { get; } = new(
        "stage",
        "switch the stage loaded in this terminal\n\n"
            + "asks for the stage named in the folder this terminal is in, as entering it asks for the folder's own; a protected "
            + "stage such as prod is asked about every time. the folder's saved stage is unchanged, and `keypaste run` there takes "
            + "this stage too. it needs keypaste's shell "
            + "hook, which `keypaste hook <shell>` installs.",
        SwitchStage)
    {
        _stageName,
    };

    private static int PrintLine(ParseResult line, CliContext context)
    {
        if (!TryShell(line, "keypaste hook", context, out var shell))
        {
            return CliApp.ExitUsageError;
        }

        context.Stdout.WriteLine(ShellScripts.InstallLine(shell));
        context.Stderr.WriteLine(Muted(context, $"add this line to {ShellScripts.RcFile(shell)}; keypaste never edits it"));
        return CliApp.ExitSuccess;
    }

    private static int PrintHook(ParseResult line, CliContext context)
    {
        if (!TryShell(line, "keypaste hook init", context, out var shell))
        {
            return CliApp.ExitUsageError;
        }

        if (context.ProcessPath is not { } path || !Path.IsPathFullyQualified(path))
        {
            context.Stderr.WriteLine("keypaste hook init: cannot tell where this keypaste is, so the hook could not name it");
            return CliApp.ExitInternalError;
        }

        context.Stdout.Write(ShellScripts.Hook(shell, path));
        return CliApp.ExitSuccess;
    }

    /// <summary>Reached only without the hook, whose own <c>keypaste</c> function sends <c>stage</c> to <c>hook export --stage</c>.</summary>
    private static int SwitchStage(ParseResult line, CliContext context)
    {
        if (!EnvProfileNames.IsValid(line.GetValue(_stageName)!, out var error))
        {
            context.Stderr.WriteLine($"keypaste stage: {error}");
            return CliApp.ExitUsageError;
        }

        context.Stderr.WriteLine(
            "keypaste stage: this terminal doesn't run keypaste's shell hook, which loads a stage; "
            + $"`keypaste hook zsh` (or bash, fish, pwsh) prints the line that adds it, and `keypaste run --stage <stage>` runs one command with a stage");
        return CliApp.ExitUsageError;
    }

    private static int Export(ParseResult line, CliContext context)
    {
        if (!TryShell(line, "keypaste hook export", context, out var shell))
        {
            return CliApp.ExitUsageError;
        }

        if (!int.TryParse(line.GetValue(_shellPid), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 1)
        {
            context.Stderr.WriteLine("keypaste hook export: --shell-pid takes the shell's process id");
            return CliApp.ExitUsageError;
        }

        var chosen = line.GetValue(_stage);

        if (chosen is not null && !EnvProfileNames.IsValid(chosen, out var stageError))
        {
            context.Stderr.WriteLine($"keypaste stage: {stageError}");
            return CliApp.ExitUsageError;
        }

        var before = HookState.Parse(line.GetValue(_state));
        var turn = new HookTurn(shell, before);

        // Refusing unloads: it never releases anything, and leaves no value in a shell the hook will not answer.
        if (!context.Prompt.IsInteractive || !context.StderrIsTerminal)
        {
            return turn.Refuse(context, "keypaste hook: loads only into an interactive terminal; `keypaste run` runs one command with a stage");
        }

        if (AgentMarkers.FirstOrDefault(marker => !string.IsNullOrEmpty(context.Environment.Get(marker))) is { } marker)
        {
            return turn.Refuse(context, $"keypaste hook: this terminal belongs to an AI agent ({marker} is set), so nothing loads here");
        }

        var mapping = TargetOf(line, context, out var unusable);

        if (unusable is not null)
        {
            return turn.Refuse(context, $"keypaste hook: {unusable}, so nothing loads here");
        }

        if (turn.State.Folder is not null && (mapping is null || !Belongs(turn.State, mapping)))
        {
            turn.Leave();
        }

        if (mapping is null)
        {
            if (chosen is not null)
            {
                context.Stderr.WriteLine($"keypaste stage: {ProjectInference.NotMapped}");
                turn.Emit(context);
                return CliApp.ExitUsageError;
            }

            return turn.Emit(context);
        }

        // A folder saved without autoload loads only the stage `keypaste stage` chooses.
        if (chosen is null && turn.State.Chosen is null && !mapping.Autoload)
        {
            return turn.Emit(context);
        }

        var folder = mapping.Folder;

        if (turn.State.Folder is null)
        {
            turn.State = HookState.Empty with { Folder = folder, Vault = mapping.Vault, Project = mapping.Project };
        }

        // A sealed file that changed since its names loaded is asked about again, its denial included.
        if (!string.Equals(turn.State.File, mapping.Digest, StringComparison.Ordinal) && (turn.State.Loaded.Count > 0 || turn.State.Declined))
        {
            turn.Unload();
            turn.State = turn.State with { Declined = false, Noted = false, File = null };
        }

        if (chosen is not null)
        {
            turn.State = turn.State with { Chosen = chosen, Declined = false, Noted = false };
        }

        var stage = turn.State.Chosen ?? mapping.Stage;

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

        if (turn.State.Declined && string.Equals(turn.State.Stage, stage, StringComparison.Ordinal))
        {
            return turn.Emit(context);
        }

        var request = new ShellLoadRequest(mapping.Project, stage, folder, shell, pid)
        {
            Vault = mapping.Vault,
            ShellStart = ShellProcesses.StartOf(pid),
            Folder = mapping.Sealed is null ? null : folder,
            SealedFile = mapping.Sealed,
        };

        try
        {
            AskAsync(request, mapping, turn, context).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Fails closed: a pipe that cannot be reached is no grant, and what was loaded unloads.
            Unavailable(turn, "keypaste could not be reached", context);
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
        await using var attachment = await SessionPipe.AttachAsync(pipe, request.Vault, reach.Token);

        if (attachment is not { Client: { } client, Session: { } session })
        {
            Unavailable(turn, attachment.Refusal is { } refusal ? Shown(refusal) : "keypaste is locked or not running", context);
            return;
        }

        request = request with { Session = session };

        if (turn.State.Loaded.Count > 0)
        {
            var alive = await client.IsShellGrantAliveAsync(request, reach.Token);

            if (alive is { Alive: true })
            {
                return;
            }

            var names = string.Join(", ", turn.State.Loaded);
            turn.Unload();
            turn.State = turn.State with { Noted = false };
            context.Stderr.WriteLine(Muted(context, $"keypaste: unloaded {names}: {(alive is { Reason.Length: > 0 } ? Shown(alive.Reason) : "this terminal's answer ended")}"));
            return;
        }

        context.Stderr.WriteLine(Muted(context, $"keypaste: {Shown(target.Shown)} ({request.Stage}): allow in the keypaste window, Ctrl+C to skip"));
        context.Stderr.Flush();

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

        turn.State = turn.State with { Stage = request.Stage, Noted = false, File = target.Digest };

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
            case EnvOutcome.Resolved
                when (request.SealedFile is not null || string.Equals(reply.Set.Project, request.Project, StringComparison.Ordinal))
                    && string.Equals(reply.Set.Profile, request.Stage, StringComparison.Ordinal):
                Load(reply.Set.Variables, turn, reply.Set.Project, request.Stage, context);
                return;

            case EnvOutcome.Resolved:
                turn.State = turn.State with { Declined = true };
                context.Stderr.WriteLine($"keypaste hook: the keypaste process released another set than {Shown(target.Shown)} ({request.Stage}), so nothing loaded");
                return;

            case EnvOutcome.Declined when reply.Refusal is AuditMethod.Busy or AuditMethod.Cooldown:
                // Asked again at a later prompt, said once.
                if (!turn.State.Noted)
                {
                    context.Stderr.WriteLine(Muted(context, $"keypaste: not loaded yet: {Shown(reply.Reason)}"));
                }

                turn.State = turn.State with { Noted = true };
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

    private static void Load(IReadOnlyList<EnvVariable> released, HookTurn turn, string project, string stage, CliContext context)
    {
        var loaded = ShellExport.Admit(released, out var refused);

        foreach (var refusal in refused)
        {
            context.Stderr.WriteLine($"keypaste hook: {Shown(refusal.Name)} not loaded: it {refusal.Why}; `keypaste run` can pass it to one command");
        }

        turn.Load(loaded);
        context.Stderr.WriteLine(Muted(context, loaded.Count == 0
            ? $"keypaste: {Shown(project)} ({stage}) has nothing this terminal can load"
            : $"keypaste: loaded {Shown(project)} ({stage}): {string.Join(", ", loaded.Select(variable => variable.Key))}"));
    }

    /// <summary>Nothing holds the vault unlocked: what was loaded unloads, and the shell is told once per folder.</summary>
    private static void Unavailable(HookTurn turn, string why, CliContext context)
    {
        if (turn.State.Loaded.Count > 0)
        {
            var names = string.Join(", ", turn.State.Loaded);
            turn.Unload();
            context.Stderr.WriteLine(Muted(context, $"keypaste: unloaded {names}: {why}"));
        }
        else if (!turn.State.Noted)
        {
            context.Stderr.WriteLine(Muted(context, $"keypaste: {Shown(turn.State.Project ?? string.Empty)} not loaded: {why}"));
        }

        turn.State = turn.State with { Noted = true };
    }

    /// <summary>
    /// What the shell's directory loads: the nearest <c>.env.keypaste</c>, whose bytes the app verifies, else, only when there is no
    /// such file, the mapping <c>projects.json</c> holds for it in the vault in use; null when neither, with why when a file is there
    /// but cannot be sent, one with no project line included.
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

                // Refused rather than left to projects.json, which would load the folder with nothing from its file checked.
                case SealedEnvFileRead.NoHeader:
                    unusable = $"{found.Path} names no project (give it one with `keypaste project use <project>` in {found.Folder})";
                    return null;

                case SealedEnvFileRead.Read when bytes.Length > ApproverProtocol.MaximumSealedFileBytes:
                    unusable = $"{found.Path} is larger than the {ApproverProtocol.MaximumSealedFileBytes / 1024} KiB the keypaste app takes";
                    return null;

                case SealedEnvFileRead.Read:
                    return new HookTarget(
                        Normal(found.Folder), vault, frame!.ProjectId, EnvProfileNames.Default, Autoload: true, bytes,
                        Convert.ToHexStringLower(SHA256.HashData(bytes))[..32], $"{Path.GetFileName(found.Folder)}'s {EnvReferenceFile.FileName}");
            }
        }

        if (!ProjectMappings.TryLoad(KeypasteHome.ProjectsPath(context.Environment.Get(KeypasteHome.EnvironmentVariable)), out var mappings)
            || !ProjectInference.TryInfer(mappings, vault, context.WorkingDirectory, out var mapping, out _))
        {
            return null;
        }

        return new HookTarget(Normal(mapping.Directory), mapping.Vault, mapping.Project, mapping.Stage, mapping.Autoload, null, null, mapping.Project);
    }

    /// <summary>Whether a state belongs to the folder, vault and project a mapping names, so it stays as the shell moves within the folder.</summary>
    internal static bool Belongs(HookState state, ProjectMapping mapping) =>
        Belongs(state, Normal(mapping.Directory), mapping.Vault, mapping.Project);

    private static bool Belongs(HookState state, HookTarget target) => Belongs(state, target.Folder, target.Vault, target.Project);

    private static bool Belongs(HookState state, string folder, string vault, string project) =>
        string.Equals(state.Folder, folder, PathIdentity.Comparison)
        && state.Vault is not null
        && PathIdentity.SameFile(state.Vault, vault)
        && string.Equals(state.Project, project, StringComparison.Ordinal);

    /// <summary>What a shell's folder loads.</summary>
    /// <param name="Folder">The folder, as a full path.</param>
    /// <param name="Vault">The vault asked.</param>
    /// <param name="Project">The project: a sealed file's project ID, or the mapping's project.</param>
    /// <param name="Stage">The stage it loads unless <c>keypaste stage</c> chose another: dev for a sealed file.</param>
    /// <param name="Autoload">Whether entering loads it; always for a sealed file.</param>
    /// <param name="Sealed">The sealed file's bytes, sent to the app as read; null for a mapping.</param>
    /// <param name="Digest">A digest of those bytes, which the shell keeps; null for a mapping.</param>
    /// <param name="Shown">How the terminal names it before the app has verified anything.</param>
    private sealed record HookTarget(string Folder, string Vault, string Project, string Stage, bool Autoload, byte[]? Sealed, string? Digest, string Shown);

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

    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;

    /// <summary>One prompt's work: the names to unload and load, and the state the shell keeps afterwards.</summary>
    private sealed class HookTurn(ShellKind shell, HookState before)
    {
        private readonly string _before = before.Encode();
        private readonly List<string> _unload = [];
        private IReadOnlyList<EnvVariable> _load = [];

        internal HookState State { get; set; } = before;

        /// <summary>Unloads what is loaded, keeping the folder's decisions.</summary>
        internal void Unload()
        {
            _unload.AddRange(State.Loaded);
            State = State with { Loaded = [] };
        }

        /// <summary>Unloads and forgets the folder: its denial and chosen stage end as the shell leaves it.</summary>
        internal void Leave()
        {
            Unload();
            State = HookState.Empty;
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
            return CliApp.ExitUsageError;
        }

        /// <summary>Prints what the shell applies, or nothing when nothing changed.</summary>
        internal int Emit(CliContext context)
        {
            if (_unload.Count > 0 || _load.Count > 0 || !string.Equals(State.Encode(), _before, StringComparison.Ordinal))
            {
                context.Stdout.Write(ShellExport.Script(shell, _unload, _load, State));
                context.Stdout.Flush();
            }

            return CliApp.ExitSuccess;
        }
    }
}
