using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>
/// Capture requests follow each window as it opens and at every change of the switch.
/// </summary>
/// <remarks>
/// The headless popup shares its owner's window. <c>Keypaste.Desktop.Windows.Tests</c> exercises a separate popup window on Windows.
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
    public Task The_owner_of_an_overlay_has_a_request_by_the_time_it_opens() => Composed(hidden: true, (screen, given, exclusion) =>
    {
        var window = new Window();
        var leftOutAtOpen = false;
        window.Opened += (_, _) => leftOutAtOpen = given.TryGetValue(window, out var state) && state;
        window.Show();

        try
        {
            OpenOverlay(window);
            Assert.True(leftOutAtOpen);
            Assert.True(given[window]);
            Assert.Same(window, Assert.Single(exclusion.Windows));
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
        Assert.Empty(given);

        screen.HideFromCapture = true;
        var card = new Window();
        card.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            Assert.True(given[window]);
            Assert.True(given[card]);

            screen.HideFromCapture = false;

            Assert.False(given[window]);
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

        window.Hide();
        screen.HideFromCapture = true;

        Assert.True(given[window]);

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(window, exclusion.Windows);
    });

    [Fact]
    public Task A_window_without_a_Windows_handle_reports_failure_without_switching_the_preference_off() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        var preferences = new DesktopPreferences(home.Path);
        Assert.Null(preferences.Update(settings => settings with { HideFromCapture = true }));
        var warning = new CaptureWarning();
        using var exclusion = new CaptureExclusion(preferences, CaptureExclusion.OnWindows, warning.Report);
        var window = new Window();
        window.Show();
        try
        {
            Assert.Equal(Strings.CaptureHideFailed, warning.Notice);
            Assert.Equal(warning.Notice, warning.Error);
            Assert.True(new DesktopPreferences(home.Path).HidesFromCapture);
            warning.DismissCommand.Execute(null);
            Assert.Null(warning.Notice);
            Assert.Equal(Strings.CaptureHideFailed, warning.Error);
        }
        finally
        {
            window.Close();
        }

        Assert.Null(warning.Error);
    });

    [Fact]
    public Task A_retry_or_close_clears_only_that_windows_failure_and_restoring_capture_can_fail_too() => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        var preferences = new DesktopPreferences(home.Path);
        var warning = new CaptureWarning();
        var accept = false;
        using var exclusion = new CaptureExclusion(preferences, (_, _) => accept, warning.Report);
        var window = new Window();
        var card = new Window();
        window.Show();
        card.Show();
        try
        {
            Assert.Null(preferences.Update(settings => settings with { HideFromCapture = true }));
            Assert.Equal(Strings.CaptureHideFailed, warning.Notice);
            accept = true;
            window.Hide();
            window.Show();
            Assert.Equal(Strings.CaptureHideFailed, warning.Error);
            card.Close();
            Assert.Null(warning.Notice);
            Assert.Null(warning.Error);

            accept = false;
            Assert.Null(preferences.Update(settings => settings with { HideFromCapture = false }));
            Assert.Equal(Strings.CaptureShowFailed, warning.Error);
            Assert.Equal(warning.Error, warning.Notice);
            accept = true;
            window.Hide();
            window.Show();
            Assert.Null(warning.Notice);
            Assert.Null(warning.Error);
        }
        finally
        {
            if (card.IsVisible)
            {
                card.Close();
            }

            window.Close();
        }
    });

    private static void OpenOverlay(Window window)
    {
        var popup = new Popup { Child = new Border { Width = 40, Height = 40 }, PlacementTarget = window, ShouldUseOverlayLayer = true };
        window.Content = popup;
        popup.IsOpen = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(popup.IsUsingOverlayLayer);
        Assert.Same(window, TopLevel.GetTopLevel(popup.Child));
    }

    /// <summary>Settings' screen and the exclusion over one copy of the preferences, as the app composes them, with a fake for Windows's call.</summary>
    private static Task Composed(bool hidden, Action<SettingsViewModel, Dictionary<TopLevel, bool>, CaptureExclusion> body) => HeadlessSession.On(() =>
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        var preferences = new DesktopPreferences(home.Path);
        preferences.Update(settings => settings with { HideFromCapture = hidden });
        var given = new Dictionary<TopLevel, bool>();
        using var screen = new SettingsViewModel(session, home.Path, preferences) { OffersHideFromCapture = true };
        using var exclusion = new CaptureExclusion(preferences, (window, leftOut) =>
        {
            given[window] = leftOut;
            return true;
        }, screen.CaptureWarning.Report);

        body(screen, given, exclusion);
    });
}
