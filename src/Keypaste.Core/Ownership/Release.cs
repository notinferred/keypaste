using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// The one way a value leaves its owner: check that the unlock it was asked under still stands, record it, then check again at each
/// step it takes: as its owner sends it to the bridge, and as the bridge gives it to the agent.
/// </summary>
/// <remarks>
/// It decides nothing about who may have the value. Whatever makes a step asks as the write begins, so a lock or a reload before that
/// stops it. One that comes after the answer came after the step.
/// </remarks>
/// <param name="lifetime">The unlock the request was admitted to.</param>
/// <param name="waiting">Its <see cref="SessionLifetime.Waiting"/> as the request began.</param>
internal sealed class Release(SessionLifetime lifetime, CancellationToken waiting) : IRelease
{
    private const int _unsent = 0;
    private const int _sent = 1;
    private const int _over = 2;

    private Action? _given;
    private Func<string, ReleaseStop>? _stopped;
    private int _step = _unsent;

    /// <summary>What its bridge names it by, which says nothing of the value.</summary>
    internal string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>Whether the unlock still stands and nothing withdrew the request.</summary>
    internal bool Stands => lifetime.TryCommitAfter(waiting);

    /// <summary>Whether the bridge has the value and has not asked to hand it over.</summary>
    internal bool AwaitsHandOver => Volatile.Read(ref _step) == _sent;

    /// <summary>Says the release is in the log, without which it never starts.</summary>
    /// <param name="given">Called as the agent is about to be given the value.</param>
    /// <param name="stopped">Records that it went no further, given what the withdrawal came before, and says why.</param>
    internal void Recorded(Action given, Func<string, ReleaseStop> stopped) => (_given, _stopped) = (given, stopped);

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">It was never recorded, or was started before; the connection ends with nothing sent.</exception>
    public ReleaseStop? Start() => Step(_unsent, _sent, "this was sent");

    /// <summary>Lets the bridge give the agent the value it holds.</summary>
    /// <returns>Null when it may; otherwise why not.</returns>
    /// <exception cref="InvalidOperationException">The bridge holds no value of this release.</exception>
    internal ReleaseStop? HandOver()
    {
        if (Step(_sent, _over, "the agent was given this") is { } stop)
        {
            return stop;
        }

        _given?.Invoke();
        return null;
    }

    private ReleaseStop? Step(int from, int to, string before)
    {
        if (_stopped is not { } stopped)
        {
            throw new InvalidOperationException("a value is recorded before it is sent");
        }

        if (Interlocked.CompareExchange(ref _step, _over, from) != from)
        {
            throw new InvalidOperationException("each step of a release is taken once, in order");
        }

        if (!Stands)
        {
            return stopped(before);
        }

        Volatile.Write(ref _step, to);
        return null;
    }
}
