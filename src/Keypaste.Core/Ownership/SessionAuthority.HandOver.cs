using System.Collections.Concurrent;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// The value's second step: its bridge holds it, and asks again before its agent gets it.
public sealed partial class SessionAuthority
{
    /// <summary>How long after a value was sent its bridge may still ask to hand it over; it asks at once, so a later question is not that answer's.</summary>
    internal static readonly TimeSpan HandOverWithin = TimeSpan.FromSeconds(30);

    private const string _nothingToHandOver = "this connection holds no value to hand over";

    // Each connection's last release, without its value. A connection carries one exchange at a time, so it never holds two.
    private readonly ConcurrentDictionary<string, (Release Release, long Since)> _handingOver = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public ValueTask<HandOverReply> HandOverAsync(HandOverRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        // Taken whatever it names, so a wrong ID gets one try.
        if (!_handingOver.TryRemove(connectionId, out var held)
            || !string.Equals(held.Release.Id, request.Id, StringComparison.Ordinal)
            || !held.Release.AwaitsHandOver
            || _clock.GetElapsedTime(held.Since) > HandOverWithin)
        {
            return ValueTask.FromResult(new HandOverReply(false, AuditMethod.NoSession, _nothingToHandOver, Recorded: false));
        }

        return ValueTask.FromResult(held.Release.HandOver() is { } stop
            ? new HandOverReply(false, stop.Method, stop.Reason, stop.Recorded)
            : new HandOverReply(true, AuditMethod.Answered, string.Empty, Recorded: true));
    }
}
