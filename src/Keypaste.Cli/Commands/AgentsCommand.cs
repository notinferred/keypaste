using System.CommandLine;
using System.Text;
using System.Text.Json;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste agents</c>: lists the rules Every agent follows on this computer, then each agent's own exceptions and the answers
/// kept for it; <c>set</c> turns an agent's run on or off, sets its own rule for a field type, or turns Every agent's run on or
/// off; <c>forget</c> forgets a kept Always allow or pick; <c>rm</c> forgets an agent.
/// </summary>
/// <remarks>
/// The rules live in the vault's file under the keypaste home, sealed with a key the vault holds, so a change goes to the
/// process holding the vault, which makes and seals it. A terminal proves no person agreed, so a change that would loosen what an
/// agent gets (<see cref="AgentRules.LoosenedBy(Keypaste.Core.Requests.RulesChangeKind, string, string)"/>), such as a run turned on, a Block made Ask, or removing an agent whose own rules
/// are stricter than Every agent's, is made only once the person allows it there, and a set or a forget never releases more unasked
/// (<see cref="AgentRules.Narrowing"/>, <see cref="AgentRules.ForgettingKey"/>). With nothing holding the vault only a change
/// that gives less can be made, and it is written unsealed, which leaves every agent at the defaults until the person starts the rules over; sealed rules are left as they are.
/// </remarks>
internal static class AgentsCommand
{
    private const string _verb = "keypaste agents";
    private const string _noAnswer = "the keypaste app did not answer; it may be older than this keypaste";

    private static readonly TimeSpan _changeBound = TimeSpan.FromSeconds(10);

    private static readonly Option<bool> _every = Syntax.Flag("--every", "only the rules every agent follows");
    private static readonly Option<bool> _everySet = Syntax.Flag("--every", "change Every agent's run, which the app asks you to confirm before it takes effect");
    private static readonly Argument<string?> _agentNamed = Syntax.Optional("agent", "the agent, as `keypaste agents` lists it");
    private static readonly Argument<string?> _rule = Syntax.Optional("rule", $"<type>={AgentRuleTarget.Rules}: its own rule for a type, such as secret, note, otp or setup-key");
    private static readonly Argument<string> _agent = Syntax.Operand("agent", "the agent, as `keypaste agents` lists it");
    private static readonly Argument<string> _key = Syntax.Operand("key", "the key `keypaste agents` lists beside the answer");
    private static readonly Option<string> _run = Syntax.Value("--run", "on|off", "whether it may ask to run commands, each run asked");

    internal static CliVerb Command { get; } = new(
        "agents",
        "list the rules agents follow, and change them\n\n"
            + "lists the rules every agent's request to the vault is decided by on this computer, kept for each vault: first what "
            + "Every agent gets, then each agent's own exceptions and what is always allowed or blocked for it. set turns an "
            + "agent's run on or off, or sets its rule for a field type to ask, block or every, which removes it so a broader rule or the type's default decides; forget forgets an "
            + "Always allow or pick; rm forgets an agent. each run is still asked; an Allow, and removing an Always block, are made "
            + "in the app, and a change that would give an agent more, such as turning a run on or a block to ask, is confirmed there.",
        List)
    {
        new CliVerb("ls", "list Every agent's rules, then each agent's", List) { _every, CliOptions.Json, CliOptions.Vault },
        new CliVerb("set", "turn an agent's run on or off or set its rule for a field type, or turn Every agent's run on or off", Set)
        {
            _agentNamed, _rule, _everySet, _run, CliOptions.Vault, CliOptions.Approver,
        },
        new CliVerb("forget", "forget one Always allow or pick kept for an agent", Forget) { _agent, _key, CliOptions.Vault, CliOptions.Approver },
        new CliVerb("rm", "forget an agent, its own rules and what was kept for it; the app asks you first if that gives it more", Remove) { _agent, CliOptions.Vault, CliOptions.Approver },
        new CliVerb("start-over", "start this vault's rules over while keypaste isn't using them; the app asks you first and the old file is kept", StartOver) { CliOptions.Vault, CliOptions.Approver },
        _every, CliOptions.Json, CliOptions.Vault,
    };

