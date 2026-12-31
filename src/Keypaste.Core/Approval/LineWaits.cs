using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// How long a peer waits for a request the owner put in its waiting line: the windows of the cards ahead of it, its own,
/// and time for the answer to get home, so a request far back in the line is not given up on while one near the front of a
/// hung owner is not held for the whole line.
/// </summary>
public static class LineWaits
{
    /// <summary>The time an answer takes to get home once given.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(15);

    /// <summary>How long a request with <paramref name="place"/> cards ahead of it may still wait, from when it was told so.</summary>
    /// <param name="place">The cards ahead of it, 0 once its turn has started.</param>
    /// <returns>Each of their windows and its own, at the longest a window can be, and the margin.</returns>
    public static TimeSpan For(int place) =>
        (TimeSpan.FromSeconds(ApprovalLimits.MaximumWindowSeconds) * (Math.Max(place, 0) + 1)) + Margin;

    /// <summary>Makes <paramref name="bound"/> wait as long as each place the calling flow's request is told allows.</summary>
    /// <param name="bound">The wait that gives the request up.</param>
    public static void Extend(CancellationTokenSource bound)
    {
        ArgumentNullException.ThrowIfNull(bound);
        LinePlaces.Heard = place =>
        {
            try
            {
                bound.CancelAfter(For(place));
            }
            catch (ObjectDisposedException)
            {
                // The request is over; its place no longer matters.
            }
        };
    }
}
