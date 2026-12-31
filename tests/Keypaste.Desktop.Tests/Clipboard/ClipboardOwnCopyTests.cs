using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Keypaste.Core.Clipboard;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Xunit;

namespace Keypaste.Desktop.Tests.Clipboard;

/// <summary>
/// However a copy ends, keypaste clears the clipboard only while it still holds that copy, and finds out without reading it, since macOS can ask the
/// person before a read or refuse one.
/// </summary>
/// <remarks>The adapter runs over the headless platform's clipboard, which answers whether a copy is still there as macOS, Windows and X11 do.</remarks>
[Trait("Level", "UI")]
public sealed class ClipboardOwnCopyTests
{
    private const string _secret = "SENTINEL-OWN-COPY-3d81f6";

    public static TheoryData<string> Ends => ["countdown", "clear now", "lock", "quit"];

    [Theory]
    [MemberData(nameof(Ends))]
    public Task A_copy_still_there_is_cleared(string end) => HeadlessSession.On(async () =>
    {
        using var copy = await Copied.StartAsync();

        await copy.EndAsync(end);

        Assert.Null(await copy.System.TryGetDataAsync());
    });

    [Theory]
    [MemberData(nameof(Ends))]
    public Task Text_copied_since_is_kept(string end) => HeadlessSession.On(async () =>
    {
        using var copy = await Copied.StartAsync();
        using var list = Holding(DataTransferItem.CreateText("a shopping list"));
        await copy.System.SetDataAsync(list);

        await copy.EndAsync(end);

        Assert.Same(list, await copy.System.TryGetInProcessDataAsync());
    });

