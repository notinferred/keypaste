using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Xunit;

namespace Keypaste.Desktop.Tests.Clipboard;

/// <summary>
/// Another program can hold the Windows clipboard open and refuse a clear. The copy stays keypaste's to clear until it is gone, whatever ended its
/// countdown, and nothing copied meanwhile is cleared with it.
/// </summary>
[Trait("Level", "Unit")]
public sealed class RefusedClearTests
{
    private const string _secret = "SENTINEL-REFUSED-CLEAR-c4e817";

    private static readonly TimeSpan _again = TimeSpan.FromSeconds(5);

    private readonly HeldClipboard _clipboard = new();
    private readonly ManualClock _clock = new(AppClock.Start);

    public static TheoryData<string> Ends => ["countdown", "clear now", "lock", "refused copy", "refused plain copy"];

    [Theory]
    [MemberData(nameof(Ends))]
    public async Task A_refused_clear_is_tried_again_until_the_copy_is_gone(string end)
    {
        using var countdown = await RefusedAsync(end);

        _clock.Advance(_again);
        await countdown.SettledAsync();
        Assert.Equal(_secret, _clipboard.Content);

        _clipboard.ClearFails = false;
        _clock.Advance(_again);
        await countdown.SettledAsync();
        Assert.Null(_clipboard.Content);

        _clock.Advance(_again * 3);
        await countdown.SettledAsync();
        Assert.Equal(1, _clipboard.ClearCount);
        Assert.Equal(0, _clock.PendingTimers);
    }

    [Theory]
    [MemberData(nameof(Ends))]
    public async Task Something_copied_after_a_refused_clear_is_kept(string end)
    {
        using var countdown = await RefusedAsync(end);

        _clipboard.ReplaceExternally("a shopping list");
        _clipboard.ClearFails = false;
        _clock.Advance(_again * 3);
        await countdown.SettledAsync();
        await countdown.CloseAsync();

        Assert.Equal("a shopping list", _clipboard.Content);
        Assert.Equal(0, _clipboard.ClearCount);
    }

    [Theory]
    [MemberData(nameof(Ends))]
    public async Task A_quit_tries_a_refused_clear_again(string end)
    {
        using var countdown = await RefusedAsync(end);

        _clipboard.ClearFails = false;
        await countdown.CloseAsync();

        Assert.Null(_clipboard.Content);
    }

    [Fact]
    public async Task A_quit_waits_while_its_clear_is_refused()
    {
        using var countdown = new ClipboardCountdown(_clipboard, _clock);
        await countdown.CopyAsync(_secret, "Password");
        _clipboard.ClearFails = true;

        var quit = countdown.CloseAsync();
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(quit.IsCompleted);

        _clipboard.ClearFails = false;
        _clock.Advance(TimeSpan.FromSeconds(1));
        await quit;

        Assert.Null(_clipboard.Content);
    }

    /// <summary>A quit that waited for a save has the clipboard given back meanwhile, so the two waits are one. A copy made since, or a quit after the person stayed, gets the whole wait again.</summary>
    [Theory]
    [InlineData("nothing")]
    [InlineData("copied")]
    [InlineData("stayed")]
    public async Task A_quit_that_waited_already_waits_only_for_the_rest(string since)
    {
        using var countdown = new ClipboardCountdown(_clipboard, _clock);
        await countdown.CopyAsync(_secret, "Password");
        _clipboard.ClearFails = true;
        countdown.BeginQuit();
        await countdown.SettledAsync();
        _clock.Advance(TimeSpan.FromSeconds(4));

        if (since == "copied")
        {
            await countdown.CopyAsync("another-made-up-secret", "Password");
        }
        else if (since == "stayed")
        {
            countdown.EndQuit();
        }

        var quit = countdown.CloseAsync();
        _clock.Advance(TimeSpan.FromSeconds(1.5));

        Assert.Equal(since == "nothing", await Task.WhenAny(quit, Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken)) == quit);
        _clock.Advance(ClipboardCountdown.QuitWaits);
        await quit;
    }

    /// <summary>A clipboard that never lets go, or never answers, cannot keep the app from ending.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_quit_waits_five_seconds_at_most(bool neverAnswers)
    {
        using var countdown = new ClipboardCountdown(_clipboard, _clock);
        await countdown.CopyAsync(_secret, "Password");
        _clipboard.ClearFails = true;
        _clipboard.HoldWrites = neverAnswers;

        var quit = countdown.CloseAsync();

        for (var i = 0; i < 9; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Yield();
        }

        Assert.False(quit.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await quit.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(_secret, _clipboard.Content);
    }

    /// <summary>The toast went away as if the copy were gone, while it was still there to paste.</summary>
    [Fact]
    public async Task The_toast_says_the_copy_is_still_there_until_it_is_gone()
    {
        using var countdown = await RefusedAsync("clear now");
        Assert.True(countdown.IsVisible);
        Assert.NotNull(countdown.Failure);
        Assert.DoesNotContain(_secret, countdown.Failure, StringComparison.Ordinal);

        countdown.DismissCommand.Execute(null);
        _clock.Advance(_again);
        await countdown.SettledAsync();
        Assert.False(countdown.IsVisible);

        _clipboard.ClearFails = false;
        _clock.Advance(_again);
        await countdown.SettledAsync();
        Assert.Null(countdown.Failure);
    }

    [Fact]
    public async Task A_new_copy_after_a_refused_clear_keeps_its_whole_time()
    {
        using var countdown = await RefusedAsync("clear now");
        _clipboard.ClearFails = false;
        await countdown.CopyAsync("SENTINEL-NEWER-COPY-09ad55", "STRIPE_KEY");

        _clock.Advance(TimeSpan.FromSeconds(14));
        await countdown.SettledAsync();
        Assert.NotNull(_clipboard.Content);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await countdown.SettledAsync();
        Assert.Null(_clipboard.Content);
    }

    [Fact]
    public async Task A_try_that_waited_behind_a_new_copy_leaves_it()
    {
        using var countdown = await RefusedAsync("clear now");
        _clipboard.ClearFails = false;
        _clipboard.HoldWrites = true;
        var copy = countdown.CopyAsync("SENTINEL-NEWER-COPY-09ad55", "STRIPE_KEY");
        _clock.Advance(_again);

        _clipboard.HoldWrites = false;
        _clipboard.ReleaseWrites();
        await copy;
        await countdown.SettledAsync();

        Assert.NotNull(_clipboard.Content);
        Assert.True(countdown.IsCounting);
    }

    private async Task<ClipboardCountdown> RefusedAsync(string end)
    {
        var countdown = new ClipboardCountdown(_clipboard, _clock);
        await countdown.CopyAsync(_secret, "Password");
        _clipboard.ClearFails = true;

        switch (end)
        {
            case "countdown":
                _clock.Advance(TimeSpan.FromSeconds(15));
                break;
            case "clear now":
                await countdown.ClearNowAsync();
                break;
            case "lock":
                countdown.Dispose();
                break;
            case "refused copy":
                _clipboard.SetFails = true;
                await countdown.CopyAsync("SENTINEL-NEVER-LANDED-1b6f20", "STRIPE_KEY");
                break;
            case "refused plain copy":
                _clipboard.SetFails = true;
                await countdown.CopyPlainAsync("keypaste run billing -- ", "Run command");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(end));
        }

        await countdown.SettledAsync();
        Assert.Equal(_secret, _clipboard.Content);
        return countdown;
    }
}
