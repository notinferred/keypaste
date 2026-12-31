using Keypaste.Core.Ownership;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// The refusals of what an agent can't find: the one place where what the agent is told, the same words whatever the cause, and what the
/// person's log says of it are put beside each other (THREATS.md T-4).
/// </summary>
internal static class Unfound
{
    /// <summary>What the log says of what isn't there.</summary>
    /// <param name="why">What was looked for.</param>
    internal static LoggedAs Missing(string why) => new(AuditMethod.OutOfScope, why);

    internal static CredentialReply Credential(LoggedAs log) =>
        new() { Decision = AuditDecision.Denied, Method = AuditMethod.OutOfScope, Reason = ApproverHandler.NothingFound, Logged = log };

    internal static SetReply Set(LoggedAs log) =>
        new() { Decision = AuditDecision.Denied, Method = AuditMethod.OutOfScope, Reason = ApproverHandler.NothingFound, Logged = log };

    internal static SaveReply Save(LoggedAs log) => new(AuditDecision.Denied, AuditMethod.OutOfScope, ApproverHandler.NothingFound) { Logged = log };

    internal static ValueReply Value(LoggedAs log) => new(AuditDecision.Denied, AuditMethod.OutOfScope, ApproverHandler.NothingFound) { Logged = log };

    internal static ItemChangeReply ItemChange(LoggedAs log) => new(AuditDecision.Denied, AuditMethod.OutOfScope, ApproverHandler.NothingFound) { Logged = log };

    /// <summary>A run refused, which names no variable or item of the set.</summary>
    internal static RunReply Run(RunRequest request, LoggedAs log) =>
        new(
            EnvResolved.Refused(
                request.Project ?? EnvReferenceResolution.MixedProject,
                EnvOutcome.Declined,
                profile: request.Project is null ? EnvReferenceResolution.MixedProfile : request.Profile),
            AuditMethod.OutOfScope,
            ApproverHandler.NothingFound)
        {
            Logged = log,
        };

    /// <summary>A reply as its line in the log has it, which is only ever read by what writes the line.</summary>
    internal static CredentialReply AsLogged(CredentialReply reply) => reply.Logged is not { } log ? reply
        : reply with { Method = log.Method, Reason = log.Reason, Entry = First(log.Entries), Item = First(log.Items), Typed = null, Decided = log.Decided };

    /// <inheritdoc cref="AsLogged(CredentialReply)"/>
    internal static SetReply AsLogged(SetReply reply) => reply.Logged is not { } log ? reply
        : reply with { Method = log.Method, Reason = log.Reason, Entries = Both(reply.Entries, log.Entries), Items = Both(reply.Items, log.Items), Decided = log.Decided };

    /// <inheritdoc cref="AsLogged(CredentialReply)"/>
    internal static SaveReply AsLogged(SaveReply reply) => reply.Logged is not { } log ? reply
        : reply with { Method = log.Method, Reason = log.Reason, Item = First(log.Items), Decided = log.Decided };

    /// <inheritdoc cref="AsLogged(CredentialReply)"/>
    internal static ValueReply AsLogged(ValueReply reply) => reply.Logged is not { } log ? reply
        : reply with { Method = log.Method, Reason = log.Reason, Item = First(log.Items), Decided = log.Decided };

    /// <inheritdoc cref="AsLogged(CredentialReply)"/>
    internal static RunReply AsLogged(RunReply reply) => reply.Logged is not { } log ? reply
        : reply with { Method = log.Method, Reason = log.Reason, Entries = log.Entries, Items = log.Items, Decided = log.Decided };

    /// <inheritdoc cref="AsLogged(CredentialReply)"/>
    internal static SessionItemChanger.Decided AsLogged(SessionItemChanger.Decided decided) => decided.Reply.Logged is not { } log ? decided
        : decided with { Reply = decided.Reply with { Method = log.Method, Reason = log.Reason }, Resolved = First(log.Entries), Item = First(log.Items), By = log.Decided };

    private static string? First(IReadOnlyList<string> each) => each.Count > 0 ? each[0] : null;

    private static IReadOnlyList<string> Both(IReadOnlyList<string> one, IReadOnlyList<string> other) => [.. one.Concat(other).Distinct(StringComparer.Ordinal)];
}