    [Theory]
    [MemberData(nameof(Ends))]
    public Task An_image_copied_since_is_kept(string end) => HeadlessSession.On(async () =>
    {
        using var copy = await Copied.StartAsync();
        var image = Holding(DataTransferItem.Create(DataFormat.CreateBytesPlatformFormat("public.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        await copy.System.SetDataAsync(image);

        await copy.EndAsync(end);

        Assert.Same(image, await copy.System.TryGetInProcessDataAsync());
    });

    /// <summary>A refused read gives text that is offered and then is not there, which must not pass for a clipboard that still holds the secret.</summary>
    [Theory]
    [MemberData(nameof(Ends))]
    public Task Text_macOS_would_refuse_to_show_is_kept_and_never_asked_for(string end) => HeadlessSession.On(async () =>
    {
        using var copy = await Copied.StartAsync();
        var reads = 0;
        var refused = Holding(DataTransferItem.Create(DataFormat.Text, () =>
        {
            reads++;
            return null;
        }));
        await copy.System.SetDataAsync(refused);

        await copy.EndAsync(end);

        Assert.Same(refused, await copy.System.TryGetInProcessDataAsync());
        Assert.Equal(0, reads);
    });

    /// <summary>A program that copies the secret again makes a copy of its own, which only reading the clipboard could tell from any other.</summary>
    [Fact]
    public Task The_same_secret_copied_again_by_another_program_is_kept() => HeadlessSession.On(async () =>
    {
        using var copy = await Copied.StartAsync();
        var again = Holding(DataTransferItem.CreateText(_secret));
        await copy.System.SetDataAsync(again);

        await copy.EndAsync("countdown");

        Assert.Same(again, await copy.System.TryGetInProcessDataAsync());
    });

    [Fact]
    public Task A_second_copy_is_cleared_at_its_own_deadline() => HeadlessSession.On(async () =>
    {
        using var copy = await Copied.StartAsync();
        copy.Clock.Advance(TimeSpan.FromSeconds(10));
        await copy.Countdown.CopyAsync("SENTINEL-SECOND-COPY-77b0c4", "STRIPE_KEY");

        copy.Clock.Advance(TimeSpan.FromSeconds(10));
        await copy.Countdown.SettledAsync();
        Assert.NotNull(await copy.System.TryGetDataAsync());

        copy.Clock.Advance(TimeSpan.FromSeconds(5));
        await copy.Countdown.SettledAsync();
        Assert.Null(await copy.System.TryGetDataAsync());
    });

    /// <summary>
    /// Windows refuses writes and clears while another program holds the clipboard open, and keeps the copy before them. Avalonia then names
    /// the refused copy as the newest, and forgets every copy once a clear of its own is refused.
    /// </summary>
    [Theory]
    [InlineData("the same window")]
    [InlineData("another window")]
    [InlineData("a text box")]
    [InlineData("nothing")]
    public Task A_secret_Windows_would_not_clear_is_cleared_once_it_can_be(string refused) => HeadlessSession.On(async () =>
    {
        var busy = new Busy();
        using var countdown = busy.Countdown();
        using var other = busy.Countdown();
        await countdown.CopyAsync(_secret, "Password");
        busy.Clipboard.Refuses = true;

        switch (refused)
        {
            case "the same window":
                await countdown.CopyAsync("SENTINEL-REFUSED-COPY-51c2aa", "STRIPE_KEY");
                break;
            case "another window":
                await other.CopyAsync("SENTINEL-REFUSED-COPY-51c2aa", "STRIPE_KEY");
                break;
            case "a text box":
                await TextCopies.CutAsync(Selected("a note"), busy.Adapter());
                break;
        }

        await countdown.ClearNowAsync();
        Assert.NotNull(busy.Clipboard.Held);

        busy.Clipboard.Refuses = false;
        busy.Clock.Advance(ClipboardCountdown.TriesAgainEvery);
        await countdown.SettledAsync();
        Assert.Null(busy.Clipboard.Held);
    });

    /// <summary>Windows takes a copy only once the other program lets go, and until then Avalonia already answers with it.</summary>
    [Theory]
    [InlineData("countdown")]
    [InlineData("retry")]
    [InlineData("quit")]
    public async Task A_secret_is_still_cleared_when_its_time_ends_while_a_text_copy_waits(string end)
    {
        var busy = new Busy();
        using var countdown = busy.Countdown();
        await countdown.CopyAsync(_secret, "Password");
        busy.Clipboard.Refuses = true;

        if (end == "retry")
        {
            await countdown.ClearNowAsync();
        }

        busy.Clipboard.Waits = true;
        var copying = busy.Adapter().TrySetPlainAsync("a note");
        var ending = end == "quit" ? countdown.CloseAsync() : Task.CompletedTask;
        busy.Clock.Advance(end == "quit" ? TimeSpan.Zero : ClipboardClear.DefaultWindow);
        Assert.True(countdown.IsUnfinished);
        Assert.NotNull(busy.Clipboard.Held);

        busy.Clipboard.GiveUp();
        Assert.False(await copying);
        busy.Clipboard.Refuses = false;
        await Eventually.HoldsAsync(
            () =>
            {
                busy.Clock.Advance(TimeSpan.FromMilliseconds(500));
                return !countdown.IsUnfinished;
            },
            TimeSpan.FromSeconds(10),
            "the countdown never finished");
        await ending;

        Assert.Null(busy.Clipboard.Held);
    }

    [Fact]
    public async Task A_text_copy_that_lands_after_waiting_is_kept()
    {
        var busy = new Busy();
        using var countdown = busy.Countdown();
        await countdown.CopyAsync(_secret, "Password");
        busy.Clipboard.Waits = true;
        var copying = busy.Adapter().TrySetPlainAsync("a note");
        var clearing = countdown.ClearNowAsync();

        busy.Clipboard.Land();
        Assert.True(await copying);
        await clearing;

        Assert.NotNull(busy.Clipboard.Held);
        Assert.False(countdown.IsUnfinished);
    }

    /// <summary>Each would otherwise be tried for a second in turn, long after the person copied something else in another program.</summary>
    [Fact]
    public async Task Of_text_copies_that_wait_only_the_newest_is_written()
    {
        var busy = new Busy();
        busy.Clipboard.Waits = true;
        var copying = new[] { "one", "two", "three", "four", "five" }.Select(text => busy.Adapter().TrySetPlainAsync(text)).ToArray();

        busy.Clipboard.GiveUp();

        var written = await Task.WhenAll(copying);
        Assert.Equal([false, false, false, false, true], written);
        Assert.Equal(2, busy.Clipboard.Writes);
    }

    [Fact]
    public async Task A_secret_and_a_clear_that_wait_are_not_given_up_for_a_newer_text_copy()
    {
        var busy = new Busy();
        using var earlier = busy.Countdown();
        using var countdown = busy.Countdown();
        await earlier.CopyAsync(_secret, "Password");
        busy.Clipboard.Waits = true;
        var first = busy.Adapter().TrySetPlainAsync("one");
        var clearing = earlier.ClearNowAsync();
        var copying = countdown.CopyAsync("SENTINEL-WAITED-COPY-90be13", "STRIPE_KEY");
        var second = busy.Adapter().TrySetPlainAsync("two");
        var third = busy.Adapter().TrySetPlainAsync("three");

        busy.Clipboard.GiveUp();
        await clearing;
        Assert.True(await copying);

        var written = await Task.WhenAll(first, second, third);
        Assert.Equal([false, false, true], written);
        Assert.False(earlier.IsUnfinished);
        Assert.Equal(1, countdown.CopyRequests);

        // The first secret, the text refused, the second secret and the newest text.
        Assert.Equal(4, busy.Clipboard.Writes);
    }

    /// <summary>A lock can leave a countdown still trying while the next unlock's copies a secret of its own.</summary>
    [Fact]
    public async Task A_secret_that_waited_through_an_earlier_ones_clear_is_cleared_too()
    {
        var busy = new Busy();
        using var earlier = busy.Countdown();
        using var countdown = busy.Countdown();
        await earlier.CopyAsync(_secret, "Password");
        busy.Clipboard.Waits = true;
        var copying = countdown.CopyAsync("SENTINEL-WAITED-COPY-90be13", "STRIPE_KEY");
        var clearing = earlier.ClearNowAsync();

        busy.Clipboard.Land();
        await copying;
        await clearing;
        Assert.NotNull(busy.Clipboard.Held);

        await countdown.ClearNowAsync();
        Assert.Null(busy.Clipboard.Held);
    }

    [Fact]
    public async Task Something_copied_while_Windows_would_not_clear_is_kept()
    {
        var busy = new Busy();
        using var countdown = busy.Countdown();
        await countdown.CopyAsync(_secret, "Password");
        busy.Clipboard.Refuses = true;
        await countdown.ClearNowAsync();

        using var list = Holding(DataTransferItem.CreateText("a shopping list"));
        busy.Clipboard.CopyElsewhere(list);
        busy.Clipboard.Refuses = false;
        busy.Clock.Advance(ClipboardCountdown.TriesAgainEvery);
        await countdown.SettledAsync();

        Assert.Same(list, busy.Clipboard.Held);
    }

    /// <summary>What another program copies between keypaste's question and its clear.</summary>
    [Fact]
    public async Task Something_copied_as_the_clipboard_is_opened_is_kept()
    {
        var busy = new Busy();
        using var countdown = busy.Countdown();
        await countdown.CopyAsync(_secret, "Password");
        using var list = Holding(DataTransferItem.CreateText("a shopping list"));
        busy.Opening = () => busy.Clipboard.CopyElsewhere(list);

        await countdown.ClearNowAsync();

        Assert.Same(list, busy.Clipboard.Held);
        Assert.False(countdown.IsUnfinished);
    }

    [Fact]
    public async Task A_system_that_gives_no_answer_gets_the_clear()
    {
        var busy = new Busy();
        using var countdown = busy.Countdown();
        await countdown.CopyAsync(_secret, "Password");

        busy.Clipboard.Mute = true;
        await countdown.CloseAsync();

        Assert.Null(busy.Clipboard.Held);
    }

    private static TextBox Selected(string text) => new() { Text = text, SelectionStart = 0, SelectionEnd = text.Length };

    private static DataTransfer Holding(DataTransferItem item)
    {
        var transfer = new DataTransfer();
        transfer.Add(item);
        return transfer;
    }

    /// <summary>A secret copied through the countdown in a window of its own.</summary>
    private sealed class Copied : IDisposable
    {
        private readonly Window _window = new();

        private Copied()
        {
            _window.Show();
            Countdown = new ClipboardCountdown(new AvaloniaClipboard(_window), Clock);
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal ClipboardCountdown Countdown { get; }

        internal IClipboard System => _window.Clipboard!;

        internal static async Task<Copied> StartAsync()
        {
            var copied = new Copied();
            await copied.Countdown.CopyAsync(_secret, "Password");
            Assert.True(copied.Countdown.IsCounting);
            return copied;
        }

        internal Task EndAsync(string end)
        {
            switch (end)
            {
                case "countdown":
                    Clock.Advance(ClipboardClear.DefaultWindow);
                    return Countdown.SettledAsync();
                case "clear now":
                    return Countdown.ClearNowAsync();
                case "lock":
                    Countdown.Dispose();
                    return Countdown.SettledAsync();
                case "quit":
                    return Countdown.CloseAsync();
                default:
                    throw new ArgumentOutOfRangeException(nameof(end));
            }
        }

        public void Dispose()
        {
            Countdown.Dispose();
            _window.Close();
        }
    }

    /// <summary>Windows' clipboard as Avalonia and <see cref="WindowsClipboardHold"/> meet it, which another program can hold open.</summary>
    private sealed class Busy
    {
        private readonly IClipboard _system = DispatchProxy.Create<IClipboard, BusyClipboard>();

        internal BusyClipboard Clipboard => (BusyClipboard)(object)_system;

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal Action? Opening { get; set; }

        internal AvaloniaClipboard Adapter() => new(() => _system, () =>
        {
            Opening?.Invoke();
            return Task.FromResult<IClipboardHold?>(Clipboard.Refuses ? null : new Hold(Clipboard));
        });

        internal ClipboardCountdown Countdown() => new(Adapter(), Clock);
    }

    private sealed class Hold(BusyClipboard clipboard) : IClipboardHold
    {
        public void Empty() => clipboard.CopyElsewhere(null);

        public void Dispose()
        {
        }
    }

    /// <summary>Avalonia's clipboard over a system that can refuse a write or a clear, keeping of its own copies what Avalonia keeps.</summary>
    public class BusyClipboard : DispatchProxy
    {
        private const int _openElsewhere = unchecked((int)0x800401D0);

        private IAsyncDataTransfer? _newest;
        private IAsyncDataTransfer? _waiting;
        private TaskCompletionSource? _write;
        private bool _ours;

        internal bool Refuses { get; set; }

        /// <summary>Whether a write waits, as Avalonia's does for a second, until <see cref="Land"/> or <see cref="GiveUp"/>.</summary>
        internal bool Waits { get; set; }

        internal bool Mute { get; set; }

        internal int Writes { get; private set; }

        internal IAsyncDataTransfer? Held { get; private set; }

        internal void CopyElsewhere(IAsyncDataTransfer? transfer)
        {
            Held = transfer;
            _ours = false;
        }

        internal void Land()
        {
            Waits = false;
            Held = _waiting;
            _ours = true;
            _write!.SetResult();
        }

        internal void GiveUp()
        {
            Waits = false;
            _write!.SetException(Marshal.GetExceptionForHR(_openElsewhere)!);
        }

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IClipboard.SetDataAsync):
                    Writes++;
                    _newest = (IAsyncDataTransfer?)args![0];
                    if (Waits)
                    {
                        _waiting = _newest;
                        _write = new TaskCompletionSource();
                        return _write.Task;
                    }

                    if (Refuses)
                    {
                        return Task.FromException(Marshal.GetExceptionForHR(_openElsewhere)!);
                    }

                    Held = _newest;
                    _ours = true;
                    return Task.CompletedTask;
                case nameof(IClipboard.TryGetInProcessDataAsync):
                    if (Mute)
                    {
                        return Task.FromException<IAsyncDataTransfer?>(new TimeoutException());
                    }

                    _newest = _ours ? _newest : null;
                    return Task.FromResult(_newest);
                case nameof(IClipboard.ClearAsync):
                    _newest = null;
                    if (Refuses)
                    {
                        return Task.FromException(new TimeoutException());
                    }

                    CopyElsewhere(null);
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}
