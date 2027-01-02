using System.Globalization;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>How long and how often an agent's requests may ask for the person's attention, which the person sets on each computer.</summary>
/// <remarks>
/// <para>
/// A value that is none of its choices is its default, so no file and no <c>with</c> expression sets another. A change counts for new
/// requests: one that waits keeps the deadlines it started with (THREATS.md T-11).
/// </para>
/// <para>
/// <b>Why a card starts at 45 seconds and never lasts 60.</b> MCP clients impose their own request timeout, and 60 seconds is the SDK
/// default that both Claude Desktop and Claude Code inherit. An answer at second 55 of a 60-second window would reach a call that has
/// already been abandoned. 45 leaves room for the answer to get home.
/// </para>
/// </remarks>
public sealed record ApprovalLimits
{
    /// <summary>How long a human has to answer, by default.</summary>
    public const int DefaultWindowSeconds = 45;

    /// <summary>The longest window, kept below every MCP client's own request timeout.</summary>
    public const int MaximumWindowSeconds = 55;

    /// <summary>How long the same refused request is auto-denied for, by default.</summary>
    public const int DefaultCooldownSeconds = 60;

    /// <summary>The <see cref="DenialCooldown"/> of a refusal that only a lock ends.</summary>
    public static readonly TimeSpan UntilLocked = TimeSpan.MaxValue;

    /// <summary>The <see cref="QuietAfterDenials"/> and <see cref="QuietAfterCards"/> that never stop a card.</summary>
    public const int Never = int.MaxValue;

    /// <summary>How long <see cref="QuietAfterCards"/> counts a tool's cards for, and how long its next requests then wait without one.</summary>
    public static readonly TimeSpan BusyFor = TimeSpan.FromMinutes(10);

    /// <summary>The choices for <see cref="Window"/>.</summary>
    public static IReadOnlyList<TimeSpan> Windows { get; } = [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(DefaultWindowSeconds), TimeSpan.FromSeconds(MaximumWindowSeconds)];

    /// <summary>The choices for <see cref="KeptFor"/>.</summary>
    public static IReadOnlyList<TimeSpan> Keeps { get; } = [TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), TimeSpan.FromHours(4)];

    /// <summary>The choices for <see cref="DenialCooldown"/>, none at all first.</summary>
    public static IReadOnlyList<TimeSpan> DenialCooldowns { get; } = [TimeSpan.Zero, TimeSpan.FromSeconds(DefaultCooldownSeconds), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), UntilLocked];

    /// <summary>The choices for <see cref="QuietAfterDenials"/>.</summary>
    public static IReadOnlyList<int> DenialCounts { get; } = [1, 2, 3, 5, Never];

    /// <summary>The choices for <see cref="QuietAfterCards"/>.</summary>
    public static IReadOnlyList<int> CardCounts { get; } = [3, 5, 10, Never];

    /// <summary>The choices for <see cref="MostWaiting"/>.</summary>
    public static IReadOnlyList<int> WaitingCounts { get; } = [3, 6, WaitingRequests.MaximumInLine];

    private readonly TimeSpan _window = TimeSpan.FromSeconds(DefaultWindowSeconds);
    private readonly TimeSpan _keptFor = TimeSpan.FromHours(1);
    private readonly TimeSpan _denialCooldown = TimeSpan.FromSeconds(DefaultCooldownSeconds);
    private readonly int _quietAfterDenials = 2;
    private readonly int _quietAfterCards = 3;
    private readonly int _mostWaiting = WaitingRequests.MaximumInLine;

    /// <summary>The limits keypaste ships with.</summary>
    public static ApprovalLimits Default { get; } = new();

    /// <summary>How long a request's card is shown before its request waits without one.</summary>
    public TimeSpan Window
    {
        get => _window;
        init => _window = Windows.Contains(value) ? value : TimeSpan.FromSeconds(DefaultWindowSeconds);
    }

    /// <summary>How long a request waits for the person, from when it first arrived.</summary>
    public TimeSpan KeptFor
    {
        get => _keptFor;
        init => _keptFor = Keeps.Contains(value) ? value : TimeSpan.FromHours(1);
    }

    /// <summary>How long after a Deny the same request is refused without asking again: zero for not at all, or <see cref="UntilLocked"/>.</summary>
    public TimeSpan DenialCooldown
    {
        get => _denialCooldown;
        init => _denialCooldown = DenialCooldowns.Contains(value) ? value : TimeSpan.FromSeconds(DefaultCooldownSeconds);
    }

    /// <summary>After how many denials the same request waits without a card, or <see cref="Never"/>.</summary>
    public int QuietAfterDenials
    {
        get => _quietAfterDenials;
        init => _quietAfterDenials = DenialCounts.Contains(value) ? value : 2;
    }

    /// <summary>After how many of a tool's cards denied or left within <see cref="BusyFor"/> its next requests wait without one, or <see cref="Never"/>.</summary>
    public int QuietAfterCards
    {
        get => _quietAfterCards;
        init => _quietAfterCards = CardCounts.Contains(value) ? value : 3;
    }

    /// <summary>How many requests may wait at once, whoever asks.</summary>
    public int MostWaiting
    {
        get => _mostWaiting;
        init => _mostWaiting = WaitingCounts.Contains(value) ? value : WaitingRequests.MaximumInLine;
    }

    /// <summary>A number of seconds as a person reads a duration: <c>1 hour</c>, <c>5 minutes</c>, <c>90 seconds</c>.</summary>
    /// <param name="seconds">The duration.</param>
    /// <returns>Whole hours or whole minutes when it is one, otherwise seconds.</returns>
    public static string Describe(int seconds) => seconds switch
    {
        > 0 when seconds % 3600 == 0 => Plural(seconds / 3600, "hour"),
        > 0 when seconds % 60 == 0 => Plural(seconds / 60, "minute"),
        _ => Plural(seconds, "second"),
    };

    private static string Plural(int count, string unit) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {unit}{(count == 1 ? string.Empty : "s")}");
}
