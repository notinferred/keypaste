using System.Globalization;
using Keypaste.Cli.Clipboard;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// The CLI's real clipboard clear, run against the fake clipboard with a clock whose deadline passes at once.
/// </summary>
[Trait("Level", "Unit")]
public sealed class BlockingClearStrategyTests : IDisposable
{
    private const string _secret = "the-copied-secret";

    private static readonly TimeSpan _delay = TimeSpan.FromSeconds(20);

    private readonly FakeClipboard _clipboard = new();
    private readonly StringWriter _status = new(CultureInfo.InvariantCulture);

    public BlockingClearStrategyTests() => _clipboard.TrySet(_secret, clearedLater: true, out _);

    /// <summary>Whether the wait ends at its deadline or on Ctrl+C, which decide alike.</summary>
    public static TheoryData<bool> Endings { get; } = [false, true];

    [Theory]
    [MemberData(nameof(Endings))]
    public void A_clipboard_still_holding_the_secret_is_cleared(bool interrupted)
    {
        Assert.Null(Clear(interrupted));

        Assert.Null(_clipboard.Content);
        Assert.Equal(1, _clipboard.ClearCount);
        Assert.Contains("Clipboard cleared.", _status.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Whatever was copied while keypaste waited stays, the same text included, since that is another copy.</summary>
    [Theory]
    [InlineData("what-the-person-copied", false)]
    [InlineData("what-the-person-copied", true)]
    [InlineData(_secret, false)]
    [InlineData(_secret, true)]
    public void Something_copied_during_the_wait_is_left_alone(string copied, bool interrupted)
    {
        Assert.Null(Clear(interrupted, () => _clipboard.ReplaceExternally(copied)));

        Assert.Equal(copied, _clipboard.Content);
        Assert.Equal(0, _clipboard.ClearCount);
        Assert.Contains("Clipboard changed since the copy; leaving it alone.", _status.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Endings))]
    public void A_clipboard_the_system_cannot_judge_is_cleared(bool interrupted)
    {
        _clipboard.CannotSay = true;

        Assert.Null(Clear(interrupted));

        Assert.Null(_clipboard.Content);
    }

    [Fact]
    public void A_refused_clear_is_tried_again()
    {
        _clipboard.RefusedClears = 3;

        Assert.Null(Clear());

        Assert.Null(_clipboard.Content);
        Assert.Contains("Clipboard cleared.", _status.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Something_copied_between_two_tries_is_left_alone()
    {
        _clipboard.RefusedClears = 1;
        _clipboard.OnRefusedClear = () => _clipboard.ReplaceExternally("what-the-person-copied");

        Assert.Null(Clear());

        Assert.Equal("what-the-person-copied", _clipboard.Content);
    }

    /// <summary>The tries end, and a clear that never worked is never reported as done.</summary>
    [Fact]
    public void A_clear_refused_every_time_gives_its_reason()
    {
        _clipboard.RefusedClears = int.MaxValue;

        Assert.Equal("another program is holding the clipboard", Clear());

        Assert.Equal(_secret, _clipboard.Content);
        Assert.Equal(int.MaxValue - 10, _clipboard.RefusedClears);
        Assert.DoesNotContain("cleared", _status.ToString(), StringComparison.Ordinal);
    }

    public void Dispose() => _status.Dispose();

    private string? Clear(bool interrupted = false, Action? duringTheWait = null)
    {
        var clock = new DeadlineClock { BeforeDeadline = duringTheWait, Held = interrupted };
        var strategy = new BlockingClearStrategy(clock, interrupt =>
        {
            clock.OnHeld = interrupt;
            return new StringWriter(CultureInfo.InvariantCulture);
        });

        var failure = strategy.ClearAfter(_clipboard, _delay, _status);

        Assert.Equal(_delay, clock.FirstDueTime);
        return failure;
    }

    /// <summary>A clock whose timers fire as soon as they are made, or whose first never does and is interrupted instead.</summary>
    private sealed class DeadlineClock : TimeProvider
    {
        /// <summary>Runs during the wait, before it ends, so a test can change the clipboard underneath.</summary>
        internal Action? BeforeDeadline { get; init; }

        /// <summary>Whether the first timer never fires.</summary>
        internal bool Held { get; init; }

        /// <summary>What interrupts the wait the held timer counts.</summary>
        internal Action? OnHeld { get; set; }

        /// <summary>The delay the first timer was made with.</summary>
        internal TimeSpan? FirstDueTime { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ArgumentNullException.ThrowIfNull(callback);

            if (FirstDueTime is null)
            {
                FirstDueTime = dueTime;
                BeforeDeadline?.Invoke();

                if (Held)
                {
                    OnHeld!();
                    return new FiredTimer();
                }
            }

            callback(state);
            return new FiredTimer();
        }

        private sealed class FiredTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
