using System.CommandLine;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste agents</c>: <c>rm</c> disconnects an agent from every vault on this computer, and <c>start-over</c> starts a vault's
/// rules over. What agents may do is seen and changed in the app.
/// </summary>
/// <remarks>
/// Disconnecting only takes away, so it needs neither the person's yes nor an unlocked vault: it changes the agent's ID on this computer
/// (<see cref="AgentConnections"/>), and each vault holds to that from its next read on.
/// </remarks>
internal static class AgentsCommand
{
    private const string _verb = "keypaste agents";
    private const string _noAnswer = "the keypaste app did not answer; it may be older than this keypaste";

    private static readonly Argument<string> _agent = Syntax.Operand("agent", "the agent's name, as the app's Agents page shows it");

    internal static Verb Command { get; } = new(
        "agents",
        "disconnect an agent, or start a vault's agent rules over\n\n"
            + "what agents may see and do is set in the keypaste app, under Agents. rm disconnects an agent from every vault on this "
            + "computer: what it was allowed ends, and it gets nothing until you connect it again in the app; what you never allow it stays.")
    {
        new CliVerb("rm", "disconnect an agent from every vault on this computer, which ends what it was allowed", Remove) { _agent },
        new CliVerb("start-over", "start this vault's rules over while keypaste isn't using them; the app asks you first and the old file is kept", StartOver) { CliOptions.Vault, CliOptions.Approver },
    };

    private static int Remove(ParseResult line, CliContext context)
    {
        const string verb = $"{_verb} rm";
        const string what = "disconnected; it gets nothing from any vault on this computer until you connect it again in keypaste";
        var agent = line.GetValue(_agent)!;

        if (!AgentNames.IsNamed(agent))
        {
            return Usage(context, verb, $"an agent's name is 1 to {AgentNames.MaximumLength} characters with no quote, backslash, slash or control character");
        }

        var connections = AgentConnections.In(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var isKnown = connections.Knows(agent);

        if (!connections.TryDisconnect(agent, out var problem))
        {
            context.Refuse($"{verb}: nothing was changed: {problem}");
            return ExitCode.InternalError;
        }

        Record(context, verb, agent, what);

        if (!isKnown)
        {
            context.Stderr.WriteLine($"{verb}: no vault opened here has connected an agent by that name yet, so check that you wrote it as the app shows it");
        }

        Done(context, Shown(agent), what);
        return ExitCode.Success;
    }

    private static int StartOver(ParseResult line, CliContext context) => StartOverAsync(line, context).GetAwaiter().GetResult();

    private static async Task<int> StartOverAsync(ParseResult line, CliContext context)
    {
        const string verb = $"{_verb} start-over";

        if (!VaultLocator.TryResolve(line, context.Environment, out var vault, out var locateError))
        {
            return Usage(context, verb, locateError);
        }

        if (!SessionPipe.TryResolve(line, vault, context, out var pipe, out _))
        {
            return NoApp();
        }

        using var bound = new CancellationTokenSource(OwnerEdit.AnswerBound);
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
                context.Refuse($"{verb}: {ApproverEndpoint.OutOfReach}, so nothing was changed");
                return ExitCode.InternalError;
            }

            return NoApp();
        }

        context.Stderr.WriteLine($"{verb}: the keypaste app will ask you to allow this change, and nothing changes unless you do.");

        var reply = await client.StartOverAsync(new StartOverRequest(vault, session), bound.Token);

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

        Done(context, "Every agent", "rules started over; the old file is kept; sealed by the keypaste app");
        return ExitCode.Success;

        int NoApp()
        {
            context.Refuse(
                $"{verb}: {KeypasteHome.NoApp(context.Environment.Get(KeypasteHome.EnvironmentVariable), "the vault unlocked")}, and only the app can seal new rules. "
                + "Unlock the vault in the keypaste app, then run this again.");
            return ExitCode.InternalError;
        }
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

    /// <summary>A name from a file any program can write, made safe for this terminal.</summary>
    private static string Shown(string text) => EntryNameSanitizer.Sanitize(text, AgentNames.MaximumLength).Text;

    private static int Usage(CliContext context, string verb, string error)
    {
        context.Refuse($"{verb}: {error}");
        context.Stderr.WriteLine($"see {verb} --help");
        return ExitCode.UsageError;
    }
}