    private static int Set(ParseResult line, CliContext context)
    {
        var verb = $"{_verb} set";
        var run = line.GetValue(_run);
        var rule = line.GetValue(_rule);

        if (run is not (null or "on" or "off"))
        {
            return Usage(context, verb, "--run is on or off");
        }

        if (line.GetValue(_everySet))
        {
            if (line.GetValue(_agentNamed) is not null || run is null)
            {
                return Usage(context, verb, "--every takes --run on or off and no agent; Every agent's rules for each type are set in the app");
            }

            return Change(line, context, verb, string.Empty, run == "on" ? RulesChangeKind.EveryRunOn : RulesChangeKind.EveryRunOff, string.Empty);
        }

        if (line.GetValue(_agentNamed) is not { } agent)
        {
            return Usage(context, verb, "name the agent to change, or give --every");
        }

        if ((run is null) == (rule is null))
        {
            return Usage(context, verb, $"give --run on, --run off or one <value>={AgentRuleTarget.Rules}");
        }

        if (rule is not null && !AgentRuleTarget.TryParse(rule, out _, out _))
        {
            return Usage(context, verb, $"a rule is a type and {AgentRuleTarget.Rules}, such as secret=block; types: {string.Join(", ", RuledType.All.Select(type => type.Token))}");
        }

        return rule is not null
            ? Change(line, context, verb, agent, RulesChangeKind.Set, rule)
            : Change(line, context, verb, agent, run == "on" ? RulesChangeKind.RunOn : RulesChangeKind.RunOff, string.Empty);
    }

    private static int StartOver(ParseResult line, CliContext context)
    {
        const string verb = $"{_verb} start-over";

        if (!VaultLocator.TryResolve(line, context.Environment, out _, out var locateError))
        {
            return Usage(context, verb, locateError);
        }

        if (OwnerAsync(line, verb, "Every agent", new RulesChangeRequest(string.Empty, RulesChangeKind.StartOver), "rules started over; the old file is kept", asks: true, context).GetAwaiter().GetResult() is { } answered)
        {
            return answered;
        }

        context.Refuse(
            $"{verb}: {KeypasteHome.NoApp(context.Environment.Get(KeypasteHome.EnvironmentVariable), "the vault unlocked")}, and only the app can seal new rules. "
            + "Unlock the vault in the keypaste app, then run this again.");
        return ExitCode.InternalError;
    }

    private static int Forget(ParseResult line, CliContext context) =>
        Change(line, context, $"{_verb} forget", line.GetValue(_agent)!, RulesChangeKind.Forget, line.GetValue(_key)!);

    private static int Remove(ParseResult line, CliContext context) =>
        Change(line, context, $"{_verb} rm", line.GetValue(_agent)!, RulesChangeKind.Remove, string.Empty);

    /// <summary>Makes one change through the process holding the vault, or, when nothing holds it and the change gives less, here, unsealed.</summary>
    /// <param name="line">The parsed line.</param>
    /// <param name="context">Where it runs.</param>
    /// <param name="verb">The command, for its messages.</param>
    /// <param name="agent">The agent, or empty for Every agent.</param>
    /// <param name="kind">What changes.</param>
    /// <param name="target">A set's rule or a forget's key, otherwise empty.</param>
    private static int Change(ParseResult line, CliContext context, string verb, string agent, RulesChangeKind kind, string target)
    {
        var every = kind is RulesChangeKind.EveryRunOn or RulesChangeKind.EveryRunOff;

        if (!every && !AgentNames.IsNamed(agent))
        {
            return Usage(context, verb, $"an agent's name is 1 to {AgentNames.MaximumLength} characters with no quote, backslash, slash or control character");
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var vaultPath, out var locateError))
        {
            return Usage(context, verb, locateError);
        }

        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var file = AgentRulesFile.For(home, VaultIdentity.Of(home, vaultPath));

        if (!file.TryRead(out var rules, out var problem))
        {
            return Malformed(context, verb, problem);
        }

