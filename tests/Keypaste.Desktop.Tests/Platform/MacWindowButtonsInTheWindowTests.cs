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

    /// <param name="asPackaged">Whether the program names the macOS SDK the packaged app names, which macOS draws and spaces its buttons by.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_buttons_stay_centred_at_the_side_the_window_reads_from(bool asPackaged)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The window buttons are macOS's.");

        var readings = await ReadAsync(asPackaged);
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

    private static async Task<List<UnshownMacWindow.Reading>> ReadAsync(bool asPackaged)
    {
        var host = asPackaged ? await UnshownMacWindow.StampAsync() : Environment.ProcessPath!;

        try
        {
            return [.. (await UnshownMacWindow.AskAsync("1", host)).Select(line => JsonSerializer.Deserialize<UnshownMacWindow.Reading>(line)!)];
        }
        finally
        {
            if (asPackaged)
            {
                File.Delete(host);
            }
        }
    }
}
