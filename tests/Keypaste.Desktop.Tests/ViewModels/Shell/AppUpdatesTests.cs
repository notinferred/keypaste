using Keypaste.Core.Install;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Core.Updates;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// The app checks at launch and every 24 hours only while Settings' switch is on, downloads and checks a release a check
/// finds in the background, and installs it at Update now, or at a quit 48 hours after this computer found it while
/// Install updates automatically is on and the last check still offered it (T-67).
/// </summary>
/// <remarks>
/// The mutation each must fail: a check or a download with the switch off; an install at a quit before 48 hours, with
/// either switch off, after a check that reached nothing or is over 25 hours old, or of a release the feed withdrew; a
/// withdrawn release installed by Update now; a withdrawn release's package kept; the 48 hours restarted by a restart; a
/// refusal that quits or is not retried; a declined quit left stuck; a late check acting on an install under way; the notice
/// shown with nothing ready or for a download that only could not reach the origin; "Updated to" shown twice, or after an
/// update that did not take.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class AppUpdatesTests : IDisposable
{
    private readonly TempHome _home = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly FakeUpdater _updater = new();
    private readonly List<UpdateInstall> _relaunched = [];
    private readonly RecordingLauncher _web = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task It_checks_shortly_after_launch_and_every_24_hours_while_the_switch_is_on()
    {
        using var updates = Updates(new DesktopPreferences(_home.Path));
        updates.Start();

        Assert.True(updates.ChecksAutomatically);
        Assert.Equal(0, _updater.Checks);

        _clock.Advance(AppUpdates.FirstCheck);
        await Drained();
        Assert.Equal(1, _updater.Checks);
        Assert.Equal(UpdateState.Current, updates.State);

        _clock.Advance(AppUpdates.BetweenChecks);
        await Drained();
        Assert.Equal(2, _updater.Checks);
        Assert.Empty(_updater.Prepares);
        Assert.False(updates.ShowsNotice);
    }

    [Fact]
    public async Task With_the_switch_off_nothing_is_checked_or_downloaded_until_check_now_update_now_or_turning_it_on()
    {
        _updater.Offer = Feed("1.0.1");
        var preferences = new DesktopPreferences(_home.Path);
        preferences.Update(settings => settings with { CheckForUpdates = false });
        using var updates = Updates(preferences);
        updates.Start();

        Assert.False(updates.ChecksAutomatically);
        Assert.Equal(1, _updater.Cleared);
        _clock.Advance(AppUpdates.BetweenChecks * 3);
        await Drained();
        Assert.Equal(0, _updater.Checks);

        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(1, _updater.Checks);
        Assert.Equal(UpdateState.Available, updates.State);
        Assert.Equal("keypaste 1.0.1 is available.", updates.Status);
        Assert.Empty(_updater.Prepares);
        Assert.False(updates.ShowsNotice);

        preferences.Update(settings => settings with { CheckForUpdates = true });
        _clock.Advance(TimeSpan.Zero);
        await Drained();
        Assert.Equal(2, _updater.Checks);
        Assert.Equal(["1.0.1"], _updater.Prepares);
        Assert.Equal(UpdateState.Ready, updates.State);
    }

    [Fact]
    public async Task Offline_mode_holds_every_check_says_why_at_check_now_and_checks_at_once_when_it_is_off()
    {
        _updater.Offer = Feed("1.0.1");
        var preferences = new DesktopPreferences(_home.Path);
        preferences.Update(settings => settings with { OfflineMode = true });
        using var updates = Updates(preferences);
        updates.Start();

        Assert.False(updates.ChecksAutomatically);
        Assert.Equal(Strings.UpdatesNotCheckedYet, updates.Status);
        _clock.Advance(AppUpdates.BetweenChecks * 3);
        await Drained();
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(0, _updater.Checks);
        Assert.Equal("Offline mode is on; turn it off in keypaste's Settings.", updates.Status);
        Assert.True(updates.OffersCheckNow);
        Assert.False(updates.ShowsNotice);
        Assert.True(preferences.Current.CheckForUpdates);

        preferences.Update(settings => settings with { OfflineMode = false });
        _clock.Advance(TimeSpan.Zero);
        await Drained();
        Assert.True(updates.ChecksAutomatically);
        Assert.Equal(1, _updater.Checks);
        Assert.Equal(UpdateState.Ready, updates.State);
    }

    [Fact]
    public async Task Offline_mode_holds_a_ready_update_at_update_now_and_at_a_quit_and_says_so_in_the_notice()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1");
        var preferences = new DesktopPreferences(_home.Path);
        using var updates = Updates(preferences);
        await updates.CheckNowCommand.ExecuteAsync(null);
        _clock.Advance(AppUpdates.InstallAtQuitAfter);
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.True(updates.MayInstallAtQuit);

        preferences.Update(settings => settings with { OfflineMode = true });

        Assert.False(updates.MayInstallAtQuit);
        Assert.False(updates.InstallAtQuit(4242));
        Assert.Equal("keypaste 1.0.1 is ready. Offline mode is on; turn it off in keypaste's Settings.", updates.Status);
        Assert.True(updates.ShowsReadyStrip);
        updates.DismissNoticeCommand.Execute(null);

        await updates.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(2, _updater.Checks);
        Assert.Empty(_relaunched);
        Assert.True(updates.ShowsResult);
        Assert.False(updates.ShowsReadyStrip);
        Assert.Null(updates.ResultAction);
        Assert.Equal("Offline mode is on; turn it off in keypaste's Settings.", updates.NoticeText);

        updates.WhatsNewCommand.Execute(null);
        Assert.True(updates.ShowsResult);
        Assert.True(updates.ResultIsWarning);

        preferences.Update(settings => settings with { OfflineMode = false });
        Assert.True(updates.MayInstallAtQuit);
        Assert.Equal("keypaste 1.0.1 is ready", updates.NoticeText);
        await updates.UpdateCommand.ExecuteAsync(null);
        Assert.Single(_relaunched);
    }

    [Fact]
    public async Task Turning_offline_mode_on_ends_a_check_and_a_download_under_way()
    {
        var preferences = new DesktopPreferences(_home.Path);
        using var updates = Updates(preferences);
        _updater.Holds = true;

        var checking = updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.Checking, updates.State);
        preferences.Update(settings => settings with { OfflineMode = true });
        await checking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(UpdateState.Unchecked, updates.State);

        _updater.Holds = false;
        _updater.HoldsPrepare = true;
        _updater.Offer = Feed("1.0.1");
        preferences.Update(settings => settings with { OfflineMode = false });
        var readying = updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.Preparing, updates.State);
        preferences.Update(settings => settings with { OfflineMode = true });
        await readying.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(UpdateState.Available, updates.State);
        Assert.False(updates.ShowsNotice);
    }

    [Fact]
    public async Task A_release_a_check_finds_is_downloaded_and_checked_in_the_background_and_the_notice_offers_it()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1", "Fixes the idle lock.");
        var preferences = new DesktopPreferences(_home.Path);
        using var updates = Updates(preferences);
        var changes = 0;
        updates.Changed += () => changes++;

        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(["1.0.1"], _updater.Prepares);
        Assert.Equal(UpdateState.Ready, updates.State);
        Assert.True(updates.IsOffered);
        Assert.True(updates.ShowsNotice);
        Assert.Equal("keypaste 1.0.1 is ready", updates.NoticeText);
        Assert.True(updates.NoticeOffersUpdateNow);
        Assert.True(updates.NoticeOffersWhatsNew);
        Assert.Equal("Update to 1.0.1", updates.UpdateHeader);
        Assert.Equal("Fixes the idle lock.", updates.Notes);
        Assert.StartsWith("keypaste 1.0.1 is ready. Installs when you quit, after ", updates.Status, StringComparison.Ordinal);
        Assert.True(changes > 0);
        Assert.Equal(new FoundRelease("1.0.1", _clock.GetUtcNow()), new DesktopPreferences(_home.Path).Current.UpdateFound);

        // Readied, not installed: nothing quits and nothing is finished until Update now or a quit.
        Assert.Empty(_relaunched);
        Assert.Empty(_updater.Finished);

        updates.WhatsNewCommand.Execute(null);
        Assert.Equal("https://github.com/notinferred/keypaste/blob/main/CHANGELOG.md#101", Assert.Single(_web.Opened).ToString());
        Assert.True(updates.ShowsReadyStrip);
        Assert.True(updates.NoticeOffersUpdateNow);
    }

    [Fact]
    public async Task Update_now_quits_into_the_ready_update_at_once_and_opens_the_new_version()
    {
        _updater.Offer = Feed("1.0.1");
        var preferences = new DesktopPreferences(_home.Path);
        using var updates = Updates(preferences);
        await updates.CheckNowCommand.ExecuteAsync(null);

        await updates.UpdateCommand.ExecuteAsync(null);

        var install = Assert.Single(_relaunched);
        Assert.Equal(UpdateState.Installing, updates.State);
        updates.FinishAndReopen(install, 4242);
        Assert.Equal([(4242, true)], _updater.Finished);
        Assert.Equal("1.0.1", new DesktopPreferences(_home.Path).Current.UpdateInstalled);

        // The quit that follows starts nothing a second time.
        Assert.False(updates.InstallAtQuit(4242));
        Assert.Single(_updater.Finished);
    }

    [Fact]
    public async Task A_refused_download_says_so_in_the_notice_and_settings_never_quits_and_the_next_check_tries_again()
    {
        _updater.Offer = Feed("1.0.1");
        _updater.Refusal = UpdateRefusal.WrongPublisher;
        using var updates = Updates(new DesktopPreferences(_home.Path));
        updates.Start();
        _clock.Advance(AppUpdates.FirstCheck);
        await Drained();

        Assert.Equal(UpdateState.Refused, updates.State);
        Assert.Equal("keypaste 1.0.1 is available.", updates.Status);
        Assert.True(updates.ShowsNotice);
        Assert.Equal("The download is signed by someone other than keypaste's developer. Nothing changed.", updates.NoticeText);
        Assert.False(updates.NoticeOffersUpdateNow);
        Assert.False(updates.UpdateCommand.CanExecute(null));
        Assert.True(updates.OffersCheckNow);
        Assert.True(updates.CheckNowCommand.CanExecute(null));
        Assert.False(updates.OffersUpdateSite);
        Assert.True(updates.ShowsResult);
        Assert.False(updates.ShowsReadyStrip);
        Assert.Equal("Open keypaste.com", updates.ResultAction);
        Assert.True(updates.ResultCommand!.CanExecute(null));
        updates.ResultCommand.Execute(null);
        Assert.Equal("https://keypaste.com/download/", Assert.Single(_web.Opened).AbsoluteUri);
        Assert.Equal(UpdateState.Refused, updates.State);
        Assert.Empty(_relaunched);

        updates.WhatsNewCommand.Execute(null);
        Assert.True(updates.ShowsResult);
        Assert.True(updates.ResultIsWarning);

        _clock.Advance(AppUpdates.InstallAtQuitAfter);
        await Drained();
        Assert.False(updates.InstallAtQuit(1));

        _updater.Refusal = null;
        _clock.Advance(AppUpdates.BetweenChecks);
        await Drained();
        Assert.True(_updater.Prepares.Count >= 2);
        Assert.Equal(UpdateState.Ready, updates.State);
    }

    /// <summary>A refused file is never installed again: Update now goes, and Check for updates downloads afresh, or finds the release and offers Update now where nothing downloads unasked.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Checking_again_after_a_refused_file_downloads_a_fresh_one(bool automatic)
    {
        _updater.Offer = Feed("1.0.1");
        _updater.Refusal = UpdateRefusal.ChecksumMismatch;
        var preferences = new DesktopPreferences(_home.Path);
        preferences.Update(settings => settings with { CheckForUpdates = automatic });
        using var updates = Updates(preferences);
        await updates.CheckNowCommand.ExecuteAsync(null);

        if (!automatic)
        {
            await updates.UpdateCommand.ExecuteAsync(null);
        }

        Assert.Equal((UpdateState.Refused, "The download wasn't intact. Nothing changed."), (updates.State, updates.NoticeText));
        Assert.False(updates.OffersUpdateNow);
        Assert.Single(_updater.Prepares);

        _updater.Refusal = null;
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(automatic ? UpdateState.Ready : UpdateState.Available, updates.State);
        Assert.True(updates.OffersUpdateNow);

        if (!automatic)
        {
            await updates.UpdateCommand.ExecuteAsync(null);
        }

        Assert.Equal(["1.0.1", "1.0.1"], _updater.Prepares);
    }

    [Fact]
    public async Task Once_the_notice_is_gone_settings_says_why_a_download_was_refused_and_offers_keypaste_com()
    {
        _updater.Offer = Feed("1.0.1");
        _updater.Refusal = UpdateRefusal.ChecksumMismatch;
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);

        updates.DismissNoticeCommand.Execute(null);

        Assert.False(updates.ShowsNotice);
        Assert.Equal("The download wasn't intact. Nothing changed.", updates.Status);
        Assert.True(updates.OffersUpdateSite);
        updates.OpenUpdateSiteCommand.Execute(null);
        Assert.Equal("https://keypaste.com/download/", Assert.Single(_web.Opened).AbsoluteUri);
    }

    /// <summary>When a quit may install reads as a person says it, in local time: today, tomorrow, a weekday within the week, else the date.</summary>
    [Theory]
    [InlineData(5, "Installs when you quit, after 15:12 today.")]
    [InlineData(29, "Installs when you quit, after 15:12 tomorrow.")]
    [InlineData(53, "Installs when you quit, after 15:12 on Thursday.")]
    [InlineData(24 * 9 + 5, "Installs when you quit, after 2026-08-06 15:12.")]
    public void When_a_quit_may_install_reads_as_a_day_and_a_time(int hoursAhead, string expected)
    {
        var now = new DateTimeOffset(new DateTime(2026, 7, 28, 10, 12, 0, DateTimeKind.Local));

        Assert.Equal(expected, UseText.InstallsAfter(now.AddHours(hoursAhead), now));
    }

    [Fact]
    public void When_a_quit_may_install_follows_the_persons_culture()
    {
        var now = new DateTimeOffset(new DateTime(2026, 7, 28, 10, 12, 0, DateTimeKind.Local));
        var before = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");

        try
        {
            Assert.Equal("Installs when you quit, after 3:12 PM on Thursday.", UseText.InstallsAfter(now.AddHours(53), now).Replace('\u202F', ' '));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public async Task A_copy_only_an_administrator_can_replace_says_who_can_update_it_and_how()
    {
        _updater.Offer = Feed("1.0.1");
        _updater.Refusal = UpdateRefusal.NeedsAdministrator;
        using var updates = Updates(new DesktopPreferences(_home.Path));

        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Refused, updates.State);
        Assert.Equal(Strings.UpdateRefusedNeedsAdministrator, updates.NoticeText);
        Assert.Contains("updating needs an administrator", updates.NoticeText, StringComparison.Ordinal);
        Assert.Contains("drag it to Applications", updates.NoticeText, StringComparison.Ordinal);
        Assert.True(updates.ShowsNotice);
        Assert.Equal("keypaste 1.0.1 is available.", updates.Status);
        Assert.True(updates.IsOffered);
        Assert.False(updates.OffersUpdateNow);
        Assert.False(updates.NoticeOffersUpdateNow);
        Assert.False(updates.UpdateCommand.CanExecute(null));
        Assert.Empty(_relaunched);

        _updater.Refusal = UpdateRefusal.CannotReplace;
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Refused, updates.State);
        Assert.True(updates.OffersUpdateNow);
        Assert.False(updates.NoticeOffersUpdateNow);
        Assert.Equal(Strings.OpenKeypasteCom, updates.ResultAction);
        Assert.True(updates.UpdateCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_download_that_could_not_reach_the_origin_says_so_only_in_settings()
    {
        _updater.Offer = Feed("1.0.1");
        _updater.Refusal = UpdateRefusal.Unreachable;
        using var updates = Updates(new DesktopPreferences(_home.Path));

        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Refused, updates.State);
        Assert.StartsWith("The download didn't finish", updates.Status, StringComparison.Ordinal);
        Assert.False(updates.ShowsNotice);
        Assert.True(updates.UpdateCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_quit_installs_only_within_25_hours_of_a_check_that_offered_it_so_a_sleep_then_a_quit_waits_for_a_check()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);

        _clock.Advance(TimeSpan.FromHours(47));
        await updates.CheckNowCommand.ExecuteAsync(null);

        // The computer sleeps for 26 hours and the person quits on waking, before any check has run.
        _clock.Advance(TimeSpan.FromHours(26));
        Assert.False(updates.MayInstallAtQuit);
        Assert.Equal("keypaste 1.0.1 is ready. Installs when you quit, once a check confirms dl.keypaste.com still offers it.", updates.Status);
        Assert.False(updates.InstallAtQuit(1));

        // The release was withdrawn while it slept: the check on waking drops it.
        _updater.Offer = null;
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.False(updates.InstallAtQuit(1));
        Assert.Empty(_updater.Finished);

        _updater.Offer = Feed("1.0.1");
        await updates.CheckNowCommand.ExecuteAsync(null);
        _clock.Advance(AppUpdates.InstallAtQuitAfter);
        await updates.CheckNowCommand.ExecuteAsync(null);
        _clock.Advance(AppUpdates.LastCheckFresh - TimeSpan.FromMinutes(1));
        Assert.True(updates.InstallAtQuit(1));
    }

    [Fact]
    public async Task Update_now_reads_the_feed_again_and_a_withdrawn_release_does_not_install()
    {
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);
        var cleared = _updater.Cleared;

        _updater.Offer = null;
        await updates.UpdateCommand.ExecuteAsync(null);

        Assert.Empty(_relaunched);
        Assert.Equal(UpdateState.Current, updates.State);
        Assert.Equal(cleared + 1, _updater.Cleared);
        Assert.True(updates.ShowsNotice);
        Assert.Equal("keypaste no longer offers this update. Nothing changed. Check for updates again.", updates.NoticeText);
        Assert.False(updates.NoticeOffersUpdateNow);
    }

    [Fact]
    public async Task Update_now_readies_a_newer_release_the_feed_now_offers_and_says_so_without_quitting()
    {
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);

        _updater.Offer = Feed("1.0.2");
        await updates.UpdateCommand.ExecuteAsync(null);

        Assert.Empty(_relaunched);
        Assert.Equal(["1.0.1", "1.0.2"], _updater.Prepares);
        Assert.Equal(UpdateState.Ready, updates.State);
        Assert.Equal("A newer keypaste, 1.0.2, came out and is ready instead.", updates.NoticeText);

        await updates.UpdateCommand.ExecuteAsync(null);
        Assert.Single(_relaunched);
    }

    [Fact]
    public async Task Update_now_installs_the_ready_update_when_the_feed_cannot_be_reached()
    {
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);

        _updater.Answered = false;
        await updates.UpdateCommand.ExecuteAsync(null);

        Assert.Single(_relaunched);
        Assert.Equal(UpdateState.Installing, updates.State);
    }

    [Fact]
    public async Task A_declined_quit_after_update_now_leaves_the_update_ready()
    {
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);
        await updates.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.Installing, updates.State);

        updates.StayedOpen();

        Assert.Equal(UpdateState.Ready, updates.State);
        Assert.True(updates.ShowsNotice);
        Assert.True(updates.UpdateCommand.CanExecute(null));
        Assert.Empty(_updater.Finished);
        await updates.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(2, _relaunched.Count);
    }

    [Fact]
    public async Task A_check_that_comes_back_once_update_now_has_begun_changes_nothing()
    {
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);
        var slow = new TaskCompletionSource<UpdateCheck>();
        _updater.Next = slow;
        var late = updates.CheckNowCommand.ExecuteAsync(null);

        await updates.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.Installing, updates.State);
        var cleared = _updater.Cleared;

        slow.SetResult(new UpdateCheck(true, null, null));
        await late;

        Assert.Equal(UpdateState.Installing, updates.State);
        Assert.Equal(cleared, _updater.Cleared);
        updates.FinishAndReopen(Assert.Single(_relaunched), 9);
        Assert.Equal([(9, true)], _updater.Finished);
    }

    [Fact]
    public async Task A_quit_before_48_hours_installs_nothing_and_a_quit_after_installs_without_opening_the_app()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);

        _clock.Advance(AppUpdates.InstallAtQuitAfter - TimeSpan.FromMinutes(1));
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.False(updates.MayInstallAtQuit);
        Assert.False(updates.InstallAtQuit(7));
        Assert.Empty(_updater.Finished);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(updates.MayInstallAtQuit);
        Assert.Equal("keypaste 1.0.1 is ready. Installs when you quit.", updates.Status);
        Assert.True(updates.InstallAtQuit(7));

        Assert.Equal([(7, false)], _updater.Finished);
        Assert.Equal("1.0.1", new DesktopPreferences(_home.Path).Current.UpdateInstalled);
        Assert.Empty(_relaunched);
    }

    [Fact]
    public async Task The_48_hours_count_from_when_this_computer_first_found_the_release_across_restarts()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1");

        using (var first = Updates(new DesktopPreferences(_home.Path)))
        {
            await first.CheckNowCommand.ExecuteAsync(null);
        }

        _clock.Advance(TimeSpan.FromHours(47));
        using var second = Updates(new DesktopPreferences(_home.Path));
        await second.CheckNowCommand.ExecuteAsync(null);
        Assert.False(second.MayInstallAtQuit);

        _clock.Advance(TimeSpan.FromHours(1));
        Assert.True(second.InstallAtQuit(1));
    }

    [Fact]
    public async Task By_default_a_quit_never_installs_and_the_notice_offers_update_now()
    {
        _updater.Offer = Feed("1.0.1");
        var preferences = new DesktopPreferences(_home.Path);
        Assert.False(preferences.Current.InstallUpdatesAutomatically);
        using var updates = Updates(preferences);
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Ready, updates.State);
        Assert.True(updates.ShowsNotice);
        Assert.True(updates.NoticeOffersUpdateNow);
        Assert.Equal("keypaste 1.0.1 is ready.", updates.Status);
        _clock.Advance(AppUpdates.InstallAtQuitAfter * 10);
        Assert.False(updates.InstallAtQuit(1));
        Assert.Empty(_updater.Finished);

        await updates.UpdateCommand.ExecuteAsync(null);
        Assert.Single(_relaunched);
    }

    [Fact]
    public async Task With_check_for_updates_off_a_quit_never_installs()
    {
        _updater.Offer = Feed("1.0.1");
        var preferences = new DesktopPreferences(_home.Path);
        using var updates = Updates(preferences);
        await updates.CheckNowCommand.ExecuteAsync(null);

        preferences.Update(settings => settings with { CheckForUpdates = false });
        _clock.Advance(AppUpdates.InstallAtQuitAfter);

        Assert.False(updates.InstallAtQuit(1));
        Assert.Empty(_updater.Finished);
    }

    [Fact]
    public async Task Turning_automatic_installs_off_while_an_update_is_ready_leaves_it_to_update_now()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1");
        var preferences = new DesktopPreferences(_home.Path);
        using var updates = Updates(preferences);
        await updates.CheckNowCommand.ExecuteAsync(null);
        var redrawn = 0;
        updates.PropertyChanged += (_, _) => redrawn++;

        preferences.Update(settings => settings with { InstallUpdatesAutomatically = false });

        Assert.True(redrawn > 0);
        Assert.True(updates.ShowsNotice);
        Assert.True(updates.NoticeOffersUpdateNow);
        _clock.Advance(AppUpdates.InstallAtQuitAfter);
        Assert.False(updates.InstallAtQuit(1));
    }

    [Fact]
    public async Task A_release_withdrawn_from_the_feed_is_dropped_with_its_package_and_never_installs()
    {
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);
        var cleared = _updater.Cleared;

        _updater.Offer = null;
        _clock.Advance(AppUpdates.InstallAtQuitAfter);
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.Current, updates.State);
        Assert.Equal(cleared + 1, _updater.Cleared);
        Assert.False(updates.ShowsNotice);
        Assert.False(updates.InstallAtQuit(1));
        Assert.Null(new DesktopPreferences(_home.Path).Current.UpdateFound);
    }

    [Fact]
    public async Task A_later_release_replaces_a_ready_one_and_starts_its_own_48_hours()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);

        _clock.Advance(AppUpdates.InstallAtQuitAfter);
        _updater.Offer = Feed("1.0.2");
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(["1.0.1", "1.0.2"], _updater.Prepares);
        Assert.Equal("keypaste 1.0.2 is ready", updates.NoticeText);
        Assert.False(updates.InstallAtQuit(1));
        _clock.Advance(AppUpdates.InstallAtQuitAfter);
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.True(updates.InstallAtQuit(1));
    }

    [Fact]
    public async Task A_check_that_reaches_nothing_keeps_the_ready_update_but_holds_back_the_install_at_quit()
    {
        InstallUpdatesAutomatically();
        _updater.Offer = Feed("1.0.1");
        using var updates = Updates(new DesktopPreferences(_home.Path));
        await updates.CheckNowCommand.ExecuteAsync(null);
        _clock.Advance(AppUpdates.InstallAtQuitAfter);

        _updater.Answered = false;
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.Ready, updates.State);
        Assert.False(updates.MayInstallAtQuit);

        _updater.Answered = true;
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.True(updates.MayInstallAtQuit);
        Assert.Single(_updater.Prepares);
    }

    [Fact]
    public async Task A_check_that_reaches_nothing_says_so()
    {
        using var updates = Updates(new DesktopPreferences(_home.Path));
        _updater.Answered = false;

        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.CheckFailed, updates.State);
        Assert.False(updates.ShowsNotice);
    }

    [Fact]
    public async Task The_first_start_after_an_update_says_so_once_with_the_feeds_line_and_whats_new()
    {
        var preferences = new DesktopPreferences(_home.Path);
        preferences.KeepUpdateRecords(null, "1.0.0");
        _updater.Named = Feed("1.0.0", "Fixes the idle lock.");

        using (var updates = Updates(preferences))
        {
            updates.Start();

            Assert.True(updates.ShowsNotice);
            Assert.Equal("Updated to 1.0.0.", updates.NoticeText);
            Assert.True(updates.ShowsResult);
            Assert.False(updates.ShowsReadyStrip);
            Assert.False(updates.ResultIsWarning);
            Assert.Equal(Strings.WhatsNew, updates.ResultAction);
            Assert.Same(updates.WhatsNewCommand, updates.ResultCommand);
            Assert.False(updates.NoticeOffersUpdateNow);
            Assert.Null(updates.NoticeNotes);
            Assert.Null(new DesktopPreferences(_home.Path).Current.UpdateInstalled);

            _clock.Advance(AppUpdates.FirstCheck);
            await Drained();
            Assert.Equal("Fixes the idle lock.", updates.NoticeNotes);

            updates.WhatsNewCommand.Execute(null);
            Assert.Equal("https://github.com/notinferred/keypaste/blob/main/CHANGELOG.md#100", Assert.Single(_web.Opened).ToString());

            updates.DismissNoticeCommand.Execute(null);
            Assert.False(updates.ShowsNotice);
        }

        using var again = Updates(new DesktopPreferences(_home.Path));
        again.Start();
        Assert.False(again.ShowsNotice);
    }

    [Fact]
    public async Task Whats_new_dismisses_only_the_notice_of_the_version_just_installed()
    {
        var preferences = new DesktopPreferences(_home.Path);
        preferences.KeepUpdateRecords(null, "1.0.0");
        using var updates = Updates(preferences);
        updates.Start();
        Assert.Equal(Strings.WhatsNew, updates.ResultAction);

        updates.ResultCommand!.Execute(null);

        Assert.Equal("#100", Assert.Single(_web.Opened).Fragment);
        Assert.False(updates.ShowsNotice);
        Assert.Null(updates.ResultAction);

        _updater.Offer = Feed("1.0.1");
        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.True(updates.ShowsReadyStrip);
        updates.WhatsNewCommand.Execute(null);
        Assert.Equal("#101", _web.Opened[^1].Fragment);
        Assert.True(updates.ShowsReadyStrip);
    }

    [Fact]
    public void An_update_that_did_not_take_says_nothing_of_it()
    {
        var preferences = new DesktopPreferences(_home.Path);
        preferences.KeepUpdateRecords(null, "1.0.1");
        using var updates = Updates(preferences);

        updates.Start();

        Assert.False(updates.ShowsNotice);
        Assert.Null(new DesktopPreferences(_home.Path).Current.UpdateInstalled);
    }

    [Theory]
    [InlineData("1.0.1", "#101")]
    [InlineData("1.0.1-rc.3", "#101-rc3")]
    [InlineData("12.3.45", "#12345")]
    public void Whats_new_is_the_changelog_section_its_version_names_as_keypaste_com_links_it(string version, string anchor) =>
        Assert.Equal(AppUpdates.ChangelogAddress + anchor, AppUpdates.WhatsNewAddress(Version(version)).ToString());

    [Fact]
    public async Task A_copy_that_cannot_update_itself_never_checks_and_says_where_versions_come_from()
    {
        using var updates = new AppUpdates(null, new DesktopPreferences(_home.Path), _clock, action => action());
        updates.Start();
        _clock.Advance(AppUpdates.BetweenChecks);
        await Drained();

        Assert.Equal(UpdateState.Unavailable, updates.State);
        Assert.False(updates.CanUpdateItself);
        Assert.False(updates.CheckNowCommand.CanExecute(null));
        Assert.False(updates.OffersCheckNow);
        Assert.False(updates.ShowsNotice);
        Assert.False(updates.InstallAtQuit(1));
        Assert.Contains("keypaste.com", updates.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mac_copy_on_its_disk_image_offers_move_to_applications_and_quits_into_the_moved_copy()
    {
        var moves = 0;
        using var updates = Unavailable(new InstallRoute(InstalledBy.DiskImage, null, null), move: () =>
        {
            moves++;
            return Ready();
        });

        Assert.Contains("disk image", updates.Status, StringComparison.Ordinal);
        Assert.True(updates.OffersMoveToApplications);
        Assert.False(updates.OffersInstaller);
        Assert.False(updates.OffersCheckNow);

        await updates.MoveToApplicationsCommand.ExecuteAsync(null);

        Assert.Equal(1, moves);
        Assert.Single(_relaunched);
        Assert.Equal(UpdateState.Moving, updates.State);
        Assert.False(updates.OffersMoveToApplications);
    }

    [Fact]
    public async Task A_refused_move_says_how_to_move_by_hand_quits_nothing_and_can_be_tried_again()
    {
        using var updates = Unavailable(new InstallRoute(InstalledBy.DiskImage, null, null), move: () => Refused(UpdateRefusal.CannotReplace));

        await updates.MoveToApplicationsCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.MoveRefused, updates.State);
        Assert.Contains("Finder", updates.Status, StringComparison.Ordinal);
        Assert.Empty(_relaunched);
        Assert.True(updates.MoveToApplicationsCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_quit_the_person_takes_back_removes_the_moved_copy_and_offers_the_move_again()
    {
        var discarded = 0;
        using var updates = Unavailable(new InstallRoute(InstalledBy.DiskImage, null, null), move: () => UpdateInstall.Ready((_, _) => { }, () => discarded++));

        await updates.MoveToApplicationsCommand.ExecuteAsync(null);
        updates.StayedOpen();

        Assert.Equal(1, discarded);
        Assert.Equal(UpdateState.MoveRefused, updates.State);
        Assert.True(updates.OffersMoveToApplications);
    }

    /// <summary>The quit Move to Applications asks for finishes the move and opens the moved copy, as Update now's does its update.</summary>
    [Fact]
    public async Task The_quit_after_move_to_applications_finishes_the_move_and_opens_the_moved_copy()
    {
        var finished = new List<(int, bool)>();
        using var updates = Unavailable(new InstallRoute(InstalledBy.DiskImage, null, null), move: () => UpdateInstall.Ready((id, reopen) => finished.Add((id, reopen))));

        await updates.MoveToApplicationsCommand.ExecuteAsync(null);
        updates.FinishAndReopen(Assert.Single(_relaunched), 7);
        updates.FinishAndReopen(_relaunched[0], 7);

        Assert.Equal([(7, true)], finished);
    }

    [Fact]
    public async Task A_move_that_throws_is_refused_and_quits_nothing()
    {
        using var updates = Unavailable(new InstallRoute(InstalledBy.DiskImage, null, null), move: () => throw new IOException("Applications is gone"));

        await updates.MoveToApplicationsCommand.ExecuteAsync(null);

        Assert.Equal(UpdateState.MoveRefused, updates.State);
        Assert.Empty(_relaunched);
    }

    [Fact]
    public void A_mac_copy_on_another_disk_says_so_and_still_offers_the_move()
    {
        using var updates = Unavailable(new InstallRoute(InstalledBy.OtherVolume, null, null), move: Ready);

        Assert.Contains("another disk", updates.Status, StringComparison.Ordinal);
        Assert.DoesNotContain("disk image", updates.Status, StringComparison.Ordinal);
        Assert.True(updates.OffersMoveToApplications);
    }

    [Fact]
    public void An_archives_copy_opens_the_download_page_only_when_asked()
    {
        var web = new RecordingLauncher();
        using var updates = Unavailable(new InstallRoute(InstalledBy.Archive, null, null), web: web);

        Assert.Contains("archive", updates.Status, StringComparison.Ordinal);
        Assert.True(updates.OffersInstaller);
        Assert.False(updates.OffersMoveToApplications);
        Assert.Empty(web.Opened);

        updates.GetInstallerCommand.Execute(null);

        Assert.Equal([new Uri("https://keypaste.com/download/")], web.Opened);
    }

    [Fact]
    public void A_package_managers_copy_names_the_manager_and_its_command_and_offers_nothing_to_click()
    {
        using var updates = Unavailable(new InstallRoute(InstalledBy.Homebrew, null, "brew upgrade --cask keypaste"), web: new RecordingLauncher());

        Assert.Equal("Homebrew installed this copy, so Homebrew updates it. To update, run:", updates.Status);
        Assert.Equal("brew upgrade --cask keypaste", updates.PackageUpdateCommand);
        Assert.False(updates.OffersInstaller);
        Assert.False(updates.OffersMoveToApplications);
        Assert.False(updates.CheckNowCommand.CanExecute(null));
    }

    [Fact]
    public void A_copy_that_updates_itself_shows_no_route()
    {
        using var updates = new AppUpdates(_updater, new DesktopPreferences(_home.Path), _clock, action => action())
        {
            Route = new InstallRoute(InstalledBy.Homebrew, null, "brew upgrade --cask keypaste"),
            Web = new RecordingLauncher(),
            MoveToApplications = Ready,
        };

        Assert.Null(updates.PackageUpdateCommand);
        Assert.False(updates.OffersInstaller);
        Assert.False(updates.OffersMoveToApplications);
    }

    [Fact]
    public async Task The_app_menu_shows_update_to_only_while_a_release_is_offered_and_it_installs_at_once()
    {
        using var vault = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: vault.Home);
        using var updates = Updates(new DesktopPreferences(_home.Path));
        var commands = new AppCommands(new AppCommandHost { Session = session, Shell = () => null, Unlock = () => null, Updates = updates }, mac: true);
        var update = commands.AppMenu.OfType<AppCommand>().Single(command => command.Shows is not null);
        var reworded = 0;
        update.Reworded += () => reworded++;

        Assert.False(update.IsShown);
        Assert.False(update.CanRun());
        Assert.Same(update, commands.AppMenu[1]);

        _updater.Offer = Feed("1.0.1");
        await updates.CheckNowCommand.ExecuteAsync(null);

        Assert.True(update.IsShown);
        Assert.True(reworded > 0);
        Assert.Equal("Update to 1.0.1", update.HeaderNow);
        Assert.True(update.CanRun());

        update.Run();
        await Drained();
        Assert.Single(_relaunched);
    }

    private static SemanticVersion Version(string text) => SemanticVersion.TryParse(text, out var version) ? version : throw new ArgumentException(text, nameof(text));

    private static UpdateFeed Feed(string version, string? notes = null) => new(Version(version), notes);

    private static async Task Drained()
    {
        for (var i = 0; i < 5; i++)
        {
            await Task.Yield();
        }
    }

    /// <summary>Turns on Settings › About › Install updates automatically, which is off by default.</summary>
    private void InstallUpdatesAutomatically()
    {
        var preferences = new DesktopPreferences(_home.Path);
        preferences.Update(settings => settings with { InstallUpdatesAutomatically = true });
    }

    private AppUpdates Updates(DesktopPreferences preferences) =>
        new(_updater, preferences, _clock, action => action()) { Relaunch = _relaunched.Add, Web = _web };

    private AppUpdates Unavailable(InstallRoute route, Func<UpdateInstall>? move = null, IWebLauncher? web = null) =>
        new(null, new DesktopPreferences(_home.Path), _clock, action => action())
        {
            Relaunch = _relaunched.Add,
            Route = route,
            Web = web,
            MoveToApplications = move,
        };

    private static UpdateInstall Ready() => UpdateInstall.Ready((_, _) => { });

    private static UpdateInstall Refused(UpdateRefusal refusal) => UpdateInstall.Refused(refusal);

    private sealed class RecordingLauncher : IWebLauncher
    {
        internal List<Uri> Opened { get; } = [];

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeUpdater : IAppUpdater
    {
        internal UpdateFeed? Offer { get; set; }

        internal UpdateFeed? Named { get; set; }

        internal bool Answered { get; set; } = true;

        internal UpdateRefusal? Refusal { get; set; }

        internal int Checks { get; private set; }

        internal int Cleared { get; private set; }

        internal List<string> Prepares { get; } = [];

        internal List<(int ProcessId, bool Reopen)> Finished { get; } = [];

        public SemanticVersion Running => Version("1.0.0");

        internal TaskCompletionSource<UpdateCheck>? Next { get; set; }

        /// <summary>Whether a check, or a download, goes on until it is cancelled.</summary>
        internal bool Holds { get; set; }

        internal bool HoldsPrepare { get; set; }

        private static async Task<T> CancelledAsync<T>(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("only a cancel ends this");
        }

        public Task<UpdateCheck> CheckAsync(CancellationToken ct)
        {
            Checks++;

            if (Holds)
            {
                return CancelledAsync<UpdateCheck>(ct);
            }

            if (Next is { } next)
            {
                Next = null;
                return next.Task;
            }

            return Task.FromResult(new UpdateCheck(Answered, Answered ? Offer : null, Answered ? Named ?? Offer : null));
        }

        public Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct)
        {
            Prepares.Add(offer.Version.ToString());
            progress?.Report(new UpdateProgress(UpdateStage.Downloading, 0.5));

            if (HoldsPrepare)
            {
                return CancelledAsync<UpdateInstall>(ct);
            }

            return Task.FromResult(Refusal is { } refusal ? UpdateInstall.Refused(refusal) : UpdateInstall.Ready((id, reopen) => Finished.Add((id, reopen))));
        }

        public void ClearStaging() => Cleared++;

        public void Dispose()
        {
        }
    }
}