        if (kind == RulesChangeKind.Remove && !rules.Agents.Any(known => string.Equals(known.Name, agent, StringComparison.Ordinal)))
        {
            context.Refuse($"{verb}: this computer knows no agent named {Shown(agent)}, so nothing was removed");
            return ExitCode.UsageError;
        }

        var shown = every ? "Every agent" : Shown(agent);
        var what = kind switch
        {
            RulesChangeKind.Remove => "removed; it follows Every agent again",
            RulesChangeKind.Set => $"{target} set",
            RulesChangeKind.Forget => $"{target} forgotten",
            RulesChangeKind.RunOn or RulesChangeKind.EveryRunOn => "run on; each run is still asked",
            _ => "run off",
        };

        var loosens = rules.LoosenedBy(kind, agent, target).Count > 0;

        if (OwnerAsync(line, verb, shown, new RulesChangeRequest(agent, kind) { Target = target }, what, loosens, context).GetAwaiter().GetResult() is { } answered)
        {
            return answered;
        }

        if (kind is RulesChangeKind.RunOn or RulesChangeKind.EveryRunOn)
        {
            context.Refuse(
                $"{verb}: {KeypasteHome.NoApp(context.Environment.Get(KeypasteHome.EnvironmentVariable), "the vault unlocked")}, and only the app can seal a change that lets agents run commands. "
                + "Unlock the vault in the keypaste app, then run this again.");
            return ExitCode.InternalError;
        }

        if (loosens)
        {
            context.Refuse(
                $"{verb}: this would give {shown} more than it gets now, which holds only once you allow it in the keypaste app, "
                + $"and {KeypasteHome.NoApp(context.Environment.Get(KeypasteHome.EnvironmentVariable), "the vault unlocked")} to ask you. Unlock the vault in the keypaste app, then run this again.");
            return ExitCode.InternalError;
        }

        // Applied here only when nothing holds the vault: the owner's sealed rules, not this unverified copy, decide otherwise.
        AgentRules Changed(AgentRules held) => kind switch
        {
            RulesChangeKind.Remove => held.Without(agent),
            RulesChangeKind.Set => AgentRuleTarget.Apply(held, agent, target),
            RulesChangeKind.Forget => held.ForgettingKey(agent, target),
            RulesChangeKind.EveryRunOff => held with { EveryAgentRuns = false },
            _ => held.WithRun(agent, run: false),
        };

        string? declined = null;

        // Asked again of the rules read under the lock, which may have changed since they were shown.
        AgentRules? ChangedNow(AgentRules held)
        {
            // An app that answered as locked can still hold the vault, unlocking it or saving after a lock, and its sealed rules then stand.
            declined = VaultClaim.AppMayHold(home, vaultPath)
                ? "the keypaste app still has this vault, so nothing was changed; make this change in the app"
                : held.LoosenedBy(kind, agent, target).Count > 0
                    ? "these rules were changed at the same time, so nothing was changed; run this again"
                    : null;
            return declined is null ? Changed(held) : null;
        }

        bool written;

        try
        {
            written = file.TryChangeUnsealed(ChangedNow, out problem);
        }
        catch (ArgumentException refused)
        {
            context.Refuse($"{verb}: {refused.Message}");
            return ExitCode.UsageError;
        }

        if (!written)
        {
            context.Refuse(declined is not null ? $"{verb}: {declined}" : $"{verb}: nothing was changed: {problem}");
            return ExitCode.InternalError;
        }

