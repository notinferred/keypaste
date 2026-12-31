namespace Keypaste.Core.Tests;

/// <summary>A clock that can be made to throw, which stops whatever asks it for the time, such as an upgrade part way.</summary>
internal sealed class FailingClock(TimeProvider clock) : TimeProvider
{
    /// <summary>What it throws with, which nothing may show.</summary>
    internal const string Message = "SENTINEL-NO-TIME";

    /// <summary>Whether asking for the time throws.</summary>
    internal bool Fails { get; set; }

    public override long TimestampFrequency => clock.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => clock.LocalTimeZone;

    public override DateTimeOffset GetUtcNow() => Fails ? throw new InvalidOperationException(Message) : clock.GetUtcNow();

    public override long GetTimestamp() => clock.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => clock.CreateTimer(callback, state, dueTime, period);
}
