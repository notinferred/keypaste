using Keypaste.Core.Audit;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// The one way a value leaves its owner: check that the unlock it was asked under still stands, record it, then check again at each
/// step it takes: as its owner sends it to the bridge, and as the bridge gives it to the agent. A browser's has the first step alone.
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
    private Func<string, ReleaseStop>? _withdrawn;
    private Func<LoggedAs, string, ReleaseStop>? _refused;
    private int _step = _unsent;
    private bool _endsSent;

    /// <summary>The unlock the request came through and its wait, when the value may be another open vault's: both must stand.</summary>
    internal (SessionLifetime Lifetime, CancellationToken Waiting)? Through { get; init; }

    /// <summary>What refuses the value by the settings of now, or null where nothing does.</summary>
    internal Func<LoggedAs?>? Stops { get; set; }

    /// <summary>What its bridge names it by, which says nothing of the value.</summary>
    internal string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>Whether the unlock still stands and nothing withdrew the request.</summary>
    internal bool Stands => lifetime.TryCommitAfter(waiting) && (Through is not { } through || through.Lifetime.TryCommitAfter(through.Waiting));

    // The unlock whose end or withdrawal stopped it, once it no longer stands.
    private SessionLifetime StoppedBy => Through is { } through && lifetime.TryCommitAfter(waiting) ? through.Lifetime : lifetime;

    /// <summary>Whether the bridge has the value and has not asked to hand it over.</summary>
    internal bool AwaitsHandOver => Volatile.Read(ref _step) == _sent;

    /// <summary>Says the release is in the log, without which it never starts.</summary>
    /// <param name="recorder">Writes the line that says it went no further, under the request and caller of now.</param>
    /// <param name="given">Called as whoever asked is about to be given the value, at its last step.</param>
    /// <param name="unsent">That line, from why; neither this nor <paramref name="given"/> may hold a value, since both are kept for as long as the bridge may ask.</param>
    /// <param name="endsSent">Whether sending it is its last step, as for a browser, whose relay asks nothing before it passes the value on.</param>
    internal void Recorded(RequestRecorder recorder, Action given, Func<AuditMethod, string, AuditRecord> unsent, bool endsSent = false)
    {
        // Taken now, since the reply is written after the flow that answers this request has ended.
        var asked = AuditRequest.CurrentOrNew;
        var caller = PipeCaller.Current;

        (_given, _endsSent) = (given, endsSent);
        _withdrawn = before =>
        {
            var (method, reason) = StoppedBefore(before);
            return new ReleaseStop(method, reason, Write(unsent(method, reason)));
        };

        // The agent is told what it is told of any refusal; the log says why.
        _refused = (why, before) => new ReleaseStop(NothingGiven.Method, NothingGiven.Reason, Write(unsent(why.Method, $"{why.Reason}, set before {before}") with { Decided = why.Decided }));

        bool Write(AuditRecord line) => recorder.Recorded(line with { Request = asked, Caller = caller });
    }

    /// <summary>What withdrew it, once it no longer stands, in the words its refusal and its line carry.</summary>
    /// <param name="before">What the withdrawal came before, such as "the login was filled".</param>
    internal (AuditMethod Method, string Reason) StoppedBefore(string before) => SessionAuthority.WithdrawnBy(StoppedBy, before);

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">It was never recorded, or was started before; the connection ends with nothing sent.</exception>
    public ReleaseStop? Start() => Step(_unsent, _endsSent ? _over : _sent, "this was sent");

    /// <summary>Lets the bridge give the agent the value it holds.</summary>
    /// <returns>Null when it may; otherwise why not.</returns>
    /// <exception cref="InvalidOperationException">The bridge holds no value of this release.</exception>
    internal ReleaseStop? HandOver() => Step(_sent, _over, "the agent was given this");

    private ReleaseStop? Step(int from, int to, string before)
    {
        if (_withdrawn is not { } withdrawn || _refused is not { } refused)
        {
            throw new InvalidOperationException("a value is recorded before it is sent");
        }

        if (Interlocked.CompareExchange(ref _step, _over, from) != from)
        {
            throw new InvalidOperationException("each step of a release is taken once, in order");
        }

        if (!Stands)
        {
            return withdrawn(before);
        }

        if (Stops?.Invoke() is { } why)
        {
            return refused(why, before);
        }

        Volatile.Write(ref _step, to);

        if (to == _over)
        {
            _given?.Invoke();
        }

        return null;
    }
}
