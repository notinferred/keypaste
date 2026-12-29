using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// The one way a value leaves its owner: check that the unlock it was asked under still stands, record it, check again, send.
/// </summary>
/// <remarks>
/// It decides nothing about who may have the value. The second check is made by whatever writes the reply, as the write begins, so a
/// lock or a reload between the line and the write sends nothing. One that comes after <see cref="Start"/> answers null came after the release.
/// </remarks>
/// <param name="lifetime">The unlock the request was admitted to.</param>
/// <param name="waiting">Its <see cref="SessionLifetime.Waiting"/> as the request began.</param>
internal sealed class Release(SessionLifetime lifetime, CancellationToken waiting) : IRelease
{
    private Action? _sending;
    private Func<ReleaseStop>? _stopped;
    private int _started;

    /// <summary>Whether the unlock still stands and nothing withdrew the request.</summary>
    internal bool Stands => lifetime.TryCommitAfter(waiting);

    /// <summary>Says the release is in the log, without which it never starts.</summary>
    /// <param name="sending">Called as the value is about to be written.</param>
    /// <param name="stopped">Records that it was not sent, and says why.</param>
    internal void Recorded(Action sending, Func<ReleaseStop> stopped) => (_sending, _stopped) = (sending, stopped);

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">It was never recorded, or was started before; the connection ends with nothing sent.</exception>
    public ReleaseStop? Start()
    {
        if (_sending is not { } sending || _stopped is not { } stopped)
        {
            throw new InvalidOperationException("a value is recorded before it is sent");
        }

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("a release sends its value once");
        }

        if (!Stands)
        {
            return stopped();
        }

        sending();
        return null;
    }
}
