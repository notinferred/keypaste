using Keypaste.Messages.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>
/// The checks of one held request the app left unanswered, and when they mean it is gone: a busy or slowed app can cut one short, so
/// only an endpoint that is no longer there, or several in a row, says so. What follows is the requester's to decide.
/// </summary>
internal sealed class UnansweredChecks
{
    /// <summary>How many in a row, while the endpoint is still there, count as an app that answers nobody.</summary>
    internal const int Most = 3;

    private int _inARow;

    /// <summary>The app answered, so the count starts again.</summary>
    internal void Answered() => _inARow = 0;

    /// <summary>Counts a check the app on <paramref name="endpoint"/> left unanswered.</summary>
    /// <param name="endpoint">The endpoint that was asked.</param>
    /// <returns>Whether the app counts as gone.</returns>
    internal bool SayGone(string endpoint) => !ApproverEndpoint.MayListen(endpoint) || ++_inARow >= Most;
}
