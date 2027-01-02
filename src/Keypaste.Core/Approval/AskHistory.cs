namespace Keypaste.Core.Approval;

/// <summary>What the person refused or left since the vault was unlocked, which decides whether a request is refused, waits without a card or has one (THREATS.md T-11), and what they last said, for its card.</summary>
/// <remarks>
/// It lives as long as its gate, so a lock forgets all of it. A refusal's time is measured on whichever clock has run least, since ending a
/// person's no early is the failure to avoid (<see cref="Deadline"/>).
/// </remarks>
/// <param name="clock">What every time here is measured on.</param>
/// <param name="limits">The limits of now, which each refusal takes as it is made.</param>
internal sealed class AskHistory(TimeProvider clock, Func<ApprovalLimits> limits)
{
    // No label can be the one name every caller keypaste can't recognize counts under.
    private const string _unrecognized = "\0";

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Refusal> _refusals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _allowed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Caller> _callers = new(StringComparer.Ordinal);

    /// <summary>Who a question's cards count for: one recognized tool across its windows, or every caller keypaste can't recognize together.</summary>
    internal static string CallerOf(AgentQuestion question) => question is { IsRecognized: true, Ask.Who.Name: { } name } ? name : _unrecognized;

    /// <summary>The person denied a request.</summary>
    /// <param name="use">What counts as the same request.</param>
    /// <param name="question">What they denied, so a setting that lets that very request through ends the refusal.</param>
    internal void Denied(string use, AgentQuestion question)
    {
        lock (_lock)
        {
            var denials = _refusals.TryGetValue(use, out var earlier) ? earlier.Denials : 0;
            _refusals[use] = new Refusal(Deadline.Starting(clock, limits().DenialCooldown), denials + 1, clock.GetUtcNow(), question);
        }
    }

    /// <summary>Holds a request back for the default time as keypaste's own, for one that would end the same way or that no agent asks.</summary>
    /// <param name="use">What counts as the same request.</param>
    internal void HoldBack(string use)
    {
        lock (_lock)
        {
            _refusals[use] = (_refusals.GetValueOrDefault(use) ?? new Refusal(default, 0, null, null)) with { Until = Deadline.Starting(clock, ApprovalLimits.Default.DenialCooldown) };
        }
    }

    /// <summary>The person allowed a request, which ends what its denials started.</summary>
    internal void Allowed(string use)
    {
        lock (_lock)
        {
            _refusals.Remove(use);
            _allowed[use] = clock.GetUtcNow();
        }
    }

    /// <summary>Ends what a request's denials started, for one no agent asks or that a setting answers.</summary>
    internal void Lift(string use)
    {
        lock (_lock)
        {
            _refusals.Remove(use);
        }
    }

    /// <summary>Whether a refusal still holds the request back.</summary>
    internal bool HoldsBack(string use) => HeldFor(use) > TimeSpan.Zero;

    /// <summary>How long a refusal still holds the request back, or nothing when none does.</summary>
    internal TimeSpan HeldFor(string use)
    {
        lock (_lock)
        {
            return _refusals.TryGetValue(use, out var refusal) ? refusal.Until.Standing(clock) : TimeSpan.Zero;
        }
    }

    /// <summary>What the person last said of the request, or null when they haven't.</summary>
    internal PastAnswer? LastAnswer(string use)
    {
        lock (_lock)
        {
            return _refusals.GetValueOrDefault(use)?.At is { } denied ? new(IsAllow: false, denied)
                : _allowed.TryGetValue(use, out var allowed) ? new(IsAllow: true, allowed)
                : null;
        }
    }

    /// <summary>Whether a request waits without a card: it was denied as often as the person set, or its caller's cards were.</summary>
    internal bool IsQuiet(string use, string caller)
    {
        lock (_lock)
        {
            return (_refusals.TryGetValue(use, out var refusal) && refusal.Denials >= limits().QuietAfterDenials)
                || (_callers.TryGetValue(caller, out var cards) && IsQuiet(cards));
        }
    }

    // More cards allowed since than it was stopped after bring them back.
    private bool IsQuiet(Caller cards) => cards.QuietUntil?.StillInForce(clock) == true && cards.StoppedAfter >= limits().QuietAfterCards;

    /// <summary>A card keypaste put up for a caller was denied, left unanswered or taken back by its agent.</summary>
    internal void CardRefused(string caller)
    {
        lock (_lock)
        {
            if (!_callers.TryGetValue(caller, out var cards))
            {
                _callers.Add(caller, cards = new Caller());
            }

            cards.Refused.RemoveAll(each => !each.StillInForce(clock));
            cards.Refused.Add(Deadline.Starting(clock, ApprovalLimits.BusyFor));

            if (!IsQuiet(cards) && cards.Refused.Count >= limits().QuietAfterCards)
            {
                (cards.StoppedAfter, cards.QuietUntil) = (cards.Refused.Count, Deadline.Starting(clock, ApprovalLimits.BusyFor));
            }
        }
    }

    /// <summary>The person answered one of a caller's requests from the list, so its next ones have cards again.</summary>
    internal void AnsweredFromTheList(string caller)
    {
        lock (_lock)
        {
            if (_callers.TryGetValue(caller, out var cards) && IsQuiet(cards))
            {
                _callers.Remove(caller);
            }
        }
    }

    /// <summary>Forgets every refusal of what a setting now lets through.</summary>
    internal void Lift()
    {
        List<(string Use, Refusal Refusal)> held;

        lock (_lock)
        {
            held = [.. _refusals.Select(each => (each.Key, each.Value))];
        }

        // Judged outside the lock, since it reads the vault.
        foreach (var (use, refusal) in held.Where(each => each.Refusal.Question?.Standing().As == StandsAs.GoesThrough))
        {
            lock (_lock)
            {
                if (ReferenceEquals(_refusals.GetValueOrDefault(use), refusal))
                {
                    _refusals.Remove(use);
                }
            }
        }
    }

    /// <summary>Forgets every refusal a change of the settings answers.</summary>
    /// <param name="answered">Which the change answers.</param>
    internal void Forget(Func<string, bool> answered)
    {
        List<string> held;

        lock (_lock)
        {
            held = [.. _refusals.Keys];
        }

        foreach (var use in held.Where(answered))
        {
            Lift(use);
        }
    }

    private sealed record Refusal(Deadline Until, int Denials, DateTimeOffset? At, AgentQuestion? Question);

    private sealed class Caller
    {
        internal List<Deadline> Refused { get; } = [];

        internal Deadline? QuietUntil { get; set; }

        /// <summary>How many refused cards <see cref="QuietUntil"/> was set after.</summary>
        internal int StoppedAfter { get; set; }
    }
}
