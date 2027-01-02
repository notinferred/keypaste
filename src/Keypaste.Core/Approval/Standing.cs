using Keypaste.Core.Audit;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>What the settings of now make of a question that was asked under earlier ones.</summary>
internal enum StandsAs
{
    /// <summary>It is still to be asked, just as it is.</summary>
    Asked,

    /// <summary>It is still to be asked, but about something else, so it is judged from the start.</summary>
    AskedOtherwise,

    /// <summary>It goes through with nobody asked.</summary>
    GoesThrough,

    /// <summary>It is refused with nobody asked.</summary>
    Refused,
}

/// <summary>How a question stands by the settings of now.</summary>
/// <param name="As">What becomes of it.</param>
/// <param name="Stops">What refuses something a yes to it would give or change, as the person's log says it, or null where nothing does.</param>
internal readonly record struct Standing(StandsAs As, LoggedAs? Stops = null)
{
    internal static Standing Asked { get; } = new(StandsAs.Asked);

    internal static Standing Refused(LoggedAs why) => new(StandsAs.Refused, why);

    /// <summary>How a request for all of some fields stands: refused for any one that is, and through only when every one is allowed and nothing else asks.</summary>
    /// <param name="decisions">How each is decided now.</param>
    /// <param name="mayGoThrough">Whether an Allow is enough, which it isn't for what always asks.</param>
    internal static Standing Of(IReadOnlyList<DecidedRule> decisions, bool mayGoThrough = true) =>
        decisions.Where(each => each.Rule == AccessRule.Block).Take(1).ToList() is [var never]
            ? Refused(new LoggedAs(never.IsOutOfSight ? AuditMethod.OutOfScope : AuditMethod.Blocked, ApproverHandler.Blocked(never)) { Decided = AuditDeciders.Of(never) })
            : mayGoThrough && decisions.All(each => each.Rule == AccessRule.Allow) ? new(StandsAs.GoesThrough) : Asked;
}

/// <summary>When a request was first asked about, which a question asked again in its place keeps.</summary>
/// <param name="Asked">When.</param>
/// <param name="Window">How long it can wait from then.</param>
/// <param name="Card">How long its card had from then where it was up in the agent's own call, or null.</param>
internal sealed record FirstAsked(DateTimeOffset Asked, Deadline Window, Deadline? Card = null);
