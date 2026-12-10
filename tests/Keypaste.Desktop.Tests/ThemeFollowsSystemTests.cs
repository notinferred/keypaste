using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Styling;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// With no <c>app.toml</c> the app paints in the system's light or dark setting, as it
/// changes, and a choice in Settings wins over either.
/// </summary>
/// <remarks>Read from the pixels of the app's own window, composed by the method launch runs.</remarks>
[Trait("Level", "UI")]
public sealed class ThemeFollowsSystemTests
{
    private static readonly (byte R, byte G, byte B) _dark = (0x1E, 0x1E, 0x1F);
    private static readonly (byte R, byte G, byte B) _light = (0xFF, 0xFF, 0xFF);

    [Fact]
    public Task With_no_settings_file_the_app_follows_the_system_until_Settings_chooses() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        Assert.False(File.Exists(KeypasteHome.SettingsPath(fixture.Home)));

        var app = Assert.IsType<App>(Application.Current);
        var preferences = new DesktopPreferences(fixture.Home);
        var window = new MainWindow { Width = 960, Height = 520 };
        var reported = app.SystemReportsLightOrDark;
        app.SystemReportsLightOrDark = false;

        try
        {
            using var session = app.Compose(preferences, new ManualClock(AppClock.Start));
            window.Show();

            // The session starts on a dark system (PlatformTheme); the first frame is drawn before the switch.
            Assert.Equal(_dark, Background(window));

            PlatformTheme.Set(PlatformThemeVariant.Light);
            Assert.Equal(_light, Background(window));

            PlatformTheme.Set(PlatformThemeVariant.Dark);
            Assert.Equal(_dark, Background(window));

            using var settings = new SettingsViewModel(session, fixture.Home, preferences, app.ApplyTheme);

            settings.Theme = AppTheme.Light;
            Assert.Equal(_light, Background(window));

            settings.Theme = AppTheme.Dark;
            PlatformTheme.Set(PlatformThemeVariant.Light);
            Assert.Equal(_dark, Background(window));

            settings.Theme = AppTheme.System;
            Assert.Equal(_light, Background(window));
        }
        finally
        {
            window.Close();
            app.SystemReportsLightOrDark = reported;
            PlatformTheme.Set(PlatformThemeVariant.Dark);
            app.ApplyTheme(AppTheme.System);
        }
    });

    [Fact]
    public Task The_system_contrast_preference_holds_under_every_choice_in_Settings() => HeadlessSession.On(() =>
    {
        var app = Assert.IsType<App>(Application.Current);
        var reported = app.SystemReportsLightOrDark;
        app.SystemReportsLightOrDark = false;

        try
        {
            app.ApplyTheme(AppTheme.System);

            PlatformTheme.Set(PlatformThemeVariant.Dark, ColorContrastPreference.High);
            Assert.Equal(HighContrast.Dark, app.ActualThemeVariant);

            PlatformTheme.Set(PlatformThemeVariant.Light, ColorContrastPreference.High);
            Assert.Equal(HighContrast.Light, app.ActualThemeVariant);

            app.ApplyTheme(AppTheme.Dark);
            Assert.Equal(HighContrast.Dark, app.ActualThemeVariant);

            PlatformTheme.Set(PlatformThemeVariant.Light);
            Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
        }
        finally
        {
            app.SystemReportsLightOrDark = reported;
            PlatformTheme.Set(PlatformThemeVariant.Dark);
            app.ApplyTheme(AppTheme.System);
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
