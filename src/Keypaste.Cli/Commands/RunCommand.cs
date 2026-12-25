using System.CommandLine;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;
using Keypaste.Core.Shell;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>A folder's sealed <c>.env.keypaste</c> as discovery found and read it, with its frame; nothing under the header is read until it verifies.</summary>
/// <param name="Found">The file and its folder.</param>
/// <param name="Bytes">The file exactly as read.</param>
/// <param name="Frame">Its header and seal line.</param>
internal sealed record SealedFolder(DiscoveredEnvFile Found, byte[] Bytes, SealedEnvFile Frame);

/// <summary>
/// Runs a command with a project's variables in its environment:
/// <c>keypaste run [project] [--stage &lt;stage&gt;] [--env-file &lt;file&gt;] -- &lt;command...&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// Two phases, in order. The first opens the vault and takes the set out of it; the second starts
/// the child, with no vault alive anywhere in the process — see
/// <see cref="VaultSession.OpenThen{T}"/> for why that ordering is a function rather than a habit.
/// </para>
/// <para>
/// The set is a project's stage, named or read from the nearest <c>.env.keypaste</c>, or a reference file.
/// A found <c>.env.keypaste</c> is used only once its seal verifies and this computer allowed its folder, and
/// reference mode always says which file, project and stage it resolved and lists every literal, because a cloned
/// repository's file is not the person's (THREATS.md T-31).
/// </para>
/// <para>
/// Nothing is written to disk at any point. The values exist in this process's memory and then in
/// the child's environment, which is where a program can read them from and is also the limit of
/// what keypaste can promise about them (SECURITY.md).
/// </para>
/// <para>
/// While the app has the vault unlocked, the first phase is a question
/// instead: the set comes from that process, over its endpoint, after the person there approves this
/// command or under an Allow they gave runs like it, and that process records it; nothing here opens the vault or reads a
/// password, whatever standard input is. Only when no app has the vault, or with <c>--no-session</c>,
/// is the vault opened here. With <c>--session</c> nothing here opens it, then or as a fallback. A
/// run that Terminal starts for the app's own Run on macOS carries that Run in <c>KEYPASTE_LAUNCH</c>,
/// which is sent in place of a second question and handed to no child.
/// </para>
/// </remarks>
internal static class RunCommand
{
    /// <summary>The project's name, even one starting with <c>-</c>, which an operand cannot carry.</summary>
    internal static Option<string> Project { get; } = Syntax.Value("--project", "name", "the project, even one whose name starts with -");

    internal static Option<string> EnvFile { get; } = Syntax.Value("--env-file", "file", "run with the variables a reference file names");

    internal static Option<bool> Session { get; } =
        Syntax.Flag("--session", "only ask the keypaste app, and never open the vault here");

    internal static Option<bool> NoSession { get; } =
        Syntax.Flag("--no-session", "open the vault here with its master password, even while the app has it open");

    /// <summary>Every operand, the child's command included, which <see cref="Projects"/> takes back out.</summary>
    private static readonly Argument<string[]> _operands = Syntax.Operands("project", "the project, or the one this folder's sealed .env.keypaste names");

    internal static CliVerb Command { get; } = new(
        "run",
        "run a command with a project's values in its environment\n\n"
            + "nothing is written to disk, and the vault is closed before the command starts. with no project, the nearest "
            + $"sealed {EnvReferenceFile.FileName} at or above this directory, up to the repository's root or your home, names it: "
            + "its whole stage loads, dev unless --stage or `keypaste stage` picks another, once its seal holds and this computer "
            + "allowed that folder, which the first run asks. a changed or unsealed file is never used.\n\n"
            + "while the keypaste app has the vault unlocked, the app is asked "
            + "instead and no password is typed here: it shows you the project, its variable names, the command and this directory, "
            + "and logs the run. Allow there also lets later runs of that stage from the same app in the same folder start unasked, unless you pick Only this time, until "
            + "you remove it in the app's Settings. an AI tool keypaste knows is asked about every time. "
            + "what the stage lacks is said and the command starts without it, and nothing another stage loaded into this terminal reaches it. "
            + "with keypaste closed and standard input piped, the vault is opened here with the password it reads from it. "
            + "--session asks only it, and --no-session always opens the vault here. everything after the -- "
            + "belongs to the command, and once it starts, its exit code is keypaste's: 127 means there is no such command "
            + "and 126 that it is not executable, as in a shell.",
        Execute,
        tail: "-- <command> [args...]")
    {
        _operands, CliOptions.Stages, Project, EnvFile, Session, NoSession, CliOptions.Approver,
        CliOptions.Vault, CliOptions.Keyfile,
    };

    private const int _nameColumn = 20;
    private const int _shownReferences = 3;
    private const string _pressReturn = "Press Return to finish.";

    /// <summary>How long to wait for the owner's answers: the run's own prompt, and for each missing variable another stage's offer and the value prompt, each its longest window, and time for the reply to arrive.</summary>
    /// <remarks>The owner decides each timeout; this only bounds an owner that never answers. Each place in the waiting line the owner reports then sets the wait to the windows ahead of the prompt and its own (<see cref="LineWaits.For"/>).</remarks>
    private static readonly TimeSpan _answerBound = TimeSpan.FromSeconds((ApprovalLimits.MaximumWindowSeconds * ((2 * SessionValues.MaximumAskedPerRequest) + 1)) + 15);

