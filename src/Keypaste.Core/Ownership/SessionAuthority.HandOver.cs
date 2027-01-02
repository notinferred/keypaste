using System.Collections.Concurrent;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

// The value's second step: its bridge holds it, and asks again before its agent gets it.
public sealed partial class SessionAuthority
{
    /// <summary>How long after a value was sent its bridge may still ask to hand it over; it asks at once, so a later question is not that answer's.</summary>
    internal static readonly TimeSpan HandOverWithin = TimeSpan.FromSeconds(30);

    private const string _nothingToHandOver = "this connection holds no value to hand over";

    // Each connection's last release, without its value. A connection carries one exchange at a time, so it never holds two.
    private readonly ConcurrentDictionary<string, (Release Release, long Since)> _handingOver = new(StringComparer.Ordinal);

    /// <summary>Whether a connection's bridge asks again before its agent gets a value: one given alone, or one of a set's or a run's.</summary>
    private bool AsksAgain(string connectionId, bool alone) =>
        _attached.TryGetValue(connectionId, out var bridge) && (alone ? bridge.HandsOver : bridge.HandsOverAll);

    /// <summary>Lets a release that is in the log start, and its bridge ask about it.</summary>
    /// <param name="release">The release.</param>
    /// <param name="connectionId">The connection its values go to.</param>
    /// <param name="late">The request, whose allow is given back when nothing reaches the agent, or null for one kept for nobody.</param>
    /// <param name="given">Called as the agent is about to be given the values.</param>
    /// <param name="unsent">The line that says they went no further, from why.</param>
    private void Leaves(Release release, string connectionId, LateAsk? late, Action given, Func<AuditMethod, string, AuditRecord> unsent)
    {
        release.Recorded(_recorder, given, (method, reason) =>
        {
            late?.GiveBack();
            return unsent(method, reason);
        });
        _handingOver[connectionId] = (release, _clock.GetTimestamp());
    }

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
