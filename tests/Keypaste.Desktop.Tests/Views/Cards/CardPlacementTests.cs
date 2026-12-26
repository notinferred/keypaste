using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Cards;

/// <summary>
/// Where a card opens: 14 px in and 8 under the menu bar on macOS, 12 in from the side and the top on Windows, 8 in and 8 under the
/// top bar on Linux (114, 502, 504), and never past the work area, at any size, scale or taskbar place.
/// </summary>
[Trait("Level", "UI")]
public sealed class CardPlacementTests
{
    private static readonly Thickness _band = new(24, 8, 24, 24);

    // The card itself, in the screen's units: its window without the shadow band.
    private static Rect Card(PixelPoint at, Size window, Thickness band, double scaling) =>
        new Rect(at.X, at.Y, Math.Ceiling(window.Width * scaling), Math.Ceiling(window.Height * scaling)).Deflate(band * scaling);

    [Fact]
    public Task Each_system_s_card_opens_where_its_drawing_has_it() => HeadlessSession.On(() =>
    {
        // The desks drawn are 1280 by 800, under a 26 px menu bar, over a 44 px taskbar and under a 28 px top bar.
        var mac = CardPlacement.At(new ScreenArea(new PixelRect(0, 26, 1280, 774), 1), new Size(428, 217), _band, Token.Of<Thickness>("KpCardGapMac"));
        var windows = CardPlacement.At(new ScreenArea(new PixelRect(0, 0, 1280, 756), 1), new Size(428, 366), _band, Token.Of<Thickness>("KpCardGapWindows"));
        var linux = CardPlacement.At(new ScreenArea(new PixelRect(0, 28, 1280, 772), 1), new Size(428, 366), _band, Token.Of<Thickness>("KpCardGapLinux"));

        Assert.Equal(new Rect(886, 34, 380, 185), Card(mac, new Size(428, 217), _band, 1));
        Assert.Equal(new Rect(888, 12, 380, 334), Card(windows, new Size(428, 366), _band, 1));
        Assert.Equal(new Rect(892, 36, 380, 334), Card(linux, new Size(428, 366), _band, 1));
    });

    /// <summary>Under a known icon the card is centred on it, and stops at the side's gap where the icon is nearer the edge than half a card.</summary>
    [Fact]
    public Task A_card_is_centred_under_the_menu_bar_s_icon_and_kept_on_the_screen() => HeadlessSession.On(() =>
    {
        var area = new ScreenArea(new PixelRect(0, 25, 1600, 975), 1);
        var gap = Token.Of<Thickness>("KpCardGapMac");
        Rect Under(int icon) => Card(CardPlacement.At(area, new Size(428, 217), _band, gap, new PixelRect(icon, 0, 20, 24)), new Size(428, 217), _band, 1);

        Assert.Equal(1210, Under(1200).Center.X);
        Assert.Equal(1600 - 14, Under(1580).Right);
        Assert.Equal(14, Under(3).X);
    });

    /// <summary>The frames macOS 26 gave for the icon: placed, not placed yet, and with no room in the bar; and one in the bar of another screen.</summary>
    [Theory]
    [InlineData(763, 0, 38, 30, true)]
    [InlineData(0, 768, 38, 0, false)]
    [InlineData(-1131, 0, 38, 30, false)]
    [InlineData(1400, 0, 38, 30, false)]
    [InlineData(763, -30, 38, 30, false)]
    public void An_icon_counts_only_in_the_menu_bar_of_the_card_s_screen(int x, int y, int width, int height, bool counts) =>
        Assert.Equal(counts, CardPlacement.IsInMenuBar(new PixelRect(x, y, width, height), new PixelRect(0, 0, 1024, 768), new PixelRect(0, 31, 1024, 674)));

    public static TheoryData<string, int, double, int, bool> Screens()
    {
        var data = new TheoryData<string, int, double, int, bool>();

        foreach (var system in new[] { "Mac", "Windows", "Linux" })
        {
            foreach (var side in new[] { 0, 1, 2, 3 })
            {
                data.Add(system, side, 1, 100, false);
                data.Add(system, side, 1.25, 125, true);
                data.Add(system, side, 1.5, 200, true);
                data.Add(system, side, 2, 200, false);
            }
        }

        return data;
    }

    /// <summary>A real card, Details open or not, on a small and a large screen with the taskbar on each side, at each scale and interface size.</summary>
    [Theory]
    [MemberData(nameof(Screens))]
    public Task A_card_stays_whole_on_every_screen(string system, int taskbar, double scaling, int zoom, bool details) => HeadlessSession.On(() =>
    {
        var gap = Token.Of<Thickness>("KpCardGap" + system);
        InterfaceZoom.Set(zoom);

        try
        {
            foreach (var size in new[] { new PixelSize(1024, 640), new PixelSize(1280, 800), new PixelSize(3840, 2160) })
            {
                var bar = (int)(48 * scaling);
                var work = taskbar switch
                {
                    0 => new PixelRect(0, 0, size.Width, size.Height - bar),
                    1 => new PixelRect(0, bar, size.Width, size.Height - bar),
                    2 => new PixelRect(bar, 0, size.Width - bar, size.Height),
                    _ => new PixelRect(0, 0, size.Width - bar, size.Height),
                };
                var area = new ScreenArea(work, scaling);
                using AgentCardSample on = new();
                var model = on.Card(on.Migrate());
                var window = new AgentCardWindow(model) { OpensOn = () => area };
                window.Show();
                WindowInput.Drain();
                DrawnFrame.Capture(window);
                model.DetailsOpen = details;
                WindowInput.Drain();
                DrawnFrame.Capture(window);

                var band = window.ShadowBand;
                var at = CardPlacement.At(area, window.ClientSize, band, gap);
                var card = Card(at, window.ClientSize, band, scaling);
                window.Close();

                Assert.True(new Rect(work.X, work.Y, work.Width, work.Height).Inflate(1).Contains(card), $"{card} leaves {work}");
                Assert.InRange(work.Right - card.Right, 0, (gap.Right * scaling) + 1);
                Assert.InRange(card.Y - work.Y, 0, (Math.Max(gap.Top, band.Top) * scaling) + 1);
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    /// <summary>The unlock card opens where every card does, in the gap this system keeps, and stays where the person drags it as it grows.</summary>
    [Fact]
    public Task The_unlock_card_opens_where_every_card_does_and_stays_where_it_is_moved() => HeadlessSession.On(() =>
    {
        var card = new UnlockCardWindow(TimeProvider.System);
        card.Show();
        WindowInput.Drain();
        DrawnFrame.Capture(card);
        var screen = ScreenArea.Of(card.Screens!.Primary!);

        Assert.Equal(CardPlacement.At(screen, card.ClientSize, card.ShadowBand, CardPlacement.Gap), card.Position);

        card.Position = new PixelPoint(40, 60);
        card.FindControl<Control>("ExpiredPanel")!.IsVisible = true;
        WindowInput.Drain();
        DrawnFrame.Capture(card);

        Assert.Equal(new PixelPoint(40, 60), card.Position);
        card.Close();
    });
}
