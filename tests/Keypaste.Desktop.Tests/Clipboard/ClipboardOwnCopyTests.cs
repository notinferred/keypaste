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
        var list = Holding(DataTransferItem.CreateText("a shopping list"));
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

    /// <summary>Windows refuses a write while another program holds the clipboard open, and keeps the copy before it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_Windows_refuses_takes_back_the_secret_before_it(bool fromAnotherWindow)
    {
        var system = DispatchProxy.Create<IClipboard, BusyClipboard>();
        var busy = (BusyClipboard)(object)system;
        using var countdown = new ClipboardCountdown(new AvaloniaClipboard(() => system), new ManualClock(AppClock.Start));
        using var other = new ClipboardCountdown(new AvaloniaClipboard(() => system), new ManualClock(AppClock.Start));
        await countdown.CopyAsync(_secret, "Password");
        Assert.NotNull(busy.Held);

        busy.Refuses = true;
        await (fromAnotherWindow ? other : countdown).CopyAsync("SENTINEL-REFUSED-COPY-51c2aa", "STRIPE_KEY");
        await countdown.CloseAsync();

        Assert.Null(busy.Held);
    }

    [Fact]
    public async Task A_system_that_gives_no_answer_gets_the_clear()
    {
        var system = DispatchProxy.Create<IClipboard, BusyClipboard>();
        var busy = (BusyClipboard)(object)system;
        using var countdown = new ClipboardCountdown(new AvaloniaClipboard(() => system), new ManualClock(AppClock.Start));
        await countdown.CopyAsync(_secret, "Password");

        busy.Mute = true;
        await countdown.CloseAsync();

        Assert.Null(busy.Held);
    }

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

    /// <summary>Avalonia's clipboard over a system that can refuse a write: it names the newest transfer whether or not that one landed.</summary>
    public class BusyClipboard : DispatchProxy
    {
        private const int _openElsewhere = unchecked((int)0x800401D0);

        private IAsyncDataTransfer? _newest;

        internal bool Refuses { get; set; }

        internal bool Mute { get; set; }

        internal IAsyncDataTransfer? Held { get; private set; }

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IClipboard.SetDataAsync):
                    _newest = (IAsyncDataTransfer?)args![0];
                    if (Refuses)
                    {
                        return Task.FromException(Marshal.GetExceptionForHR(_openElsewhere)!);
                    }

                    Held = _newest;
                    return Task.CompletedTask;
                case nameof(IClipboard.TryGetInProcessDataAsync):
                    return Mute
                        ? Task.FromException<IAsyncDataTransfer?>(new TimeoutException())
                        : Task.FromResult(Held is null ? null : _newest);
                case nameof(IClipboard.ClearAsync):
                    Held = _newest = null;
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}
