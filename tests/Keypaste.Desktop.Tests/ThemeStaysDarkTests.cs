using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Styling;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The app is dark, on the owner's banner, whatever the system's light or dark setting.
/// </summary>
/// <remarks>Read from the pixels of the app's own window, composed by the method launch runs.</remarks>
[Trait("Level", "UI")]
public sealed class ThemeStaysDarkTests
{
    // The design's window colour, which dark shows under the banner.
    private static readonly (byte R, byte G, byte B) _window = (0x03, 0x06, 0x0C);

    [Fact]
    public Task The_app_stays_dark_on_the_banner_whatever_the_system_says() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        Assert.False(File.Exists(KeypasteHome.SettingsPath(fixture.Home)));

        var app = Assert.IsType<App>(Application.Current);
        var window = new MainWindow { Width = 960, Height = 520 };

        try
        {
            using var session = app.Compose(new DesktopPreferences(fixture.Home), new ManualClock(AppClock.Start));
            window.Show();
            var dark = Background(window);
            Assert.True(IsBanner(dark), $"the window's centre is {dark}, not the banner's blue");

            PlatformTheme.Set(PlatformThemeVariant.Light);
            Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
            Assert.Equal(dark, Background(window));
        }
        finally
        {
            window.Close();
            PlatformTheme.Set(PlatformThemeVariant.Dark);
        }
    });

    // The banner's glow: blue well above red, where the window's own colour is nearly black.
    private static bool IsBanner((byte R, byte G, byte B) pixel) => pixel.B > pixel.R + 20 && pixel != _window;

    /// <summary>The colour the window paints at its centre, which nothing covers while it shows no screen.</summary>
    private static (byte R, byte G, byte B) Background(MainWindow window)
    {
        WindowInput.Drain();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        WindowInput.Drain();

        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var (pixels, width, height) = AccentElements.Read(frame);
        var centre = (((height / 2) * width) + (width / 2)) * 4;
        return (pixels[centre + 2], pixels[centre + 1], pixels[centre]);
    }
}
