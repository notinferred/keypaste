using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>
/// Settings › Locking and privacy shows Hide keypaste from screen capture, in its Screen section, only where the system offers it, and
/// absent elsewhere rather than shown and inert; its switch writes the setting.
/// </summary>
[Trait("Level", "UI")]
public sealed class ScreenCaptureRowTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_row_shows_only_where_it_is_offered(bool offered) => Shown(offered, (window, _) =>
    {
        Assert.Equal(offered, window.GetVisualDescendants().OfType<ToggleSwitch>().Any(toggle => toggle.Name == "HideFromCapture" && toggle.IsEffectivelyVisible));
        Assert.Equal(offered, window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Screen" && text.IsEffectivelyVisible));
    });

    [Fact]
    public Task Its_switch_is_off_until_turned_on_and_keeps_the_choice() => Shown(offered: true, (window, home) =>
    {
        var toggle = Toggle(window);

        Assert.False(toggle.IsChecked);

        toggle.IsChecked = true;
        WindowInput.Drain();

        Assert.True(AppSettings.Load(Core.Home.KeypasteHome.SettingsPath(home)).HideFromCapture);
    });

    private static ToggleSwitch Toggle(Window window) =>
        window.GetVisualDescendants().OfType<ToggleSwitch>().Single(toggle => toggle.Name == "HideFromCapture");

    private static Task Shown(bool offered, Action<Window, string> body) => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using var settings = new SettingsViewModel(session, home.Path, new DesktopPreferences(home.Path))
        {
            OffersHideFromCapture = offered,
            Section = SettingsSectionChoice.LockingAndPrivacy,
        };
        var window = new Window { Width = 1280, Height = 800, Content = new SettingsView { DataContext = settings } };
        window.Show();
        WindowInput.Drain();

        try
        {
            body(window, home.Path);
        }
        finally
        {
            window.Close();
        }
    });
}
