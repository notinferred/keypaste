using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Launch;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// The tool an agent runs one command with, secrets in its environment: a person approves the exact program, command line, directory and
/// names, and the values reach the command and never the agent (SECURITY.md law 2).
/// </summary>
internal sealed class RunTool(ServerOptions options, BridgeVaults vaults, AuditLog audit) : RequestTool(options, vaults, audit)
{
    private int _running;

    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToolText.RunToolName,
        Title = "Run a command with secrets",
        Description = ToolText.RunDescription,
        InputSchema = ToolSchemas.Run(vaults.Several),

        // Honest: it runs a program the agent names, which can change anything and reach anything.
        Annotations = new ToolAnnotations { ReadOnlyHint = false, DestructiveHint = true, IdempotentHint = false, OpenWorldHint = true },
    };

    /// <inheritdoc/>
    protected override AgentRequest Read(ToolArguments arguments, Asker asker)
    {
        CredentialRequestProblem? unreadable = null;
        List<RunReference>? references = null;

        if (arguments.Map("env") is { } env)
        {
            references = [];

            foreach (var (name, id) in env)
            {
                if (!KeyAddress.TryRead(id, out var address, out var rule))
                {
                    unreadable ??= new("env", rule);
                }

                // An item's handle stands as a path until its vault says which item it is.
                references.Add(new RunReference(name, address is { Key: null, Item: var item, Field: var field } ? KpReferences.For(EntryName.Parse(item), field) : id));
            }
        }

        // 1.0's names for the two are read too, since this tool kept its own name.
        var run = new RunArguments(
            arguments.Texts("command") ?? [],
            arguments.Text("directory") ?? string.Empty,
            arguments.Text("project"),
            arguments.Text("environment", earlier: "profile"),
            arguments.Texts("keys"),
            references,
            arguments.Text("reason") ?? string.Empty,
            arguments.Number("timeout") ?? arguments.Number("timeout_seconds") ?? RunRequestRules.DefaultTimeoutSeconds);

        return new RunAsk(this, asker, run, unreadable);
    }

    private sealed class RunAsk : AgentRequest
    {
        private readonly RunTool _tool;
        private readonly Asker _asker;
        private readonly RunArguments _run;
        private readonly Dictionary<string, string?> _inherited = [];
        private readonly string _directory = string.Empty;
        private readonly string? _program;
        private IReadOnlyList<string>? _entries;

        internal RunAsk(RunTool tool, Asker asker, RunArguments run, CredentialRequestProblem? unreadable)
        {
            (_tool, _asker, _run) = (tool, asker, run);

            if ((unreadable ?? RunRequestRules.Check(run)) is { } problem)
            {
                Problem = problem;
                return;
            }

            if (!RunProgram.TryResolveDirectory(run.Directory, out var directory, out _))
            {
                Problem = new("directory", "must be an existing directory");
                return;
            }

            _directory = directory;
            _inherited = new(EnvironmentMerge.Inherited()!, EnvironmentMerge.Comparer);

            if (!RunProgram.TryResolve(run.Command[0], _directory, _inherited.GetValueOrDefault("PATH"), _inherited.GetValueOrDefault("PATHEXT"), out var program, out _))
            {
                Problem = new("command", "must name a program on PATH, or a path to one relative to directory");
                return;
            }

            _program = program;
            Problem = RunRequestRules.CheckProgram(program, run.Command);
        }

        internal override CredentialRequestProblem? Problem { get; }

        internal override IReadOnlyList<string> Items => [.. Named.Select(named => BridgeVaults.PathOf(named.Entry))];

        internal override IReadOnlyList<string> Projects =>
            [.. new[] { _run.Project }.Concat(Keys.Select(key => key.Project)).OfType<string>().Distinct(StringComparer.Ordinal)];

        private IEnumerable<EntryReference> Named => (_run.References ?? []).Select(reference => reference.Parsed).OfType<EntryReference>();

        /// <summary>Every key of a project the run names, whichever way it names it.</summary>
        private IEnumerable<EnvReference> Keys => _run.Project is { } project
            ? (_run.Keys ?? []).Select(key => new EnvReference(project, _run.Profile ?? EnvProfileNames.Default, key))
            : (_run.References ?? []).Select(reference => reference.Parsed).OfType<EnvReference>();

        // A project's key names a set whose items only the owner can find, so the owner applies the exposure to each one.
        internal override bool IsInView(EntryExposure exposure) =>
            Named.All(named => EntryHandle.LooksLikeHandle(BridgeVaults.PathOf(named.Entry)) || exposure.MayPermit(named.Entry, named.Field));

        internal override async ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken)
        {
            // Taken now or refused now: a second run is never queued behind one that may be waiting on a person.
            if (Interlocked.CompareExchange(ref _tool._running, 1, 0) != 0)
            {
                return new Verdict(AuditMethod.Busy, "another run is still going on this connection", ToolText.RunBusy);
            }

            try
            {
                return await RunAsync(route, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _tool._running, 0);
            }
        }

        internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
            RequestRecords.Run(_asker.Client, _run, _program, AuditDecision.Denied, verdict.Method, verdict.Reason, _entries, _asker.Exposure, verdict.Session, vaultKey);

        private async ValueTask<Verdict> RunAsync(VaultRoute route, CancellationToken cancellationToken)
        {
            var located = await LocatedAsync(route, cancellationToken).ConfigureAwait(false);

            if (located.Refusal is { } unlocated)
            {
                return unlocated;
            }

            var (reply, outcome, refusal) = await route.Connection.RunAsync(
                new RunRequest
                {
                    Program = _program!,
                    Command = _run.Command,
                    Directory = _directory,
                    Project = _run.Project,
                    Profile = _run.Profile ?? EnvProfileNames.Default,
                    Keys = _run.Keys,
                    References = located.References,
                    Reason = _run.Reason,
                    Exposure = _asker.Exposure,
                    ClientName = _asker.Client.Name,
                    ClientVersion = _asker.Client.Version,
                    ClientLabel = _asker.Options.ClientLabel,
                    Waits = _asker.Waits,
                },
                cancellationToken).ConfigureAwait(false);

            _entries = reply?.Entries;

            if (Unanswered(route, outcome, refusal, reply is null ? null : (reply.Recorded, reply.Session), keepsLate: false, cancellationToken) is { } unanswered)
            {
                return unanswered.Method == AuditMethod.Failed && unanswered.Refusal is null ? unanswered with { Refusal = ToolText.RunUnanswered } : unanswered;
            }

            var answered = new Verdict(reply!.Method, reply.Reason, Session: reply.Session) { AppOwnsLine = true };

            if (reply.Set.Outcome != EnvOutcome.Resolved)
            {
                return answered with { Refusal = reply.Method is AuditMethod.InvalidRequest or AuditMethod.OutOfScope ? await VaultNames.MissingAsync(route, [.. Keys], _asker.Options.Exposure, cancellationToken).ConfigureAwait(false) : null };
            }

            // From here the owner's approved line stands whatever happens: the values reached this process.
            return answered with { Answer = await LaunchAsync(reply, cancellationToken).ConfigureAwait(false) };
        }

        /// <summary>The references with each handle replaced by where its item is now, which the owner reads.</summary>
        private async ValueTask<(IReadOnlyList<RunReference>? References, Verdict? Refusal)> LocatedAsync(VaultRoute route, CancellationToken cancellationToken)
        {
            List<string> handles = [.. Items.Where(EntryHandle.LooksLikeHandle).Distinct(StringComparer.Ordinal)];

            if (handles.Count == 0)
            {
                return (_run.References, null);
            }

            var (names, refusal) = await VaultNames.NamesAsync(route, handles, _asker.Options.Exposure, cancellationToken).ConfigureAwait(false);

            return refusal is not null ? (null, refusal) : (
                [
                    .. _run.References!.Select(reference => reference.Parsed is EntryReference named && names.TryGetValue(BridgeVaults.PathOf(named.Entry), out var name)
                        ? new RunReference(reference.Name, KpReferences.For(name, named.Field))
                        : reference),
                ], null);
        }

        private async ValueTask<CallToolResult> LaunchAsync(RunReply released, CancellationToken cancellationToken)
        {
            var set = released.Set;

            // The owner checked this before it recorded the release; checked again before anything starts, so a reply naming other keys never runs.
            if (!RunRequestRules.Answers(_run, set.Keys))
            {
                return ToolResults.Refuse(ToolText.RunMismatched);
            }

            // A file variable is served from memory until the command ends, and a file that cannot be served starts nothing (law 7).
            if (!ServedFiles.TryServe(set.Variables, out var served, out var unserved))
            {
                return ToolResults.Refuse(ToolText.RunNotStarted(_program!, unserved));
            }

            CapturedResult result;

            using (served)
            {
                var environment = EnvironmentMerge.Build(
                    _inherited
                        .Where(pair => !pair.Key.StartsWith("KEYPASTE_", StringComparison.OrdinalIgnoreCase))
                        .ToDictionary(pair => pair.Key, pair => pair.Value!, EnvironmentMerge.Comparer),
                    served.Over(set.Variables));

                result = await CapturedLaunch.RunAsync(
                    new ChildStart(_program!, [.. _run.Command.Skip(1)], environment, _directory),
                    CaptureLimits.Default,
                    TimeSpan.FromSeconds(_run.TimeoutSeconds),
                    cancellationToken).ConfigureAwait(false);

                if (served.Failure is { } failure)
                {
                    return ToolResults.Refuse(ToolText.RunFileStopped(_program!, failure));
                }
            }

            if (result.Outcome != ChildOutcome.Exited)
            {
                return ToolResults.Refuse(ToolText.RunNotStarted(_program!, result.Error));
            }

            var scrubber = OutputScrubber.For(set.ScrubbedFromOutput);

            return ToolResults.Ran(released, result.ExitCode, _run.TimeoutSeconds, scrubber.Scrub(result.Stdout), scrubber.Scrub(result.Stderr));
        }
    }
}