    private static int Execute(ParseResult line, CliContext context)
    {
        if (Syntax.Passed(line) is not { } command)
        {
            return Fail(context, "expected -- followed by a command, as in: keypaste run dev -- npm start");
        }

        if (command.Length == 0)
        {
            return Fail(context, "no command given after --");
        }

        var projects = Projects(line);

        if (projects.Count > 1)
        {
            return Fail(context, "expected at most one project name");
        }

        var envFile = line.GetValue(EnvFile);

        if (envFile is not null && projects.Count == 1)
        {
            return Fail(context, $"{EnvFile.Name} names the variables to run with, so it takes no project");
        }

        if (!ProjectCommand.TryStage(line, out var profile, out var stageError))
        {
            return Fail(context, stageError);
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Fail(context, locateError);
        }

        var session = line.GetValue(Session);
        var here = line.GetValue(NoSession);

        if (session && here)
        {
            return Fail(context, "--session only asks the app and --no-session never does; pass one of them");
        }

        if (session && line.GetValue(CliOptions.Keyfile) is not null)
        {
            return Fail(context, "--session uses the vault the keypaste app has unlocked, so it takes no --keyfile");
        }

        if (!session && line.GetValue(CliOptions.Approver) is not null)
        {
            return Fail(context, "--approver names the process to ask, which only --session does");
        }

        var launch = session ? context.Environment.Get(LaunchPasses.EnvironmentVariable) : null;

        // Refused rather than sent without it, which would ask the person a second time.
        if (launch is not null && !EnvRequestRules.IsWellFormedPass(launch))
        {
            return Fail(context, $"{LaunchPasses.EnvironmentVariable} does not hold a run started in the keypaste app, so nothing was started");
        }

        if (!TryChoose(line, projects, envFile, profile, path, context, out var set, out var exit))
        {
            return exit;
        }

        if ((set.File ?? set.Named?.Document) is { } file)
        {
            // A literal is shown to the person before anything is unlocked, so one that cannot be
            // shown exactly as the child would get it is refused rather than shortened (T-31).
            if (file.Lines.FirstOrDefault(fileLine => fileLine.Reference is null && Literal(fileLine) != Written(fileLine)) is { } hidden)
            {
                return Fail(
                    context,
                    $"{OneLine(set.Label)} line {hidden.Line}: the value of {OneLine(hidden.Name)} is too long or holds characters that cannot be shown on one line");
            }

            context.Stderr.WriteLine($"keypaste run: resolving {OneLine(set.Label)} {Arrow(context.Stderr)} project {OneLine(set.Project)} stage {OneLine(set.Profile)}");

            foreach (var literal in file.Lines.Where(fileLine => fileLine.Reference is null))
            {
                context.Stderr.WriteLine($"keypaste run: literal {Literal(literal)}");
            }
        }

        if (session)
        {
            return FromSession(path, line.GetValue(CliOptions.Approver), set, command, launch, context);
        }

        var answeredLocked = false;

        // Asked first whatever standard input is, since a tool that starts several commands gives none of them a terminal.
        if (!here && FromHolder(path, set, command, context, out answeredLocked) is { } asked)
        {
            return asked;
        }

        // With the app open and the vault locked in it, the run waits on its unlock screen; the password is never asked here then (THREATS.md T-7).
        if (!here && FromLockedApp(path, answeredLocked, set, command, context) is { } waited)
        {
            return waited;
        }

        if (set.Sealed is { } folder)
        {
            return VaultSession.OpenHeldOrReadThen(
                path,
                line,
                context,
                (vault, canSave) => FromFolder(vault, canSave, path, folder, set, command, context),
                resolved => Start(command, resolved, set, context));
        }

        return VaultSession.OpenThen(
            path,
            line,
            context,
            vault => Typed(vault, canSave: false, Resolve(vault, set, context), Again(vault, set, context), command, context) is { } typed
                ? Admit(typed, set, refusal: null, context)
                : (ExitCode.UsageError, null),
            resolved => Start(command, resolved, set, context));
    }

    /// <summary>
    /// Opens a folder's sealed file in the vault opened here: verified first, then the folder's Yes, asked in this terminal the first
    /// time, then its literals listed, and only then resolved. An unsealed or changed file is never used.
    /// </summary>
    private static (int Exit, EnvResolved? Loaded) FromFolder(Vault vault, bool canSave, string vaultPath, SealedFolder folder, RunSet set, IReadOnlyList<string> command, CliContext context)
    {
        var shownPath = OneLine(folder.Found.Path);

        switch (folder.Frame.TryVerify(vault, out var verified, out var problem))
        {
            case EnvSealCheck.NoProject:
                context.Refuse($"keypaste run: {shownPath}: {problem}, so nothing was started; run with --vault naming the vault that holds it");
                return (ExitCode.NotFound, null);

            case EnvSealCheck.Unsealed or EnvSealCheck.Broken or EnvSealCheck.OtherKey:
                context.Refuse(
                    $"keypaste run: {shownPath}: {problem}, so nothing in it was used and nothing was started; read it, then seal it as it is " +
                    $"with `keypaste project use` in {OneLine(folder.Found.Folder)}, or unlock the keypaste app and run this again, which offers Seal again");
                return (ExitCode.UsageError, null);

            case EnvSealCheck.Unusable:
                context.Refuse($"keypaste run: {shownPath} is sealed but cannot be used, so nothing was started: {Shown(problem)}");
                return (ExitCode.UsageError, null);
        }

        var project = verified!.ProjectIn(vault)!.Name;
        var keypasteHome = context.Environment.Get(KeypasteHome.EnvironmentVariable);
        var allows = FolderAllowances.For(keypasteHome, VaultIdentity.Of(KeypasteHome.Resolve(keypasteHome), vaultPath), () => vault, edit =>
        {
            if (!canSave)
            {
                return new AgentSave(AgentSaveOutcome.Refused, vault.WriteBlock is { } block ? VaultWriteBlocks.Why(block) : "another keypaste has the vault open");
            }

            if (!edit(vault))
            {
                return AgentSave.Unchanged;
            }

            vault.Save();
            return AgentSave.Saved;
        });

        var shownFolder = FolderAllowPrompt.ShownFolder(folder.Found.Folder, HomeOf(context));

        if (!allows.Allows(folder.Found.Folder, verified.ProjectId))
        {
            if (!context.Prompt.IsInteractive)
            {
                context.Refuse(
                    $"keypaste run: {shownFolder} uses project {OneLine(project)}, which this computer has not allowed yet, so nothing was started; " +
                    "run in a terminal to answer, or run `keypaste project use` there");
                return (ExitCode.UsageError, null);
            }

            if (allows.AllowedElsewhere(folder.Found.Folder, verified.ProjectId) is { } elsewhere)
            {
                context.Stderr.WriteLine($"keypaste run: this file's seal is good, but this computer allowed it in {FolderAllowPrompt.ShownFolder(elsewhere, HomeOf(context))}, not here");
            }

            EditLines.Box(context, [
                $"{shownFolder} uses project {OneLine(project)}",
                $"{EnvReferenceFile.FileName} sealed · loads {OneLine(set.Profile)}",
                "Kept on this computer until you remove it."]);
            var answer = context.Prompt.ReadLine(EditLines.Ask(context, "Allow this folder? [y/N] "))?.Trim();

            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) && !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
            {
                context.Refuse($"keypaste run: {shownFolder} was not allowed, so nothing was started");
                return (ExitCode.Refused, null);
            }

            if (!allows.TryAllow(folder.Found.Folder, verified.ProjectId, verified.ShownText, context.Clock.GetUtcNow(), out var keepProblem))
            {
                context.Stderr.WriteLine($"keypaste run: allowed for this run only: {Shown(keepProblem)}");
            }
            else
            {
                EditLines.Done(context, $"allowed {shownFolder}", OneLine(project));
            }
        }
        else if (canSave)
        {
            allows.TryKeepCopy(folder.Found.Folder, verified.ShownText, context.Clock.GetUtcNow(), out _);
        }

        // A literal is shown before anything is released, and one that cannot be shown exactly as the child gets it is refused (T-31).
        if (verified.Document.Lines.FirstOrDefault(fileLine => fileLine.Reference is null && Literal(fileLine) != Written(fileLine)) is { } hidden)
        {
            context.Refuse($"keypaste run: {shownPath} line {hidden.Line}: the value of {OneLine(hidden.Name)} is too long or holds characters that cannot be shown on one line");
            return (ExitCode.UsageError, null);
        }

