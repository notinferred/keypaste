using Avalonia.Media;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.Views.Shell;
using Xunit;
using ButtonGroup = Keypaste.Desktop.Platform.MacWindowButtons.ButtonGroup;
using Frame = Keypaste.Desktop.Platform.MacWindowButtons.CgRect;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>Where macOS's close, minimize and zoom buttons go in the title bar the app draws, from the frames macOS gives them in its own.</summary>
/// <remarks>Tests have no macOS window, so what they can't see is macOS moving the buttons back; that takes the packaged app on a Mac.</remarks>
[Trait("Level", "UI")]
public sealed class MacWindowButtonsTests
{
    // As AppKit places them at a window's bottom-up coordinates: in the look since macOS 26, and in the one before it.
    private static readonly ButtonGroup _current = ButtonGroup.Measure(new Frame(9, 9, 14, 14), new Frame(32, 9, 14, 14), new Frame(55, 9, 14, 14));
    private static readonly ButtonGroup _older = ButtonGroup.Measure(new Frame(7, 6, 14, 16), new Frame(27, 6, 14, 16), new Frame(47, 6, 14, 16));

    [Theory]
    [InlineData(1, 2)]
    [InlineData(1.25, 2)]
    [InlineData(2, 2)]
    [InlineData(1, 1)]
    public Task They_sit_in_the_middle_of_the_bar(double zoom, double scale) => HeadlessSession.On(() =>
    {
        var bar = WindowChrome.TitleBarRoom * zoom;

        foreach (var group in new[] { _current, _older })
        {
            var top = group.TopIn(bar, scale);

            Assert.Equal(bar / 2, top + (group.Height / 2), 1 / scale);
            Assert.Equal(Math.Round(top * scale), top * scale);
        }
    });

    [Fact]
    public Task They_never_reach_what_the_bar_holds_beside_them() => HeadlessSession.On(() =>
    {
        foreach (var group in new[] { _current, _older })
        {
            var end = group.LeftOf(2, WindowChrome.BarPad, 1000, FlowDirection.LeftToRight) + group.Width;

            Assert.True(end < Room(), $"the zoom button ends at {end}, past the {Room()} kept for the three");
        }
    });

    [Fact]
    public void Right_to_left_they_mirror_with_close_at_the_edge()
    {
        Assert.Equal([16, 39, 62], Enumerable.Range(0, 3).Select(button => _current.LeftOf(button, 16, 1000, FlowDirection.LeftToRight)));
        Assert.Equal([970, 947, 924], Enumerable.Range(0, 3).Select(button => _current.LeftOf(button, 16, 1000, FlowDirection.RightToLeft)));
    }

    [Fact]
    public void A_group_macos_already_mirrored_measures_the_same()
    {
        var mirrored = ButtonGroup.Measure(new Frame(977, 9, 14, 14), new Frame(954, 9, 14, 14), new Frame(931, 9, 14, 14));

        Assert.Equal(_current.Offsets, mirrored.Offsets);
    }

    private static double Room() => Token.Of<double>("KpTrafficLightsRoom");
}
