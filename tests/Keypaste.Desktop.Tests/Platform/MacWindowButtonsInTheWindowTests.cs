using System.Text.Json;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>The app's main window keeps macOS's buttons in the middle of its title bar through each change macOS answers by putting them back.</summary>
/// <remarks>The window is real and never shown (<see cref="UnshownMacWindow"/>), so full screen, clicks and what is drawn stay unseen here.</remarks>
[Trait("Level", "Process")]
public sealed class MacWindowButtonsInTheWindowTests
{
    private static readonly string[] _steps =
        ["made", "resized", "text at 200%", "text at 200%, resized", "text back at 100%", "right to left", "right to left, resized"];

    [Fact]
    public async Task The_buttons_stay_centred_at_the_side_the_window_reads_from()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The window buttons are macOS's.");

        var readings = await ReadAsync();
        var (room, inset) = (0.0, 0.0);
        await HeadlessSession.On(() =>
        {
            room = WindowChrome.TitleBarRoom;
            inset = WindowChrome.BarPad;
        });

        Assert.Equal(_steps, readings.Select(reading => reading.Step));
        Assert.All(readings, reading =>
        {
            Assert.All(reading.Middle, middle => Assert.Equal(room * reading.Zoom / 2, middle, 1.0));

            var close = reading.Step.StartsWith("right to left", StringComparison.Ordinal)
                ? reading.WindowWidth - reading.Left[0] - reading.ButtonWidth
                : reading.Left[0];
            Assert.Equal(inset, close, 0.5);
        });
    }

    private static async Task<List<UnshownMacWindow.Reading>> ReadAsync() =>
        [.. (await UnshownMacWindow.AskAsync("1", Environment.ProcessPath!)).Select(line => JsonSerializer.Deserialize<UnshownMacWindow.Reading>(line)!)];
}
