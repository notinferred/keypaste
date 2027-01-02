using System.Globalization;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Launch;
using Keypaste.Messages.Requests;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// Runs one command under the rules for its keys (docs/security-model.md law 2).
/// The command can disclose its environment even when its output is filtered (THREATS.md T-35).
/// </summary>
internal sealed class RunTool(ServerOptions options, BridgeVaults vaults, AuditLog audit) : RequestTool(options, vaults, audit)
{
    private readonly Lock _lock = new();
    private Going? _going;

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
            arguments.Number("timeout") ?? arguments.Number("timeout_seconds"));

        return new RunAsk(this, asker, run, unreadable);
    }

    private bool TryEnter(string run, out Going going)
    {
        lock (_lock)
        {
            going = _going ??= new Going(run);

            if (going.Run != run || going.IsStarted)
            {
                return false;
            }

            going.Calls++;
            return true;
        }
    }

    private bool TryStart(Going going)
    {
        lock (_lock)
        {
            return !going.IsStarted && (going.IsStarted = true);
        }
    }

    private void Leave(Going going)
    {
        lock (_lock)
        {
            if (--going.Calls == 0)
            {
                _going = null;
            }
        }
    }

    // The run going on, with the calls that wait for it.
    private sealed class Going(string run)
    {
        internal string Run => run;

        internal int Calls { get; set; }

        internal bool IsStarted { get; set; }
    }

    private sealed class RunAsk : AgentRequest
    {
        private readonly RunTool _tool;
        private readonly Asker _asker;
        private readonly RunArguments _run;
        private readonly int _limit;
        private readonly Dictionary<string, string?> _inherited = [];
        private readonly string _directory = string.Empty;
        private readonly string? _program;
        private IReadOnlyList<string>? _entries;

        internal RunAsk(RunTool tool, Asker asker, RunArguments run, CredentialRequestProblem? unreadable)
        {
            _limit = run.TimeoutSeconds ?? RunRequestRules.DefaultTimeoutSeconds;
            (_tool, _asker, _run) = (tool, asker, run with { TimeoutSeconds = _limit });

            if ((unreadable ?? RunRequestRules.Check(_run)) is { } problem)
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

        internal override async ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken)
        {
            // Taken now or refused now: a second run is never queued behind one that may be waiting on a person. A repeat of that one goes through, to join it.
            if (!_tool.TryEnter(Same(route), out var going))
            {
                return Busy;
            }

            try
            {
                return await RunAsync(route, going, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _tool.Leave(going);
            }
        }

        private static Verdict Busy => new(AuditMethod.Busy, "another run is still going on this connection", ToolText.RunBusy);

        // Everything of the run but its reason, which a repeat may word anew.
        private string Same(VaultRoute route) => string.Join('\0', [
            route.Vault?.LockedAppName, _directory, _program, _run.Project, _run.Profile, _limit.ToString(CultureInfo.InvariantCulture), .. _run.Command,
            .. _run.Keys ?? [], .. (_run.References ?? []).Select(reference => $"{reference.Name}={reference.Reference}"),
        ]);

        internal override AuditRecord Line(Verdict verdict, string? vaultKey) =>
            RequestRecords.Run(_asker.Client, _run, _program, AuditDecision.Denied, verdict.Method, verdict.Reason, _entries, _asker.Exposure, verdict.Session, vaultKey);

        private async ValueTask<Verdict> RunAsync(VaultRoute route, Going going, CancellationToken cancellationToken)
        {
            var located = await LocatedAsync(route, cancellationToken).ConfigureAwait(false);

            if (located.Refusal is { } unlocated)
            {
                return unlocated;
            }

            var exchange = await route.Connection.RunAsync(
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
                    TimeoutSeconds = _limit,
                    Exposure = _asker.Exposure,
                    ClientName = _asker.Client.Name,
                    ClientVersion = _asker.Client.Version,
                    ClientLabel = _asker.Options.ClientLabel,
                    Waits = _asker.Waits,
                },
                cancellationToken).ConfigureAwait(false);

            try
            {
                return await AnsweredAsync(route, exchange, going, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Asked by now, unless the command never came to its start.
                if (exchange.HandOver is { } handOver)
                {
                    await handOver.DropAsync().ConfigureAwait(false);
                }
            }
        }

        private async ValueTask<Verdict> AnsweredAsync(VaultRoute route, Exchange<RunReply> exchange, Going going, CancellationToken cancellationToken)
        {
            var (reply, outcome, refusal) = exchange;
            _entries = reply?.Entries;

            if (Unanswered(route, outcome, refusal, reply is null ? null : (reply.Recorded, reply.Session), keepsLate: false, cancellationToken) is { } unanswered)
            {
                return unanswered.Method == AuditMethod.Failed && unanswered.Refusal is null ? unanswered with { Refusal = ToolText.RunUnanswered } : unanswered;
            }

            var answered = new Verdict(reply!.Method, reply.Reason, Session: reply.Session) { AppOwnsLine = true };

            if (reply.Set.Outcome != EnvOutcome.Resolved)
            {
                return answered with { Refusal = reply.Method is AuditMethod.InvalidRequest or AuditMethod.OutOfScope && _asker.Options.ClientLabel is not null ? await VaultNames.MissingAsync(route, [.. Keys], cancellationToken).ConfigureAwait(false) : null };
            }

            if (exchange.HandOver is not { } handOver)
            {
                return answered with { Method = AuditMethod.Failed, Reason = "the app gave values with no way to ask about them again", AppOwnsLine = false };
            }

            // Two let through at once still run one at a time. The owner's line says this one was released, so this bridge's says it never ran.
            if (!_tool.TryStart(going))
            {
                return Busy with { Session = reply.Session };
            }

            return await LaunchAsync(reply, handOver, answered, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The references with each handle replaced by where its item is now, which the owner reads.</summary>
        private async ValueTask<(IReadOnlyList<RunReference>? References, Verdict? Refusal)> LocatedAsync(VaultRoute route, CancellationToken cancellationToken)
        {
            List<string> handles = [.. Items.Where(EntryHandle.LooksLikeHandle).Distinct(StringComparer.Ordinal)];

            if (handles.Count == 0)
            {
                return (_run.References, null);
            }

            var (names, refusal) = await VaultNames.NamesAsync(route, handles, cancellationToken).ConfigureAwait(false);

            return refusal is not null ? (null, refusal) : (
                [
                    .. _run.References!.Select(reference => reference.Parsed is EntryReference named && names.TryGetValue(BridgeVaults.PathOf(named.Entry), out var name)
                        ? new RunReference(reference.Name, KpReferences.For(name, named.Field))
                        : reference),
                ], null);
        }

        private async ValueTask<Verdict> LaunchAsync(RunReply released, HandOver handOver, Verdict answered, CancellationToken cancellationToken)
        {
            // The owner's approved line stands for whatever starts nothing here, since the values reached this process.
            Verdict Told(CallToolResult result) => answered with { Answer = result };

            var set = released.Set;

            // The owner checked this before it recorded the release; checked again before anything starts, so a reply naming other keys never runs.
            if (!RunRequestRules.Answers(_run, set.Keys))
            {
                return Told(ToolResults.Refuse(ToolText.RunMismatched));
            }

            // A file variable is served from memory until the command ends, and a file that cannot be served starts nothing (law 7).
            if (!ServedFiles.TryServe(set.Variables, out var served, out var unserved))
            {
                return Told(ToolResults.Refuse(ToolText.RunNotStarted(_program!, unserved)));
            }

            CapturedResult result;

            using (served)
            {
                var environment = EnvironmentMerge.Build(
                    _inherited
                        .Where(pair => !pair.Key.StartsWith("KEYPASTE_", StringComparison.OrdinalIgnoreCase))
                        .ToDictionary(pair => pair.Key, pair => pair.Value!, EnvironmentMerge.Comparer),
                    served.Over(set.Variables),
                    released.LeftOut);

                var start = new ChildStart(_program!, [.. _run.Command.Skip(1)], environment, _directory);

                // The last check before the command has the values, with nothing waited for between it and the start.
                if (await handOver.AskAsync(cancellationToken).ConfigureAwait(false) is not { Allowed: true } and var said)
                {
                    if (said is null)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    return answered.NotGiven(said, "the command was never started");
                }

                result = await CapturedLaunch.RunAsync(
                    start,
                    CaptureLimits.Default,
                    TimeSpan.FromSeconds(_limit),
                    cancellationToken).ConfigureAwait(false);

                if (served.Failure is { } failure)
                {
                    return Told(ToolResults.Refuse(ToolText.RunFileStopped(_program!, failure)));
                }
            }

            if (result.Outcome != ChildOutcome.Exited)
            {
                return Told(ToolResults.Refuse(ToolText.RunNotStarted(_program!, result.Error)));
            }

            var scrubber = OutputScrubber.For(set.ScrubbedFromOutput);

            return Told(ToolResults.Ran(released, result.ExitCode, _limit, scrubber.Scrub(result.Stdout), scrubber.Scrub(result.Stderr)));
        }
    }
}
