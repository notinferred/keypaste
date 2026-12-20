using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>
/// Hide keypaste from screen capture reaches every top-level window keypaste shows: the window, a card, and each popup, which is a
/// window of its own, as it opens and at every change of the switch.
/// </summary>
/// <remarks>
/// Windows's own call can't run here; a fake stands in for it and keeps the last state each window was given. The real call runs on a
/// real window in <c>Keypaste.Desktop.Windows.Tests</c>. The mutation these must fail: following the main window only, or only the
/// windows open when the switch changed.
/// </remarks>
[Trait("Level", "UI")]
public sealed class CaptureExclusionTests
{
    [Theory]
    [InlineData(true, "10.0.19041", true)]
    [InlineData(true, "10.0.26100", true)]
    [InlineData(true, "10.0.18363", false)]
    [InlineData(true, "10.0.17763", false)]
    [InlineData(false, "10.0.19041", false)]
    [InlineData(false, "15.2", false)]
    public void It_is_offered_on_Windows_10_version_2004_and_later_only(bool windows, string version, bool offered) =>
        Assert.Equal(offered, CaptureExclusion.OfferedOn(windows, Version.Parse(version)));

    [Fact]
    public void This_system_is_offered_it_exactly_where_the_check_says() =>
        Assert.Equal(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041), CaptureExclusion.IsOffered);

    [Fact]
    public Task With_it_on_every_window_and_popup_is_left_out_before_it_first_shows() => Composed(hidden: true, (screen, given, exclusion) =>
    {
        var window = new Window();
        var leftOutAtOpen = false;
        window.Opened += (_, _) => leftOutAtOpen = given.TryGetValue(window, out var state) && state;
        window.Show();
        var root = OpenPopup(window);

        try
        {
            Assert.True(leftOutAtOpen);
            Assert.True(given[window]);
            Assert.True(given[root]);
            Assert.Contains(root, exclusion.Windows);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Turning_it_on_and_off_reaches_every_window_open_and_each_one_opened_after() => Composed(hidden: false, (screen, given, exclusion) =>
    {
        var window = new Window();
        window.Show();
        var root = OpenPopup(window);

        Assert.Empty(given);

        screen.HideFromCapture = true;
        var card = new Window();
        card.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            Assert.True(given[window]);
            Assert.True(given[root]);
            Assert.True(given[card]);

            screen.HideFromCapture = false;

            Assert.False(given[window]);
            Assert.False(given[root]);
            Assert.False(given[card]);
        }
        finally
        {
            card.Close();
            window.Close();
        }
    });

    [Fact]
    public Task A_hidden_window_takes_a_change_before_it_shows_again_and_a_closed_one_is_let_go() => Composed(hidden: false, (screen, given, exclusion) =>
    {
        var window = new Window();
        window.Show();
        var root = OpenPopup(window);

        window.Hide();
        screen.HideFromCapture = true;

        Assert.True(given[window]);

        ((Popup)window.Content!).IsOpen = false;
        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(window, exclusion.Windows);
        Assert.DoesNotContain(root, exclusion.Windows);
    });

    // The window a popup draws in: one of its own on Windows, as menus, popovers and lists are there; this headless platform draws it in the window it opened from.
    private static WindowBase OpenPopup(Window window)
    {
        var popup = new Popup { Child = new Border { Width = 40, Height = 40 }, PlacementTarget = window };
        window.Content = popup;
        popup.IsOpen = true;
        Dispatcher.UIThread.RunJobs();

        return Assert.IsAssignableFrom<WindowBase>(TopLevel.GetTopLevel(popup.Child));
    }

    /// <summary>Settings' screen and the exclusion over one copy of the preferences, as the app composes them, with a fake for Windows's call.</summary>
    private static Task Composed(bool hidden, Action<SettingsViewModel, Dictionary<TopLevel, bool>, CaptureExclusion> body) => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        var preferences = new DesktopPreferences(home.Path);
        preferences.Update(preferences.Current with { HideFromCapture = hidden });
        var given = new Dictionary<TopLevel, bool>();
        using var exclusion = new CaptureExclusion(preferences, (window, leftOut) => given[window] = leftOut);
        using var screen = new SettingsViewModel(session, home.Path, preferences) { OffersHideFromCapture = true };

        body(screen, given, exclusion);
    });
}
