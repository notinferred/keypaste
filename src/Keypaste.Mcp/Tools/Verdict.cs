using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp.Tools;

/// <summary>What was decided about one request: the words for the log, and the answer for the agent.</summary>
/// <param name="Method">How it was decided, which also selects the refusal an agent reads.</param>
/// <param name="Reason">keypaste's own sentence for the log.</param>
/// <param name="Refusal">The agent's text, where the method alone is not specific enough.</param>
/// <param name="Session">The unlocked session that answered, for the log.</param>
internal sealed record Verdict(AuditMethod Method, string Reason, string? Refusal = null, string? Session = null)
{
    /// <summary>What the agent gets when the request was granted; null on every denial.</summary>
    internal CallToolResult? Answer { get; init; }

    /// <summary>What asks the owner again before <see cref="Answer"/> is written, for an answer that gives a value; otherwise null.</summary>
    internal HandOver? HandOver { get; init; }

    /// <summary>Whether the app recorded this call or is still writing its line.</summary>
    internal bool AppOwnsLine { get; init; }

    /// <summary>Whether the person may still answer: they were shown the question and nobody answered in time. A vault nobody unlocked in time isn't that.</summary>
    internal bool AwaitsPerson => Method == AuditMethod.TimedOut && Refusal is null;

    /// <summary>The vault the request went to, or null when it went to none.</summary>
    internal VaultRoute? Route { get; init; }

    /// <summary>What the app resolved the request to, which the log prefers to the handle the agent sent.</summary>
    internal string? ResolvedEntry { get; init; }

    internal AuditDecision Decision => Answer is null ? AuditDecision.Denied : AuditDecision.Granted;

    internal static Verdict Invalid(string argument, string rule) =>
        new(AuditMethod.InvalidRequest, "the request did not satisfy the tool's schema", ToolText.Invalid(argument, rule));

    /// <summary>What comes of a request whose owner gave no last yes to giving its values: its own reason and line, or <paramref name="unsaid"/> when it had none.</summary>
    internal Verdict NotGiven(HandOverReply? said, string unsaid) => this with
    {
        Answer = null,
        HandOver = null,
        Method = said?.Method ?? AuditMethod.NoSession,
        Reason = said is { Reason.Length: > 0 } ? said.Reason : $"{unsaid}, since the app gave no last yes to it",
        AppOwnsLine = said is { Recorded: true },
    };

    internal static Verdict Withdrawn { get; } = new(AuditMethod.Cancelled, "the agent withdrew the request");
}
