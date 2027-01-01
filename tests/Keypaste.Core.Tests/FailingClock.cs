namespace Keypaste.Core.Tests;

/// <summary>A clock that can be made to throw, which stops whatever asks it for the time, such as an upgrade part way.</summary>
/// <remarks>It picks its place by counting, since an optimized build leaves a method out of the stack trace once it inlines it or ends it by jumping to the one it calls last.</remarks>
internal sealed class FailingClock(TimeProvider clock) : TimeProvider
{
    /// <summary>What it throws with, which nothing may show.</summary>
    internal const string Message = "SENTINEL-NO-TIME";

    /// <summary>Whether asking for the time throws.</summary>
    internal bool Fails { get; set; }

    /// <summary>How many more times it is asked before it throws, counted down while <see cref="Fails"/>.</summary>
    internal int LetsThrough { get; set; }

    /// <summary>What it throws.</summary>
    internal Func<Exception> Throws { get; set; } = () => new InvalidOperationException(Message);

    public override long TimestampFrequency => clock.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => clock.LocalTimeZone;

    public override DateTimeOffset GetUtcNow() => Fails && LetsThrough-- <= 0 ? throw Throws() : clock.GetUtcNow();

    public override long GetTimestamp() => clock.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => clock.CreateTimer(callback, state, dueTime, period);
}
