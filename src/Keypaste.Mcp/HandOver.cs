using Keypaste.Messages.Requests;

namespace Keypaste.Mcp;

/// <summary>A value this bridge was sent and has not given its agent: the owner is asked once more as it is about to be written.</summary>
/// <remarks>It keeps the lane the value came on, since the owner knows the value by that connection, until it is asked or let go.</remarks>
/// <param name="ask">Asks the owner on that lane, or answers null when it gives no answer.</param>
/// <param name="free">Gives the lane back, saying whether its connection still stands.</param>
internal sealed class HandOver(Func<CancellationToken, ValueTask<HandOverReply?>> ask, Func<bool, ValueTask> free)
{
    /// <summary>How long the owner may take: it asks nobody, so a longer silence is no yes.</summary>
    internal static readonly TimeSpan AnswersWithin = TimeSpan.FromSeconds(5);

    private int _over;

    /// <summary>Asks the owner, once.</summary>
    /// <param name="cancelled">Cancelled when the agent no longer waits, which is no yes.</param>
    /// <returns>Its answer, or null when there was none or this was let go, neither of which is a yes.</returns>
    internal async ValueTask<HandOverReply?> AskAsync(CancellationToken cancelled)
    {
        if (Interlocked.Exchange(ref _over, 1) != 0)
        {
            return null;
        }

        HandOverReply? said = null;

        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancelled);
            bounded.CancelAfter(AnswersWithin);
            said = await ask(bounded.Token).ConfigureAwait(false);
        }
        finally
        {
            await free(said is not null).ConfigureAwait(false);
        }

        return said;
    }

    /// <summary>Lets the lane go with the value never given.</summary>
    internal async ValueTask DropAsync()
    {
        if (Interlocked.Exchange(ref _over, 1) == 0)
        {
            await free(true).ConfigureAwait(false);
        }
    }
}
