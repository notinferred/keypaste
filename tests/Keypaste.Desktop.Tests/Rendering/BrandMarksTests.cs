using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Clients;
using Keypaste.Core.Install;
using Keypaste.Core.Removal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>Full-window vault screens introduce keypaste. About already names it, and the open vault needs no logo.</summary>
[Trait("Level", "UI")]
public sealed class BrandMarksTests
{
    [Fact]
    public Task Locking_the_open_vault_introduces_one_combined_logo() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-marks-");
        Assert.Empty(Visible<BrandOutline>(shell.Window));

        shell.PressLock();
        Assert.True(shell.IsLocked);
        AssertLockup(shell.Window);
    });

    [Theory]
    [InlineData(960, 720, FlowDirection.LeftToRight)]
    [InlineData(720, 520, FlowDirection.RightToLeft)]
    public Task The_vault_form_and_the_sheet_above_it_keep_the_logo_clear(int width, int height, FlowDirection direction) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? fixture.Home : null, McpClientMachine.CurrentPlatform);
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { })
        {
            ComputerRemoval = () => new ComputerRemovalViewModel(
                () => new ComputerRemoval(machine, new NothingRuns()) { Login = new RecordingLoginItem() },
                fixture.Home, new InstallRoute(InstalledBy.Unknown, null, null), TimeProvider.System, () => { }, () => { }, () => { }),
        };
        var window = new Window { Width = width, Height = height, FlowDirection = direction, Content = new UnlockView { DataContext = model } };
        window.Show();

        try
        {
            Assert.True(model.IsCreating);
            Assert.NotNull(model.FirstRun);
            var logo = AssertLockup(window);
            AssertDrawn(window, logo);

            model.AskRemoval();
            RenderedShell.Drain();
            var sheet = Assert.Single(Visible<SheetBox>(window));
            Assert.Equal(108, sheet.TranslatePoint(default, window)!.Value.Y);
            Assert.Same(logo, AssertLockup(window));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task About_uses_the_symbol_alone_with_clearance_above_the_title() => HeadlessSession.On(() =>
    {
        var about = new AboutWindow();
        about.Show();

        try
        {
            var symbol = Assert.IsType<BrandMark>(Assert.Single(Visible<BrandOutline>(about)));
            Assert.Equal(new Size(34, 34), symbol.Bounds.Size);
            Assert.Equal(24, symbol.InkGeometry!.Bounds.Height, 0.1);
            Assert.IsType<NoneAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(symbol));
            var title = Assert.Single(Visible<TextBlock>(about), text => text.Text == "keypaste");
            Assert.Equal("keypaste", ControlAutomationPeer.CreatePeerForElement(title).GetName());
            Assert.True(title.TranslatePoint(default, symbol)!.Value.Y - symbol.InkGeometry!.Bounds.Bottom >= 13);
        }
        finally
        {
            about.Close();
        }
    });

    private static BrandLockup AssertLockup(TopLevel window)
    {
        var logo = Assert.IsType<BrandLockup>(Assert.Single(Visible<BrandOutline>(window)));
        var origin = logo.TranslatePoint(default, window)!.Value;
        Assert.Equal(34, logo.Bounds.Height);
        Assert.Equal(134, logo.Bounds.Width);
        Assert.Equal(64, origin.Y);
        Assert.Equal(window.Bounds.Width / 2, origin.X + (logo.Bounds.Width / 2), 0.5);
        var scroll = Assert.Single(Visible<ScrollViewer>(window), viewer => viewer.Name == "FormScroller");
        Assert.True(scroll.TranslatePoint(default, logo)!.Value.Y - logo.InkGeometry!.Bounds.Bottom >= 12);
        return logo;
    }

    private static IEnumerable<T> Visible<T>(TopLevel window)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);

    /// <summary>The mark's bounds hold its ink and, in their last fifth, its blue dot.</summary>
    private static void AssertDrawn(TopLevel window, BrandOutline mark)
    {
        RenderedShell.Drain();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);

        using var bitmap = window.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        var (pixels, width, _) = AccentElements.Read(bitmap);
        var ink = Assert.IsAssignableFrom<ISolidColorBrush>(mark.InkBrush).Color;

        var origin = mark.TranslatePoint(default, window) ?? throw new InvalidOperationException("the mark is not in the window");
        var box = PixelRect.FromRect(new Rect(origin, mark.Bounds.Size), window.RenderScaling);
        int inked = 0, dotted = 0, dotFrom = box.X + (box.Width * 4 / 5);

        for (var y = box.Y; y < box.Bottom; y++)
        {
            for (var x = box.X; x < box.Right; x++)
            {
                var i = ((y * width) + x) * 4;
                byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];

                if (Math.Abs(r - ink.R) + Math.Abs(g - ink.G) + Math.Abs(b - ink.B) < 24)
                {
                    inked++;
                }
                else if (IsDotBlue(r, g, b))
                {
                    Assert.True(x >= dotFrom, $"{mark.GetType().Name} has blue at ({x},{y}), before its dot");
                    dotted++;
                }
            }
        }

        Assert.True(inked > 40, $"{mark.GetType().Name} drew {inked} pixels of its ink");
        Assert.True(dotted > 8, $"{mark.GetType().Name} drew {dotted} pixels of its dot");
    }

    /// <summary>The accent square and its anti-aliased edge: a hue of 200° to 222° well away from grey.</summary>
    private static bool IsDotBlue(byte r, byte g, byte b)
    {
        var (hue, chroma) = AccentElements.HueAndChroma(r, g, b);
        return chroma >= 48 && hue is >= 200 and <= 222;
    }
}
