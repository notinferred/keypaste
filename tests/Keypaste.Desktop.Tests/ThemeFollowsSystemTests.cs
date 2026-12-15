using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Styling;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The app is dark whatever the system's light or dark setting, and dark high contrast while the system asks for more contrast,
/// following each change as it comes.
/// </summary>
/// <remarks>Read from the pixels of the app's own window, composed by the method launch runs.</remarks>
[Trait("Level", "UI")]
public sealed class ThemeFollowsSystemTests
{
    // The design's window colour, which both variants keep.
    private static readonly (byte R, byte G, byte B) _window = (0x03, 0x06, 0x0C);

    [Fact]
    public Task The_app_stays_dark_whatever_the_system_says_about_light_or_dark() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        Assert.False(File.Exists(KeypasteHome.SettingsPath(fixture.Home)));

        var app = Assert.IsType<App>(Application.Current);
        var window = new MainWindow { Width = 960, Height = 520 };

        try
        {
            using var session = app.Compose(new DesktopPreferences(fixture.Home), new ManualClock(AppClock.Start));
            window.Show();
            Assert.Equal(_window, Background(window));

            PlatformTheme.Set(PlatformThemeVariant.Light);
            Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
            Assert.Equal(_window, Background(window));
        }
        finally
        {
            window.Close();
            PlatformTheme.Set(PlatformThemeVariant.Dark);
        }
    });

    [Fact]
    public Task The_app_turns_high_contrast_with_the_system_and_back() => HeadlessSession.On(() =>
    {
        var app = Assert.IsType<App>(Application.Current);

        try
        {
            PlatformTheme.Set(PlatformThemeVariant.Dark, ColorContrastPreference.High);
            Assert.Equal(HighContrast.Dark, app.ActualThemeVariant);

            PlatformTheme.Set(PlatformThemeVariant.Light, ColorContrastPreference.High);
            Assert.Equal(HighContrast.Dark, app.ActualThemeVariant);

            PlatformTheme.Set(PlatformThemeVariant.Light);
            Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
        }
        finally
        {
            PlatformTheme.Set(PlatformThemeVariant.Dark);
        }
    });

    [Fact]
    public Task A_desktop_portal_asking_for_contrast_holds_whatever_the_platform_reports() => HeadlessSession.On(() =>
    {
        var app = Assert.IsType<App>(Application.Current);

        try
        {
            app.DesktopAsksForContrast = true;
            PlatformTheme.Set(PlatformThemeVariant.Dark);
            Assert.Equal(HighContrast.Dark, app.ActualThemeVariant);

            app.DesktopAsksForContrast = false;
            Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
        }
        finally
        {
            app.DesktopAsksForContrast = false;
            PlatformTheme.Set(PlatformThemeVariant.Dark);
        }
    });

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