        var unsealed = $"written unsealed, since {KeypasteHome.NoApp(context.Environment.Get(KeypasteHome.EnvironmentVariable), "the vault open")}, so keypaste doesn't follow it: it asks about every value it doesn't block, and no agent may run commands, until you start the rules over in the app with `keypaste agents start-over`";
        Record(context, verb, every ? Core.Ownership.SessionAuthority.EveryAgent : agent, $"{what}; {unsealed}");
        Done(context, shown, $"{what}; {unsealed}");
        return ExitCode.Success;
    }

    /// <summary>Asks the process holding the vault to make and seal the change; null when nothing holds it, never when an app is there that this process could not reach.</summary>
    /// <remarks>One the person is asked about waits as long as a confirmation may take, since the owner asks the person whenever its own rules show it loosens anything.</remarks>
    private static async Task<int?> OwnerAsync(ParseResult line, string verb, string shown, RulesChangeRequest change, string what, bool asks, CliContext context)
    {
        if (!VaultLocator.TryResolve(line, context.Environment, out var vault, out _) || !SessionPipe.TryResolve(line, vault, context, out var pipe, out _))
        {
            return null;
        }

        var narrows = change.Change is RulesChangeKind.RunOff or RulesChangeKind.EveryRunOff or RulesChangeKind.Forget;
        using var bound = new CancellationTokenSource(narrows ? _changeBound : OwnerEdit.AnswerBound);
        LineWaits.Extend(bound);
        await using var attachment = await SessionPipe.AttachAsync(pipe, vault, context, bound.Token);

        if (attachment is not { Client: { } client, Session: { } session })
        {
            if (attachment.Refusal is { } refusal)
            {
                context.Refuse($"{verb}: {EntryNameSanitizer.SanitizeProse(refusal, 512).Text}");
                return ExitCode.InternalError;
            }

            if (attachment.OutOfReach)
            {
                context.Refuse($"{verb}: {ApproverEndpoint.OutOfReach}, so nothing was changed; make this change in the app");
                return ExitCode.InternalError;
            }

            return null;
        }

        if (asks)
        {
            context.Stderr.WriteLine($"{verb}: the keypaste app will ask you to allow this change, and nothing changes unless you do.");
        }

        var reply = await client.ChangeRulesAsync(change with { Vault = vault, Session = session }, bound.Token);

        if (reply is null)
        {
            context.Refuse($"{verb}: {_noAnswer}");
            return ExitCode.InternalError;
        }

        if (!reply.Changed)
        {
            context.Refuse($"{verb}: {EntryNameSanitizer.SanitizeProse(reply.Reason, 512).Text}");
            return reply.Refusal is { } method && EditLines.IsRefusal(method) ? ExitCode.Refused : ExitCode.InternalError;
        }

        Done(context, shown, $"{what}; sealed by the keypaste app");
        return ExitCode.Success;
    }

    private static int List(ParseResult line, CliContext context)
    {
        if (!VaultLocator.TryResolve(line, context.Environment, out var vaultPath, out var locateError))
        {
            return Usage(context, _verb, locateError);
        }

        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var file = AgentRulesFile.For(home, VaultIdentity.Of(home, vaultPath));

        if (!file.TryReadFile(out var read, out var problem))
        {
            return Malformed(context, _verb, problem);
        }

        var rules = read.Rules;
        var every = line.GetValue(_every);

        if (read is { Present: true, Seal: null })
        {
            context.Stderr.WriteLine($"{_verb}: {file.Path} is not sealed, so keypaste ignores it, asks about every value it doesn't block and lets no agent run commands, until you start the rules over in the app with `keypaste agents start-over`");
        }

        if (line.GetValue(CliOptions.Json))
        {
            WriteJson(context.Stdout, rules, every);
        }
        else
        {
            WriteTable(rules, every, context);
        }

        return ExitCode.Success;
    }

    /// <summary>Records a change to the rules, as the owner records each request it answers.</summary>
    private static void Record(CliContext context, string verb, string agent, string what)
    {
        var path = KeypasteHome.AuditPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (!AuditLog.TryOpen(path, context.Clock, out var log, out var error))
        {
            context.Stderr.WriteLine($"{verb}: the change was made and could not be recorded: {error}");
            return;
        }

        using (log)
        {
            var record = RequestRecords.AccessChange(
                AuditClient.Of(AuditActor.Terminal, RequestRecords.RulesClient, CoreInfo.Version, null),
                agent,
                string.Empty,
                AuditDecision.Granted,
                AuditMethod.RulesChanged,
                $"changed on this computer from a terminal: {what}",
                session: null,
                vault: null);

            if (!log.TryAppend(record, out var appendError))
            {
                context.Stderr.WriteLine($"{verb}: the change was made and could not be recorded: {appendError}");
            }
        }
    }

    private static void Done(CliContext context, string shown, string what)
    {
        var style = context.ConsoleStyle;
        var done = style.Paint(context.Stderr, Tone.Success, style.Glyph(context.Stderr, Mark.Done));
        var dot = style.Glyph(context.Stderr, Mark.Dot);
        context.Stderr.WriteLine($"  {done} {shown} {dot} {what}");
    }

    private static void WriteTable(AgentRules rules, bool every, CliContext context)
    {
        var writer = context.Stdout;
        var style = context.ConsoleStyle;

        Table(
            writer,
            style,
            ["TYPE", "EVERY AGENT", "GIVES"],
            [
                .. RuledType.All.Select(type => Everyone(rules, type)).Select(decided => new[] { decided.Target.Token, Word(decided.Rule), FieldTypes.Gives(decided.Release) }),
                ["hosts and references", rules.ShowsLinkedHosts ? "shown" : "hidden", string.Empty],
                ["run commands", OnOff(rules.EveryAgentRuns), string.Empty],
            ]);

        List<TypeRule> set = [.. rules.Rules.Where(rule => !every || rule.Agent is null)];

        if (set.Count > 0)
        {
            writer.WriteLine();
            Table(
                writer,
                style,
                ["TYPE", "AGENT", "PROJECT", "VAULT", "RULE"],
                [.. set.Select(rule => new[] { rule.Type?.Token ?? "every type", rule.Agent is { } named ? Shown(named) : "every agent", rule.Project ?? "every", rule.ThisVault ? "this" : "every", Word(rule.Rule) })]);
        }

        if (every)
        {
            return;
        }

        writer.WriteLine();
        Table(writer, style, ["AGENT", "RUN"], [.. rules.Agents.Select(agent => new[] { Shown(agent.Name), RunShown(rules, agent) })]);

        if (rules.KeepsAnyAnswer)
        {
            writer.WriteLine();
            Table(
                writer,
                style,
                ["AGENT", "KEY", "KEPT"],
                [
                    .. rules.Answers.Select(answer => new[]
                    {
                        Shown(answer.Agent), AgentRules.KeyOf(answer),
                        $"{(answer.Rule == AccessRule.Allow ? "always allows" : "always blocks")} {answer.Field.Shown} of item {answer.Item}",
                    }),
                    .. rules.Picks.Select(pick => new[]
                    {
                        Shown(pick.Agent), AgentRules.KeyOf(pick),
                        $"always picks item {pick.Item} for {pick.Field.Shown} of {DisplayTextSanitizer.Sanitize(pick.Name).Text}",
                    }),
                ]);
        }
    }

    /// <summary>What decides a type for every agent outside any project: a rule the person set, otherwise the type's default.</summary>
    private static DecidedRule Everyone(AgentRules rules, RuledType type) => rules.ForTarget(type);

    /// <summary>An agent's run as the list shows it: its own switch, or Every agent's marked as followed.</summary>
    private static string RunShown(AgentRules rules, KnownAgent agent) =>
        agent.Run is { } own ? OnOff(own) : $"{OnOff(rules.EveryAgentRuns)}, as every agent";

    private static string OnOff(bool on) => on ? "on" : "off";

    internal static void Table(TextWriter writer, IConsoleStyle style, string[] headings, List<string[]> rows)
    {
        var widths = headings[..^1]
            .Select((heading, column) => Math.Max(heading.Length, rows.Count == 0 ? 0 : rows.Max(row => row[column].Length)))
            .ToArray();

        string Line(string[] cells) =>
            ("  " + string.Concat(widths.Select((width, column) => cells[column].PadRight(width) + "  ")) + cells[^1]).TrimEnd();

        writer.WriteLine(style.Paint(writer, Tone.Dim, Line(headings)));

        foreach (var row in rows)
        {
            writer.WriteLine(Line(row));
        }
    }

    /// <summary>One array, one object per row, as every <c>--json</c> is: Every agent's rules, then each agent's unless only Every agent's are asked for.</summary>
    private static void WriteJson(TextWriter writer, AgentRules rules, bool every)
    {
        using var buffer = new MemoryStream();

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();

            json.WriteStartObject();
            json.WriteString("kind", "hosts-and-references");
            json.WriteString("rule", rules.ShowsLinkedHosts ? "shown" : "hidden");
            json.WriteEndObject();

            foreach (var decided in RuledType.All.Select(type => Everyone(rules, type)))
            {
                json.WriteStartObject();
                json.WriteString("kind", "type");
                json.WriteString("type", decided.Target.Token);
                json.WriteString("rule", Word(decided.Rule));
                json.WriteString("release", FieldTypes.ReleaseToken(decided.Release));
                json.WriteEndObject();
            }

            json.WriteStartObject();
            json.WriteString("kind", "run");
            json.WriteString("rule", OnOff(rules.EveryAgentRuns));
            json.WriteEndObject();

            foreach (var agent in every ? [] : rules.Agents)
            {
                json.WriteStartObject();
                json.WriteString("kind", "agent");
                json.WriteString("name", agent.Name);
                json.WriteString("run", OnOff(rules.Runs(agent.Name)));
                json.WriteBoolean("run_is_its_own", agent.Run is not null);
                json.WriteEndObject();
            }

            foreach (var rule in rules.Rules.Where(rule => !every || rule.Agent is null))
            {
                json.WriteStartObject();
                json.WriteString("kind", "rule");
                WriteOrNull(json, "type", rule.Type?.Token);
                WriteOrNull(json, "agent", rule.Agent);
                WriteOrNull(json, "project", rule.Project);
                json.WriteBoolean("this_vault", rule.ThisVault);
                json.WriteString("rule", Word(rule.Rule));
                json.WriteEndObject();
            }

            foreach (var answer in every ? [] : rules.Answers)
            {
                json.WriteStartObject();
                json.WriteString("kind", "answer");
                json.WriteString("agent", answer.Agent);
                json.WriteString("key", AgentRules.KeyOf(answer));
                json.WriteString("item", answer.Item);
                json.WriteString("field", answer.Field.IsAttachment ? answer.Field.Key : answer.Field.Name);
                json.WriteBoolean("attachment", answer.Field.IsAttachment);
                json.WriteString("rule", Word(answer.Rule));
                json.WriteEndObject();
            }

            foreach (var pick in every ? [] : rules.Picks)
            {
                json.WriteStartObject();
                json.WriteString("kind", "pick");
                json.WriteString("agent", pick.Agent);
                json.WriteString("key", AgentRules.KeyOf(pick));
                json.WriteString("name", pick.Name);
                json.WriteString("field", pick.Field.IsAttachment ? pick.Field.Key : pick.Field.Name);
                json.WriteBoolean("attachment", pick.Field.IsAttachment);
                json.WriteString("item", pick.Item);
                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        writer.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    private static void WriteOrNull(Utf8JsonWriter json, string key, string? value)
    {
        if (value is null)
        {
            json.WriteNull(key);
        }
        else
        {
            json.WriteString(key, value);
        }
    }

    private static string Word(AccessRule rule) => rule switch
    {
        AccessRule.Allow => "allow",
        AccessRule.Block => "block",
        _ => "ask",
    };

    /// <summary>A name from a file any program can write, made safe for this terminal.</summary>
    private static string Shown(string text) => EntryNameSanitizer.Sanitize(text, AgentNames.MaximumLength).Text;

    private static int Malformed(CliContext context, string verb, string problem)
    {
        context.Refuse($"{verb}: {problem}. {SealedAgentRules.WayOut}");
        return ExitCode.InternalError;
    }

    private static int Usage(CliContext context, string verb, string error)
    {
        context.Refuse($"{verb}: {error}");
        context.Stderr.WriteLine($"see {verb} --help");
        return ExitCode.UsageError;
    }
}
