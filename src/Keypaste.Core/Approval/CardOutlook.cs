namespace Keypaste.Core.Approval;

/// <summary>What the person last said of a request that is asked about again.</summary>
/// <param name="IsAllow">Whether they allowed it rather than denied it.</param>
/// <param name="At">When.</param>
public sealed record PastAnswer(bool IsAllow, DateTimeOffset At);

/// <summary>What a channel can say of the card it is about to show beyond the question: what becomes of it unanswered, and that it was asked before.</summary>
/// <remarks>Passed along the flow that asks, as <see cref="PromptTurns.Asking"/> is, and read by the channel before it waits.</remarks>
public sealed class CardOutlook
{
    private static readonly AsyncLocal<CardOutlook?> _current = new();
    private readonly Func<bool> _staysOpen;

    internal CardOutlook(AgentQuestion? question, Func<bool> staysOpen, bool agentAsksAgain = false, bool followsCall = true, OpenQuestion? reopened = null)
    {
        FollowsCall = followsCall;
        Question = question;
        AgentAsksAgain = agentAsksAgain;
        _staysOpen = staysOpen;
        Reopened = reopened;
    }

    /// <summary>The outlook of the card the calling flow asks about, or null outside a gate.</summary>
    public static CardOutlook? Current => _current.Value;

    /// <summary>Whether the question stays in <see cref="ApprovalGate.Open"/> if its time runs out now, so its card must not say it ended.</summary>
    public bool StaysOpen => _staysOpen();

    /// <summary>The question this card shows again, or null the first time it is asked.</summary>
    public OpenQuestion? Reopened { get; }

    /// <summary>How long the card is shown, as set when its request arrived.</summary>
    public TimeSpan Window { get; internal init; } = ApprovalLimits.Default.Window;

    /// <summary>What the person last said of this same request, which its card says and which decides nothing; null when they haven't since the vault was unlocked.</summary>
    public PastAnswer? LastAnswer { get; internal init; }

    /// <summary>The agent's request the card shows, or null for another question, which nothing keeps.</summary>
    public AgentQuestion? Question { get; }

    /// <summary>Whether the card ends when the agent's own call does. One shown again, or that no call waits on, outlasts it.</summary>
    public bool FollowsCall { get; }

    /// <summary>Whether an allow is used only once the agent asks again, since its own call is over or never waited.</summary>
    public bool AgentAsksAgain { get; }

    /// <summary>Whether the card counts no time down, as one the person types into; it stays while no other request waits behind it. Set by the channel.</summary>
    public bool CountsNoTime { get; set; }

    /// <summary>Whether the person has begun to answer, so the card stays until they have, however long that takes. Set by the channel.</summary>
    public bool IsBegun { get; set; }

    internal static T Asking<T>(CardOutlook outlook, Func<T> ask)
    {
        var before = _current.Value;
        _current.Value = outlook;

        try
        {
            return ask();
        }
        finally
        {
            _current.Value = before;
        }
    }
}