        context.Stderr.WriteLine($"keypaste run: resolving {OneLine(set.Label)} {Arrow(context.Stderr)} project {OneLine(project)} stage {OneLine(set.Profile)}");

        foreach (var literal in verified.Document.Lines.Where(fileLine => fileLine.Reference is null))
        {
            context.Stderr.WriteLine($"keypaste run: literal {Literal(literal)}");
        }

        return Typed(vault, canSave, verified.Resolve(vault, set.Profile, context.Clock), without => verified.Resolve(vault, set.Profile, context.Clock, without), command, context) is { } typed
            ? Admit(typed, set with { Project = project }, refusal: null, context)
            : (ExitCode.UsageError, null);
    }

    /// <summary>
    /// A set the vault opened here lacks only some variables of: asked for in this terminal (<see cref="TerminalValuePrompt"/>), then read
    /// again, leaving out the values typed with Use once, which go into this one command alone.
    /// </summary>
    /// <returns>The set with what was typed, or null once the refusal saying why nothing starts is printed.</returns>
    private static EnvResolved? Typed(Vault vault, bool canSave, EnvResolved resolved, Func<IReadOnlySet<string>, EnvResolved>? again, IReadOnlyList<string> command, CliContext context)
    {
        // A variable on two items with different values is the person's to pick, here; the set is then read again.
        if (resolved.LacksOnlyPicks && again is not null)
        {
            if (TerminalValuePrompt.AskPicks(vault, canSave, resolved.Clashes, EnvRequestRules.CommandLine(command), context) is { } pickRefused)
            {
                context.Stderr.WriteLine($"keypaste run: {Shown(pickRefused)}, so nothing was started");
                return null;
            }

            resolved = again(new HashSet<string>(StringComparer.Ordinal));
        }

        if (!resolved.LacksOnlyMissing || again is null)
        {
            return resolved;
        }

        var answered = TerminalValuePrompt.Ask(vault, canSave, resolved.Missing, EnvRequestRules.CommandLine(command), context);

        if (answered.Refusal is { } refusal)
        {
            context.Stderr.WriteLine($"keypaste run: {Shown(refusal)}, so nothing was started");
            return null;
        }

        var typed = answered.Typed.Select(value => value.Key).ToHashSet(StringComparer.Ordinal);
        var filled = again(typed).Including(answered.Typed);

        // What nobody gave a value for is left out, and said, rather than stopping the command.
        return filled.StartsWithout() is { Count: > 0 } absent
            ? again(typed.Union(absent, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal)).Including(answered.Typed).WithLacks(absent)
            : filled;
    }

    /// <summary>A reference file's set read again without the lines of names typed for this command; null for a set no line names.</summary>
    private static Func<IReadOnlySet<string>, EnvResolved>? Again(Vault vault, RunSet set, CliContext context) =>
        set.Named is null && set.File is { } file
            ? without => EnvReferenceResolution.Resolve(vault, file with { Lines = [.. file.Lines.Where(line => !without.Contains(line.Name))] }, context.Clock, toPerson: true)
            : null;

    /// <summary>Every project the line names: its operands and <c>--project</c>'s value, which is taken whole even when it starts with <c>-</c>.</summary>
    internal static IReadOnlyList<string> Projects(ParseResult line)
    {
        var operands = line.GetValue(_operands) ?? [];
        var given = operands[..^(Syntax.Passed(line)?.Length ?? 0)];
        return line.GetValue(Project) is { } named ? [.. given, named] : given;
    }

    /// <summary>
    /// Decides what runs: the named project, else <c>--env-file</c>, else the nearest <c>.env.keypaste</c>, used only through its
    /// seal, in the stage <c>--stage</c> names, else the one <c>keypaste stage</c> chose in this terminal, else dev.
    /// </summary>
    /// <remarks>
    /// A stage-named reference keeps its stage unless <c>--stage</c> is given. A stage-free one takes <c>--stage</c>'s, else the
    /// terminal's, else dev, but only for the person's own computer: with a terminal attached, under one the shell hook runs in, or with the
    /// vault open in the app. A CI job or a server names its stage, so dev is never assumed for it.
    /// </remarks>
    private static bool TryChoose(
        ParseResult line, IReadOnlyList<string> projects, string? envFile, string profile, string vaultPath, CliContext context, out RunSet set, out int exit)
    {
        set = null!;
        exit = ExitCode.Success;
        var profileGiven = ProjectCommand.NamedStage(line) is not null;

        if (projects.Count == 1)
        {
            set = new RunSet(projects[0], profile, null, projects[0]);
            return true;
        }

        if (envFile is not null)
        {
            var envPath = Path.GetFullPath(envFile, context.WorkingDirectory);

            // A file with a project line that the person named runs as they named it, sealed or not.
            if (DotEnvFile.TryRead(envPath, out var envBytes, out _, out _))
            {
                switch (NamedEnvFile.TryRead(envBytes, out var withHeader, out var headerProblem))
                {
                    case SealedEnvFileRead.Refused:
                        exit = Fail(context, $"{OneLine(envFile)} cannot be used, so nothing was started: {Shown(headerProblem)}");
                        return false;

                    case SealedEnvFileRead.Read:
                        if (!profileGiven && Headless(vaultPath, context))
                        {
                            exit = NoStage(context, $"{OneLine(envFile)} follows the stage you choose");
                            return false;
                        }

                        set = new RunSet(withHeader!.ProjectId, profile, null, envFile) { Named = withHeader };
                        return true;
                }
            }

            if (!TryRead(envPath, envFile, context, out var named, out exit))
            {
                return false;
            }

            // A file of literals only is a plaintext .env, whose every line would otherwise be echoed as a literal.
            if (named.Lines.All(fileLine => fileLine.Reference is null))
            {
                exit = Fail(
                    context,
                    $"{OneLine(envFile)} names no {KpReferences.Scheme} reference, so it looks like a plaintext .env; nothing was started and none of its values were shown. " +
                    $"Import it with `keypaste project import <project> {OneLine(envFile)}`, then run with the project or a `project export` reference file");
                return false;
            }

            if (!profileGiven)
            {
                if (Headless(vaultPath, context) && named.Lines.FirstOrDefault(fileLine => fileLine.Reference is StageFreeReference) is { } unstaged)
                {
                    exit = NoStage(context, $"{OneLine(envFile)} line {unstaged.Line}: {unstaged.Reference} names no stage");
                    return false;
                }

                var stage = TerminalStage(context);

                foreach (var free in named.Lines.Select(fileLine => fileLine.Reference).OfType<StageFreeReference>().Select(reference => reference.Project).Distinct(StringComparer.Ordinal).ToList())
                {
                    named = EnvReferenceFile.WithStage(named, free, stage);
                }
            }

            return TryStaged(profileGiven ? EnvReferenceFile.WithProfile(named, profile) : named, envFile, context, out set, out exit);
        }

        // The nearest file decides the folder's project, and only through its seal; a file with no project line is refused.
        if (EnvFileDiscovery.Find(context.WorkingDirectory, HomeOf(context)) is { } found)
        {
            if (!EnvFileDiscovery.TryRead(found, out var bytes, out var readProblem))
            {
                exit = Fail(context, $"{OneLine(readProblem)}, so nothing was started");
                return false;
            }

            switch (SealedEnvFile.TryRead(bytes, out var frame, out var frameProblem))
            {
                case SealedEnvFileRead.Refused:
                    exit = Fail(context, $"{OneLine(found.Path)} cannot be used, so nothing was started: {frameProblem}");
                    return false;

                case SealedEnvFileRead.NoHeader:
                    exit = Fail(
                        context,
                        $"{OneLine(found.Path)} names no project, so nothing in it was used and nothing was started; " +
                        $"give it its project line and seal with `keypaste project use <project>` in {OneLine(found.Folder)}, or pass {EnvFile.Name} to run it as named");
                    return false;
            }

            // A folder's file loads its project's whole stage, every line of it stage-free.
            if (!profileGiven && Headless(vaultPath, context))
            {
                exit = NoStage(context, $"{OneLine(found.Path)} follows the stage you choose");
                return false;
            }

            var stage = profileGiven ? profile : TerminalStage(context);
            set = new RunSet(frame!.ProjectId, stage, null, $"{EnvReferenceFile.FileName} in {found.Folder}") { Sealed = new SealedFolder(found, bytes, frame) };
            return true;
        }

        exit = Fail(context, $"no project named, and no {EnvReferenceFile.FileName} at or above this folder names one; {ProjectCommand.NameAProject}, or run `keypaste project use <project>` here");
        return false;
    }

    /// <summary>The person's home folder, where finding a folder's file stops and which prompts write <c>~</c>.</summary>
    internal static string HomeOf(CliContext context) =>
        context.Environment.Get("HOME") is { Length: > 0 } home ? home
            : context.Environment.Get("USERPROFILE") is { Length: > 0 } profile ? profile
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Whether nothing says a person is at this computer, so a stage-free reference has no stage to take.</summary>
    private static bool Headless(string vaultPath, CliContext context) =>
        !context.Prompt.IsInteractive
        && HookState.Parse(context.Environment.Get(HookState.EnvironmentVariable)).Shell is null
        && TerminalChosen(context) is null
        && !VaultClaim.AppMayHold(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), vaultPath);

    private static int NoStage(CliContext context, string what) =>
        Fail(context, $"{what}, and with no terminal attached and the vault not open in the app keypaste doesn't assume dev, so nothing was started; name a stage with --stage");

    /// <summary>The stage <c>keypaste stage</c> chose in this terminal, or null.</summary>
    private static string? TerminalChosen(CliContext context) =>
        HookState.Parse(context.Environment.Get(HookState.EnvironmentVariable)).Chosen is { } stage && EnvProfileNames.IsValid(stage, out _) ? stage : null;

    /// <summary>The stage a run takes when <c>--stage</c> names none: the one <c>keypaste stage</c> chose in this terminal, else dev.</summary>
    /// <remarks>Any environment can set the hook's state, not only the hook, so it can choose only a stage <c>--stage</c> could, which a protected stage still asks about.</remarks>
    private static string TerminalStage(CliContext context) => TerminalChosen(context) ?? EnvProfileNames.Default;

    /// <summary>The set a reference file makes, refused when a stage-free reference was given no stage.</summary>
    private static bool TryStaged(EnvReferenceDocument file, string label, CliContext context, out RunSet set, out int exit)
    {
        set = null!;
        exit = ExitCode.Success;

        if (file.Lines.FirstOrDefault(fileLine => fileLine.Reference is StageFreeReference) is { } unstaged)
        {
            exit = Fail(
                context,
                $"{OneLine(label)} line {unstaged.Line}: {unstaged.Reference} names no stage, so nothing was started; choose one with --stage <stage>");
            return false;
        }

        set = RunSet.For(file, label);
        return true;
    }

    /// <summary>Reads and checks a reference file, reporting everything wrong with it at once and never a value.</summary>
    private static bool TryRead(string path, string shown, CliContext context, out EnvReferenceDocument document, out int exit)
    {
        document = null!;
        exit = ExitCode.Success;

        if (!DotEnvFile.TryRead(path, out var bytes, out var failure, out var readError))
        {
            switch (failure)
            {
                case DotEnvFileFailure.Missing:
                    context.Stderr.WriteLine($"keypaste run: no file at '{path}'");
                    exit = ExitCode.NotFound;
                    break;

                case DotEnvFileFailure.TooLarge:
                    exit = Fail(context, $"{shown} is larger than a .env file can be");
                    break;

                default:
                    context.Stderr.WriteLine($"keypaste run: could not read '{path}': {readError}");
                    exit = ExitCode.InternalError;
                    break;
            }

            return false;
        }

        if (EnvReferenceFile.TryParse(bytes, out document))
        {
            return true;
        }

        context.Stderr.WriteLine($"keypaste run: {shown} cannot be used, so nothing was started:");

        foreach (var problem in document.Problems.Take(10))
        {
            context.Stderr.WriteLine($"  {EntryNameSanitizer.SanitizeProse(problem.Message, 512).Text}");
        }

        exit = ExitCode.UsageError;
        return false;
    }

    private static EnvResolved Resolve(Vault vault, RunSet set, CliContext context) =>
        set.Named is { } named ? named.Resolve(vault, set.Profile, context.Clock)
            : set.File is { } file ? EnvReferenceResolution.Resolve(vault, file, context.Clock, toPerson: true)
            : EnvResolution.Resolve(vault, set.Project, set.Profile, context.Clock, toPerson: true);

    /// <summary>Asks the process holding the vault for the set, and starts the child only with what it released.</summary>
    /// <remarks>
    /// A Terminal profile can close the window the app's Run opened as soon as this exits, so a refusal there
    /// waits for Return while someone can type in it, keeping the reason on screen (T-42).
    /// </remarks>
    private static int FromSession(
        string vaultPath,
        string? approver,
        RunSet set,
        IReadOnlyList<string> command,
        string? launch,
        CliContext context)
    {
        var (exit, resolved) = Released(vaultPath, approver, set, command, launch, context);

        if (resolved is not null)
        {
            return Start(command, resolved, set, context);
        }

        if (launch is not null && context.Prompt.IsInteractive)
        {
            context.Prompt.ReadLine(_pressReturn);
        }

        return exit;
    }

    /// <summary>Asks the process holding the vault for the set.</summary>
    /// <returns>The set to start with, or the exit code with its reason on stderr.</returns>
    /// <remarks>Every way of not getting the set ends here with a reason; none of them opens the vault.</remarks>
    private static (int Exit, EnvResolved? Loaded) Released(
        string vaultPath,
        string? approver,
        RunSet set,
        IReadOnlyList<string> command,
        string? launch,
        CliContext context)
    {
        string pipe;

        try
        {
            var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
            pipe = ApproverEndpoint.Resolve(
                approver,
                context.Environment.Get(ApproverEndpoint.EnvironmentVariable),
                VaultIdentity.Of(home, vaultPath))!;
        }
        catch (ArgumentException ex)
        {
            return (Fail(context, $"{CliOptions.Approver.Name}: {ex.Message}"), null);
        }

        if (!TryRequest(set, command, vaultPath, launch, context, out var request, out var unaskable))
        {
            return (Fail(context, $"{unaskable}; run without --session"), null);
        }

        var (reply, refusal) = AskAsync(pipe, vaultPath, request, context).GetAwaiter().GetResult();

        return Received(reply, refusal, request, set, vaultPath, context);
    }

    /// <summary>
    /// Asks the app when its claim says it has the vault open and it answers for it unlocked, as
    /// <c>--session</c> asks, and starts the child only with what it released.
    /// </summary>
    /// <returns>The exit code, or null when nothing answers for the vault unlocked or the set is one only the vault opened here resolves.</returns>
    /// <remarks>
    /// The claim is read, never taken, so the holder is asked only where one named itself, and a run with no holder
    /// waits on no endpoint. A holder that answers and refuses ends the run with its reason, as with <c>--session</c>.
    /// </remarks>
    private static int? FromHolder(string vaultPath, RunSet set, IReadOnlyList<string> command, CliContext context, out bool answeredLocked)
    {
        answeredLocked = false;
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        // The name as well as the lock, since a container can hide the lock of an app this run can still ask.
        if (VaultClaim.HolderOf(home, vaultPath)?.Kind is not OwnerKind.DesktopApp && !VaultClaim.AppMayHold(home, vaultPath))
        {
            return null;
        }

        string pipe;

        try
        {
            pipe = ApproverEndpoint.Resolve(null, context.Environment.Get(ApproverEndpoint.EnvironmentVariable), VaultIdentity.Of(home, vaultPath))!;
        }
        catch (ArgumentException ex)
        {
            return Fail(context, $"{ApproverEndpoint.EnvironmentVariable}: {ex.Message}");
        }

        if (!TryRequest(set, command, vaultPath, launch: null, context, out var request, out var unaskable))
        {
            context.Stderr.WriteLine($"keypaste run: the keypaste app can't be asked for this run, so the vault is opened here: {unaskable}");
            return null;
        }

        (var attached, var reply, var refusal, answeredLocked) = AskHolderAsync(pipe, vaultPath, request, context).GetAwaiter().GetResult();

        if (!attached)
        {
            return null;
        }

        var (exit, resolved) = Received(reply, refusal, request, set, vaultPath, context);

        return resolved is null ? exit : Start(command, resolved, set, context);
    }

    /// <summary>
    /// Waits, when the keypaste app has the vault open and locked, for the person to unlock it there, and then asks the app as
    /// <see cref="FromHolder"/> does; a vault left locked refuses the run, and nothing opens the vault or asks for its password here.
    /// </summary>
    /// <remarks>An app that answered as locked, <paramref name="answeredLocked"/>, may listen for the wait only a moment later, so it is given one.</remarks>
    /// <returns>The exit code, or null when no app listens locked on the vault, or the app, once unlocked, cannot be asked for this set.</returns>
    private static int? FromLockedApp(string vaultPath, bool answeredLocked, RunSet set, IReadOnlyList<string> command, CliContext context)
    {
        if (answeredLocked && !LockedVault.SettledAsync(vaultPath, context, CancellationToken.None).GetAwaiter().GetResult())
        {
            context.Refuse($"keypaste run: {NotStarted($"the keypaste app still has {OneLine(vaultPath)}; unlock it there and run this again, or use --no-session to type the password here")}");
            return ExitCode.InternalError;
        }

        var (held, refusal) = LockedVault.WaitAsync(
            vaultPath,
            "run " + string.Join(' ', command),
            $"keypaste run: waiting up to {WaitingToUnlock.Expiry.TotalSeconds:0} s for {OneLine(vaultPath)} to be unlocked in the keypaste app; Ctrl+C stops",
            context,
            CancellationToken.None).GetAwaiter().GetResult();

        if (held is UnlockHoldOutcome.StayedLocked or UnlockHoldOutcome.Refused)
        {
            context.Refuse($"keypaste run: {NotStarted($"the keypaste app has {OneLine(vaultPath)} locked and {Shown(refusal)}; unlock it there and run this again")}");
            return ExitCode.InternalError;
        }

        if (held == UnlockHoldOutcome.StartFailed)
        {
            context.Refuse($"keypaste run: {NotStarted(StartFailed(refusal))}");
            return ExitCode.InternalError;
        }

        if (held == UnlockHoldOutcome.OutOfReach)
        {
            context.Refuse($"keypaste run: {NotStarted(OutOfReach(vaultPath))}");
            return ExitCode.InternalError;
        }

        return held == UnlockHoldOutcome.Unlocked ? FromHolder(vaultPath, set, command, context, out _) : null;
    }

    /// <summary>Why a run that could not reach the app was refused, and the way to type the password here instead, which only the person may choose while the app may have the vault.</summary>
    private static string OutOfReach(string vaultPath) =>
        $"{ApproverEndpoint.OutOfReach}, which may have {OneLine(vaultPath)} open; run this again with --no-session to type the password here";

    /// <summary>Why a run that started keypaste for its vault was refused, and the way to type the password here instead.</summary>
    private static string StartFailed(string reason) =>
        $"{Shown(reason)}; open keypaste and unlock the vault there, or run this again with --no-session to type the password here";

    /// <summary>What the owner's reply comes to: the set to start with, or the exit code with its reason on stderr.</summary>
    private static (int Exit, EnvResolved? Loaded) Received(
        EnvReply? reply, string refusal, EnvRequest request, RunSet set, string vaultPath, CliContext context)
    {
        if (reply is null)
        {
            context.Refuse($"keypaste run: {refusal}");
            return (ExitCode.InternalError, null);
        }

        if (reply.Set.Outcome == EnvOutcome.Resolved
            && !string.Equals(reply.Set.Profile, request.Profile, StringComparison.Ordinal))
        {
            context.Refuse(
                $"keypaste run: the keypaste app with {vaultPath} open released the '{Shown(reply.Set.Profile)}' stage " +
                $"when '{request.Profile}' was asked for, so nothing was started");
            return (ExitCode.InternalError, null);
        }

        if (request.Launch is not null && reply.Set.Outcome == EnvOutcome.Resolved)
        {
            context.Stderr.WriteLine(
                $"keypaste run: starting with {OneLine(request.Project)} ({OneLine(request.Profile)}) as you started it in the keypaste app");
        }

        var answered = set.File is { } named ? EnvReferenceResolution.Named(named, reply.Set) : reply.Set;
        var admitted = Admit(answered, set with { File = null }, reply.Reason, context);

        // A person's Deny, or a rule they set, is told apart from a failure, so a script need not retry it.
        if (admitted.Loaded is null && answered.Outcome == EnvOutcome.Declined && reply.Refusal is { } method && EditLines.IsRefusal(method))
        {
            return (ExitCode.Refused, null);
        }

        return set.File is { } file && admitted.Loaded is { } resolved
            ? Admit(EnvReferenceResolution.Apply(file, resolved, request.Project), set, refusal: null, context)
            : admitted;
    }

    /// <summary>The request a set makes: a project's stage, or a reference file's keys and lines under one stage.</summary>
    /// <returns>False, with why the owner cannot be asked for the set, for one only the vault opened here resolves.</returns>
    private static bool TryRequest(
        RunSet set, IReadOnlyList<string> command, string vaultPath, string? launch, CliContext context, out EnvRequest request, out string unaskable)
    {
        request = new EnvRequest(set.Project, command, context.WorkingDirectory) { Vault = vaultPath, Profile = set.Profile, Launch = launch, UnderAgent = AgentTools.MarkerIn(context.Environment.Get) is not null };
        unaskable = string.Empty;

        if (set.Named is not null)
        {
            unaskable = $"{OneLine(set.Label)} names its project by ID, which only the vault opened here resolves for a file you name";
            return false;
        }

        // The app verifies and resolves from exactly the bytes read here; nothing in the file is read here first.
        if (set.Sealed is { } folder)
        {
            if (folder.Bytes.Length > ApproverWire.MaximumSealedFileBytes)
            {
                unaskable = $"{OneLine(folder.Found.Path)} is larger than the {ApproverWire.MaximumSealedFileBytes / 1024} KiB the keypaste app takes";
                return false;
            }

            request = request with { Folder = folder.Found.Folder, SealedFile = folder.Bytes };
            return true;
        }

        if (set.File is not { } file)
        {
            return true;
        }

        var references = file.Lines.Select(fileLine => fileLine.Reference).Where(reference => reference is not null).ToList();
        var envs = references.OfType<EnvReference>().ToList();

        if (envs.Count != references.Count || envs.Select(env => env.Project).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            unaskable = "item references and several stages need the vault opened directly";
            return false;
        }

        if (envs.Count == 0 || envs.Select(env => env.Profile).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            unaskable = $"{OneLine(set.Label)} names {(envs.Count == 0 ? "no reference" : "several stages, and --stage chooses one")}";
            return false;
        }

        // The owner resolves each key once, so a key the file spells with two IDs, or with and without one, could reach two variables.
        var keys = envs.GroupBy(env => env.Key, StringComparer.Ordinal).ToList();

        if (keys.Any(key => key.Select(env => env.Id).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            unaskable = $"{OneLine(set.Label)} names one variable with different IDs";
            return false;
        }

        var lines = file.Lines
            .Select(fileLine => fileLine.Reference is EnvReference env ? $"{fileLine.Name} ← {env.Key}" : Written(fileLine))
            .ToList();

        request = new EnvRequest(envs[0].Project, command, context.WorkingDirectory)
        {
            Vault = vaultPath,
            Profile = envs[0].Profile,
            Keys = [.. keys.Select(key => key.Key)],
            Ids = [.. keys.Select(key => key.First().Id)],
            FileLines = lines,
            Launch = launch,
            UnderAgent = request.UnderAgent,
        };

        // Measured with a session of the length every owner issues, so a request the framer would
        // refuse is never sent and mistaken for an owner that did not answer.
        if (lines.Count > ApproverWire.MaximumEnvListLength
            || lines.Any(fileLine => fileLine.Length > ApproverWire.MaximumFileLineLength)
            || ApproverProtocol.Encode(request with { Session = VaultOwner.NewSession() }).Length > MessageFramer.MaximumPayloadBytes)
        {
            unaskable = $"{OneLine(set.Label)} is too long for the prompt to show whole";
            return false;
        }

        return true;
    }

    /// <returns>The reply, or null with the reason and what follows from it ready to print.</returns>
    /// <remarks>
    /// Only the app listens where a run carrying a pass asks, and that pass belongs to the unlock that issued it, so a run
    /// finding nothing there is told to press Run again rather than to open the app and unlock.
    /// </remarks>
    private static async Task<(EnvReply? Reply, string Refusal)> AskAsync(
        string pipe,
        string vaultPath,
        EnvRequest request,
        CliContext context)
    {
        using var bound = new CancellationTokenSource(_answerBound);
        LineWaits.Extend(bound);
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        var (client, outOfReach) = await VaultConnection.ConnectAsync(pipe, home, vaultPath, TimeSpan.FromMilliseconds(500), bound.Token);

        if (client is null && ApproverEndpoint.SocketPathProblem(pipe) is { } problem)
        {
            return (null, NotStarted($"keypaste {ApproverEndpoint.OutOfReach}: {problem}"));
        }

        // A run from a terminal waits on the locked app's unlock screen; Run pressed in the app carries a pass its unlock ended, so it does not.
        if (client is null && !outOfReach && request.Launch is null)
        {
            var (held, refusal) = await LockedVault.WaitAsync(
                vaultPath,
                "run " + string.Join(' ', request.Command),
                $"keypaste run: waiting up to {WaitingToUnlock.Expiry.TotalSeconds:0} s for {OneLine(vaultPath)} to be unlocked in the keypaste app; Ctrl+C stops",
                context,
                bound.Token);

            if (held is UnlockHoldOutcome.StayedLocked or UnlockHoldOutcome.Refused)
            {
                return (null, NotStarted($"the keypaste app has {OneLine(vaultPath)} locked and {Shown(refusal)}; unlock it there and run this again"));
            }

            if (held == UnlockHoldOutcome.StartFailed)
            {
                return (null, NotStarted(StartFailed(refusal)));
            }

            outOfReach = held == UnlockHoldOutcome.OutOfReach;

            for (var attempt = 0; held == UnlockHoldOutcome.Unlocked && client is null && attempt < 4; attempt++)
            {
                (client, outOfReach) = await VaultConnection.ConnectAsync(pipe, home, vaultPath, TimeSpan.FromMilliseconds(500), bound.Token);
            }
        }

        await using var connected = client;

        if (client is null && outOfReach)
        {
            return (null, NotStarted(request.Launch is null ? OutOfReach(vaultPath) : ApproverEndpoint.OutOfReach));
        }

        if (client is null)
        {
            return (null, request.Launch is null
                ? NotStarted($"{KeypasteHome.NoApp(context.Environment.Get(KeypasteHome.EnvironmentVariable), $"{OneLine(vaultPath)} unlocked")}; open keypaste and unlock it")
                : "the keypaste app locked or quit before this window could start, so nothing was started. Press Run in the app again.");
        }

        var attached = await client.AttachAsync(new AttachRequest(vaultPath), bound.Token);

        if (attached is not { Attached: true, Session: { } session })
        {
            return (null, NotStarted(attached?.Reason is { } reason ? Shown(reason) : "the keypaste app did not answer"));
        }

        return await ReleaseAsync(client, session, vaultPath, request, context, bound);
    }

    /// <summary>Asks the process whose claim holds the vault, as <see cref="AskAsync"/> does, unless it does not hold it unlocked.</summary>
    /// <returns>Whether the run ends with it, as it holds the vault unlocked or could not be reached, and if so its reply, or null with the reason ready to print; otherwise whether the app answered as locked.</returns>
    /// <remarks>Nothing listening and a locked vault both mean nothing holds it unlocked, as <c>keypaste lock</c> reads them.</remarks>
    private static async Task<(bool Attached, EnvReply? Reply, string Refusal, bool AnsweredLocked)> AskHolderAsync(
        string pipe,
        string vaultPath,
        EnvRequest request,
        CliContext context)
    {
        using var bound = new CancellationTokenSource(_answerBound);
        LineWaits.Extend(bound);

        await using var attachment = await SessionPipe.AttachAsync(pipe, vaultPath, context, bound.Token);

        if (attachment is not { Client: { } client, Session: { } session })
        {
            return attachment switch
            {
                { Refusal: { } refusal } => (true, null, NotStarted(Shown(refusal)), false),
                { OutOfReach: true } => (true, null, NotStarted(OutOfReach(vaultPath)), false),
                _ => (false, null, string.Empty, attachment.Answered),
            };
        }

        var (reply, unanswered) = await ReleaseAsync(client, session, vaultPath, request, context, bound);
        return (true, reply, unanswered, false);
    }

    /// <summary>Sends the request to the attached owner and waits for the person's answer there.</summary>
    private static async Task<(EnvReply? Reply, string Refusal)> ReleaseAsync(
        ApproverClient client,
        string session,
        string vaultPath,
        EnvRequest request,
        CliContext context,
        CancellationTokenSource bound)
    {
        var profiled = !string.Equals(request.Profile, EnvProfileNames.Default, StringComparison.Ordinal)
            || request.Keys is not null
            || request.FileLines is not null;

        if (request is { Launch: null, Folder: { } folder })
        {
            context.Stderr.WriteLine($"keypaste run: asking the keypaste app with {vaultPath} open to release the project of {OneLine(folder)}'s {EnvReferenceFile.FileName}, stage '{request.Profile}'; if it asks, answer in its prompt");
            context.Stderr.Flush();
        }
        else if (request.Launch is null)
        {
            context.Stderr.WriteLine(profiled
                ? $"keypaste run: asking the keypaste app with {vaultPath} open to release '{request.Project}' stage '{request.Profile}'; if it asks, answer in its prompt"
                : $"keypaste run: asking the keypaste app with {vaultPath} open to release '{request.Project}'; if it asks, answer in its prompt");
            context.Stderr.Flush();
        }

        var reply = await client.ReleaseEnvAsync(request with { Session = session }, bound.Token);

        return (reply, NotStarted(bound.IsCancellationRequested ? "no answer came in time" : "the keypaste app did not answer"));
    }

    /// <summary>What a resolved set comes to: the set to start with, or the exit code and a reason on stderr.</summary>
    /// <param name="resolved">The set, however it was resolved.</param>
    /// <param name="set">What was asked for.</param>
    /// <param name="refusal">The owner's words for a refusal, when an owner resolved it.</param>
    /// <param name="context">Where the reason goes.</param>
    private static (int Exit, EnvResolved? Loaded) Admit(
        EnvResolved resolved,
        RunSet set,
        string? refusal,
        CliContext context)
    {
        // Said whether or not the run starts, since the file keeps naming the old name until someone rewrites it.
        foreach (var warning in resolved.Warnings)
        {
            context.Stderr.WriteLine(EntryNameSanitizer.SanitizeProse(
                $"keypaste run: warning: {warning.Name} ({warning.Reference}): {warning.Reason}" +
                (warning.Rewrite is { } rewrite ? $"; write {warning.Name}={rewrite} to name it as it is now" : string.Empty),
                1024).Text);
        }

        switch (resolved.Outcome)
        {
            case EnvOutcome.Resolved:
                break;

            case EnvOutcome.NoProject:
            case EnvOutcome.NoProfile:
                context.Refuse($"keypaste run: {(refusal is null ? resolved.Refusal : Shown(resolved.Refusal))}");
                return (ExitCode.NotFound, null);

            case EnvOutcome.Unusable or EnvOutcome.Invalid when set.File is not null:
                context.Refuse($"keypaste run: {OneLine(set.Label)} cannot be resolved, so nothing was started:");

                foreach (var problem in resolved.Problems)
                {
                    var line = problem.Key.Length == 0 ? problem.Reason : $"{problem.Key} {problem.Reason}";
                    context.Stderr.WriteLine($"  {EntryNameSanitizer.SanitizeProse(line, 512).Text}");
                }

                return (ExitCode.InternalError, null);

            case EnvOutcome.Unusable:
                context.Refuse(
                    $"keypaste run: '{set.Project}/{set.Profile}' cannot be used, so nothing was started:");

                foreach (var problem in resolved.Problems)
                {
                    context.Stderr.WriteLine($"  {ProblemLine(problem)}");
                }

                context.Stderr.WriteLine("Fix or remove them in KeePassXC or the app, then run again.");
                return (ExitCode.InternalError, null);

            default:
                context.Refuse(refusal is { Length: > 0 }
                    ? $"keypaste run: {Shown(refusal)}, so nothing was started"
                    : $"keypaste run: {resolved.Refusal}");
                return (ExitCode.InternalError, null);
        }

        if (EnvironmentMerge.OverridesPath(resolved.Variables))
        {
            context.Stderr.WriteLine(
                $"warning: '{OneLine(set.Label)}' defines PATH; the command itself is still resolved against yours");
        }

        return (ExitCode.Success, resolved);
    }

    /// <summary>Starts the child and reports its exit code as keypaste's own.</summary>
    private static int Start(
        IReadOnlyList<string> command,
        EnvResolved resolved,
        RunSet set,
        CliContext context)
    {
        if (context.ConsoleStyle.IsTerminal(context.Stderr))
        {
            Summarize(resolved, set, context);
        }

        if (resolved.Lacks.Count > 0)
        {
            context.Stderr.WriteLine(context.ConsoleStyle.Paint(
                context.Stderr,
                Tone.Warn,
                $"keypaste run: warning: {OneLine(resolved.Profile)} lacks {OneLine(string.Join(", ", resolved.Lacks))}, so {OneLine(command[0])} starts without {(resolved.Lacks.Count == 1 ? "it" : "them")}"));
        }

        if (LaunchSettings.Overridden(command, resolved.Variables, context.WorkingDirectory) is { Count: > 0 } overridden)
        {
            context.Stderr.WriteLine(context.ConsoleStyle.Paint(
                context.Stderr,
                Tone.Warn,
                $"keypaste run: warning: dotnet run takes {OneLine(string.Join(", ", overridden))} from Properties/launchSettings.json, not from keypaste; add --no-launch-profile to use keypaste's"));
        }

        // Everything keypaste has to say is said before the child owns the console, so a warning
        // does not land in the middle of the child's output.
        context.Stderr.Flush();

        if (!RunProgram.TryTarget(command, context.WorkingDirectory, context.Environment.Get("PATH"), context.Environment.Get("PATHEXT"), out var target, out var unsafeArgument))
        {
            context.Refuse($"keypaste run: {OneLine(command[0])} {unsafeArgument}, so nothing was started");
            return ExitCode.CommandNotExecutable;
        }

        var result = EnvLaunch.Start(
            resolved,
            target,
            Inherited(context),
            context.ProcessLauncher);

        switch (result.Outcome)
        {
            case ChildOutcome.Exited:
                return result.ExitCode;

            case ChildOutcome.Interrupted:
                context.Stderr.WriteLine($"keypaste run: {result.Error}, so nothing was started");
                return result.ExitCode;

            case ChildOutcome.NotFound:
                context.Refuse($"keypaste run: {result.Error}");
                return ExitCode.CommandNotFound;

            case ChildOutcome.NotExecutable:
                context.Refuse($"keypaste run: {result.Error}");
                return ExitCode.CommandNotExecutable;

            default:
                context.Refuse($"keypaste run: {result.Error}");
                return ExitCode.InternalError;
        }
    }

    /// <summary>
    /// The environment a child inherits: this process's as it was before the shell hook loaded any stage into it, less a launch pass, which
    /// belongs to the one run it was issued for.
    /// </summary>
    internal static Dictionary<string, string> Inherited(CliContext context)
    {
        var parent = HookState.Undone(context.Environment.All());
        parent.Remove(LaunchPasses.EnvironmentVariable);
        return parent;
    }

    /// <summary>What was injected and where each value came from: names and references, and a literal's own text.</summary>
    private static void Summarize(EnvResolved resolved, RunSet set, CliContext context)
    {
        var style = context.ConsoleStyle;
        var writer = context.Stderr;
        var done = style.Paint(writer, Tone.Success, style.Glyph(writer, Mark.Done));

        var rows = set.File is { } file
            ? file.Lines
            : resolved.Variables.Select(variable => new ReferenceLine(variable.Key, new EnvReference(resolved.Project, resolved.Profile, variable.Key), null, 0));

        writer.WriteLine($"  resolving {OneLine(set.Label)}  {style.Paint(writer, Tone.Muted, "stage")} {OneLine(resolved.Profile)}");

        var references = 0;

        foreach (var row in rows)
        {
            if (row.Reference is null)
            {
                writer.WriteLine($"  {style.Paint(writer, Tone.Accent, "=")} {Literal(row)}");
            }
            else if (++references <= _shownReferences)
            {
                writer.WriteLine($"  {done} {OneLine(row.Name).PadRight(_nameColumn - 1)} {style.Paint(writer, Tone.Muted, OneLine(Place(row.Reference)))}{Moved(resolved, row)}");
            }
        }

        if (references > _shownReferences)
        {
            writer.WriteLine($"  + {references - _shownReferences} more");
        }

        writer.WriteLine($"  {resolved.Variables.Count} injected {style.Glyph(writer, Mark.Dot)} nothing written to disk");
    }

    /// <summary>
    /// The variable a line's reference released when its ID followed it to another name than the line spells, as the app's prompt
    /// shows it, so the listing never names a variable other than the one injected; empty otherwise.
    /// </summary>
    private static string Moved(EnvResolved resolved, ReferenceLine row) =>
        row.Reference is EnvReference env
        && resolved.SourceOf(row.Name) is { } source
        && !string.Equals(source.Field, env.Key, StringComparison.Ordinal)
            ? $" {OneLine(EnvReleasePrompt.Moved(env.Key, source.Field))}"
            : string.Empty;

    /// <summary>Where a reference points, without the key or field it names.</summary>
    private static string Place(KpReference reference)
    {
        var text = reference.ToString();
        var fragment = text.IndexOf('#', StringComparison.Ordinal);
        var path = fragment < 0 ? text : text[..fragment];
        var place = path[..path.LastIndexOf('/')];

        return place.Length > KpReferences.Scheme.Length ? place : KpReferences.Scheme + "/";
    }

    /// <summary>One variable a set refuses: its name, then why, with the entry paths and a placeholder's braces kept.</summary>
    internal static string ProblemLine(EnvProblem problem) =>
        $"{EntryNameSanitizer.Sanitize(problem.Key).Text} {DisplayTextSanitizer.Sanitize(problem.Reason.Replace('\n', '\0'), 512).Text}";

    /// <summary>A literal line as the child gets it.</summary>
    private static string Written(ReferenceLine line) => $"{line.Name}={line.Literal}";

    private static string Literal(ReferenceLine line) => OneLine(Written(line));

    /// <summary>→ where the writer is Unicode, else <c>-&gt;</c>: a legacy console code page writes a control character for it.</summary>
    private static string Arrow(TextWriter writer) => writer.Encoding.CodePage is 65001 or 1200 or 1201 ? "→" : "->";

    /// <summary>Another process's words, made safe for this terminal.</summary>
    private static string Shown(string text) => EntryNameSanitizer.SanitizeProse(text, 512).Text;

    private static string NotStarted(string reason) => $"{reason}, so nothing was started";

    /// <summary>A path or a file's literal as written, on one line, with nothing that draws anything else.</summary>
    internal static string OneLine(string text) =>
        DisplayTextSanitizer.Sanitize(text.Replace('\n', '\0').Replace('\t', '\0'), 1024).Text;

    private static int Fail(CliContext context, string message)
    {
        context.Refuse($"keypaste run: {message}");
        return ExitCode.UsageError;
    }

    /// <summary>What a run injects: one stage of a project, or a reference file.</summary>
    /// <param name="Project">The project, or what the file names instead.</param>
    /// <param name="Profile">The stage, or <c>mixed</c> for a file naming several.</param>
    /// <param name="File">The reference file, or null in project mode.</param>
    /// <param name="Label">How the output names the set: the project, or the file as given.</param>
    private sealed record RunSet(string Project, string Profile, EnvReferenceDocument? File, string Label)
    {
        /// <summary>The folder's sealed file, read and not yet verified, or null outside a sealed folder.</summary>
        internal SealedFolder? Sealed { get; init; }

        /// <summary>A file with a project line that the person named with <c>--env-file</c>, or null.</summary>
        internal NamedEnvFile? Named { get; init; }

        internal static RunSet For(EnvReferenceDocument file, string label)
        {
            var references = file.Lines.Select(line => line.Reference).Where(reference => reference is not null).ToList();
            var envs = references.OfType<EnvReference>().ToList();
            var named = envs.Select(env => env.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var profiles = envs.Select(env => env.Profile).Distinct(StringComparer.Ordinal).ToList();

            if (envs.Count != references.Count)
            {
                named.Add("vault items");
            }

            return new RunSet(
                named.Count == 0 ? "(none)" : string.Join(", ", named),
                profiles.Count == 1 ? profiles[0] : EnvReferenceResolution.MixedProfile,
                file,
                label);
        }
    }
}
