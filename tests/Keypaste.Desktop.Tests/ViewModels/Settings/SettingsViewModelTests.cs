using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// Settings apply at once, survive a restart, and cannot produce a vault that never locks.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SettingsViewModelTests
{
    private readonly SaidNotices _said = new();

    [Fact]
    public void Choosing_a_timeout_re_arms_the_session_immediately()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), TimeSpan.FromHours(4));
        using var model = Screen(session, fixture);

        model.Idle = model.IdleChoices.Single(c => c.Seconds == 60);

        Assert.Equal(TimeSpan.FromMinutes(1), session.IdleTimeout);
    }

    [Fact]
    public void Choosing_the_vault_for_agents_and_the_CLI_writes_it_and_a_later_preference_keeps_it()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(), home: fixture.Home);
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        using var model = Screen(session, fixture);
        Assert.False(model.IsThisVaultChosen);
        Assert.Equal("None", model.AgentVault?.Label);

        model.AgentVault = model.AgentVaultChoices.Single(choice => choice.Path == fixture.Path_);
        model.LockOnSleep = false;

        Assert.True(model.IsThisVaultChosen);
        Assert.False(model.UseThisVaultCommand.CanExecute(null));
        Assert.Equal(fixture.Path_, model.AgentVault?.Path);
        Assert.DoesNotContain(model.AgentVaultChoices, choice => choice.Path is null);
        Assert.Single(model.AgentVaultChoices);
        Assert.False(model.OffersAgentVaultChoice, "the one vault was offered as a choice");
        Assert.Equal(fixture.Path_, ChosenVault.Read(fixture.Home));
        Assert.False(AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home)).LockOnSleep);
    }

    /// <summary>What the two lists show is what is in force, a time a hand edit wrote included, and a choice is written at once; neither offers never.</summary>
    [Fact]
    public void The_clear_and_the_hide_show_the_time_in_force_and_write_the_one_chosen()
    {
        using var fixture = new TempVault();
        var preferences = new DesktopPreferences(fixture.Home);
        preferences.Update(settings => settings with { ClearCopiedSeconds = 20 });
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(), home: fixture.Home);
        using var model = new SettingsViewModel(session, fixture.Home, preferences);

        Assert.Equal(["10 seconds", "15 seconds", "20 seconds", "30 seconds", "1 minute"], model.ClearCopiedChoices.Select(choice => choice.Label));
        Assert.Equal("20 seconds", model.ClearCopied.Label);
        Assert.Equal(["15 seconds", "30 seconds", "1 minute", "5 minutes"], model.HideRevealedChoices.Select(choice => choice.Label));
        Assert.Equal("1 minute", model.HideRevealed.Label);

        model.ClearCopied = model.ClearCopiedChoices.Single(choice => choice.Seconds == 30);
        model.HideRevealed = model.HideRevealedChoices.Single(choice => choice.Seconds == 15);

        Assert.Equal(TimeSpan.FromSeconds(30), preferences.ClearsCopiedAfter());
        Assert.Equal(TimeSpan.FromSeconds(15), preferences.HidesRevealedAfter);
        var saved = AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home));
        Assert.Equal((30, 15), (saved.ClearCopiedSeconds, saved.HideRevealedSeconds));
    }

    [Fact]
    public void A_preference_saved_later_keeps_a_vault_chosen_behind_the_app()
    {
        using var fixture = new TempVault();
        var preferences = new DesktopPreferences(fixture.Home);
        ChosenVault.Choose(fixture.Home, fixture.Path_, onlyIfNone: false);

        Assert.Null(preferences.Update(settings => settings with { IdleTimeoutSeconds = 900 }));

        Assert.Equal(fixture.Path_, ChosenVault.Read(fixture.Home));
        Assert.Equal(900, AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home)).IdleTimeoutSeconds);
    }

    [Fact]
    public void A_preference_that_cannot_be_saved_says_what_to_do_next()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a folder is closed to writing by its Unix mode");
            return;
        }

        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var model = Screen(session, fixture);
        var allowed = File.GetUnixFileMode(fixture.Home);
        File.SetUnixFileMode(fixture.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            model.LockOnSleep = false;
        }
        finally
        {
            File.SetUnixFileMode(fixture.Home, allowed);
        }

        Assert.False(model.LockOnSleep);
        Assert.Equal("That preference could not be saved, so it will not survive a restart. Check that keypaste's folder can be written, then change it again.", _said.Last);
    }

    /// <summary>A file that can't be read holds choices nobody has seen, so a change is refused and neither the file nor the screen takes it.</summary>
    [Fact]
    public void A_change_while_app_toml_cannot_be_read_is_refused_and_changes_nothing()
    {
        using var fixture = new TempVault();
        var file = KeypasteHome.SettingsPath(fixture.Home);
        const string Broken = "[[settings]]\nidle_timeout_seconds = \"900\nvault = ";
        File.WriteAllText(file, Broken);
        var preferences = new DesktopPreferences(fixture.Home);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var model = Screen(session, fixture, preferences);
        var before = (model.OfflineMode, model.LockOnSleep, model.StayInTray, model.Idle, model.KeepLog);

        model.OfflineMode = false;
        model.LockOnSleep = false;
        model.StayInTray = !model.StayInTray;
        model.Idle = model.IdleChoices.First(choice => choice != model.Idle);
        model.KeepLog = model.KeepLogChoices.First(choice => choice != model.KeepLog);

        Assert.Equal("keypaste can't read app.toml, its settings file, so nothing was changed. Correct or delete the file, then try again.", _said.Last);
        Assert.Equal(before, (model.OfflineMode, model.LockOnSleep, model.StayInTray, model.Idle, model.KeepLog));
        Assert.True(preferences.Internet.IsOffline);
        Assert.Equal(Broken, File.ReadAllText(file));
    }

    /// <summary>What the app only assumed while the file couldn't be read never becomes a saved choice.</summary>
    [Fact]
    public void A_change_once_app_toml_reads_again_saves_that_change_alone()
    {
        using var fixture = new TempVault();
        var file = KeypasteHome.SettingsPath(fixture.Home);
        File.WriteAllText(file, "[[settings]]\nidle_timeout_seconds = ");
        var preferences = new DesktopPreferences(fixture.Home);
        File.WriteAllText(file, "[[settings]]\nidle_timeout_seconds = 900\n");

        Assert.Null(preferences.Update(settings => settings with { LockOnSleep = false }));

        var expected = AppSettings.Default with { IdleTimeoutSeconds = 900, LockOnSleep = false };
        Assert.Equal(expected, AppSettings.Load(file));
        Assert.Equal(expected, preferences.Current);
        Assert.DoesNotContain("offline_mode", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.DoesNotContain("send_crash_reports", File.ReadAllText(file), StringComparison.Ordinal);
    }

    /// <summary>A file that breaks while the app runs can't keep it sending: turning Offline mode on, or a sender off, holds for the run and says it wasn't saved.</summary>
    [Fact]
    public void A_change_that_stops_sending_holds_for_the_run_when_app_toml_breaks_and_one_that_starts_it_is_refused()
    {
        const string Broken = "[[settings]\nhalf an edit";
        const string NotKept = "keypaste can't read app.toml, its settings file, so that change will not survive a restart. Correct or delete the file, then change it again.";
        using var fixture = new TempVault();
        var file = KeypasteHome.SettingsPath(fixture.Home);
        var preferences = new DesktopPreferences(fixture.Home);
        File.WriteAllText(file, Broken);
        var told = 0;
        preferences.Changed += (_, _) => told++;

        Assert.Equal(NotKept, preferences.Update(settings => settings with { SendCrashReports = false }));
        Assert.Equal(NotKept, preferences.Update(settings => settings with { CheckForUpdates = false }));
        Assert.Equal(NotKept, preferences.Update(settings => settings with { OfflineMode = true }));
        var stopped = AppSettings.Default with { SendCrashReports = false, CheckForUpdates = false, OfflineMode = true };
        Assert.Equal((stopped, 3), (preferences.Current, told));
        Assert.True(preferences.Internet.IsOffline);

        Assert.Equal(DesktopPreferences.NotRead, preferences.Update(settings => settings with { SendCrashReports = true }));
        Assert.Equal(DesktopPreferences.NotRead, preferences.Update(settings => settings with { CheckForUpdates = true }));
        Assert.Equal(DesktopPreferences.NotRead, preferences.Update(settings => settings with { OfflineMode = false }));
        Assert.Equal(DesktopPreferences.NotRead, preferences.Update(settings => settings with { LockOnSleep = false }));
        Assert.Equal((stopped, 3), (preferences.Current, told));
        Assert.Equal(Broken, File.ReadAllText(file));
    }

    /// <summary>Deleting the file, as the notice says to, turns nothing the person stopped back on: what the app runs as is written again, whatever writes first.</summary>
    [Theory]
    [InlineData("change")]
    [InlineData("record")]
    [InlineData("settings opened")]
    [InlineData("unlock")]
    public void A_deleted_app_toml_is_written_again_with_what_the_app_runs_as(string writer)
    {
        using var fixture = new TempVault();
        var file = KeypasteHome.SettingsPath(fixture.Home);
        File.WriteAllText(file, "[[settings]]\nidle_timeout_seconds = 900\nsend_crash_reports = 0\n");
        var preferences = new DesktopPreferences(fixture.Home);
        File.WriteAllText(file, "[[settings]\nhalf an edit");
        preferences.Update(settings => settings with { OfflineMode = true });
        File.Delete(file);

        switch (writer)
        {
            case "change":
                Assert.Null(preferences.Update(settings => settings with { LockOnSleep = false }));
                break;
            case "record":
                Assert.True(preferences.Record(settings => settings with { CloseAsked = true }));
                break;
            case "settings opened":
                preferences.ReadAgain();
                break;
            default:
                AppVaultSession NewSession() => new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
#pragma warning disable CA2000 // The open vaults own the session.
                using (var vaults = new OpenVaults(NewSession(), NewSession, (_, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk()), preferences: preferences))
#pragma warning restore CA2000
                using (var master = TempVault.Secret(TempVault.Password))
                {
                    Assert.Equal(UnlockOutcome.Opened, vaults.InView.Session.TryUnlock(fixture.Path_, master.Value));
                }

                Assert.Single(AppSettings.Load(file).AccountVaults);
                break;
        }

        var next = AppSettings.Load(file);
        Assert.Equal((true, false, 900), (next.OfflineMode, next.SendCrashReports, next.IdleTimeoutSeconds));
    }

    /// <summary>What was only assumed of a file never read isn't saved once the file is deleted either.</summary>
    [Fact]
    public void A_deleted_app_toml_that_never_read_leaves_the_defaults_and_the_change_alone()
    {
        using var fixture = new TempVault();
        var file = KeypasteHome.SettingsPath(fixture.Home);
        File.WriteAllText(file, "[[settings]]\nidle_timeout_seconds = ");
        var preferences = new DesktopPreferences(fixture.Home);
        File.Delete(file);

        Assert.Null(preferences.Update(settings => settings with { LockOnSleep = false }));

        Assert.Equal(AppSettings.Default with { LockOnSleep = false }, AppSettings.Load(file));
        Assert.DoesNotContain("offline_mode", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.DoesNotContain("send_crash_reports", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void An_edit_made_by_hand_while_the_app_runs_outlives_a_change_in_Settings()
    {
        using var fixture = new TempVault();
        var file = KeypasteHome.SettingsPath(fixture.Home);
        var preferences = new DesktopPreferences(fixture.Home);
        File.WriteAllText(file, "[[internet]]\noffline_mode = 1\n");

        Assert.Null(preferences.Update(settings => settings with { LockOnSleep = false }));

        Assert.Equal((true, false), (AppSettings.Load(file).OfflineMode, AppSettings.Load(file).LockOnSleep));
    }

    /// <summary>
    /// There is deliberately no "never" — it would be the one setting everybody chose the first
    /// time the countdown interrupted them, and it would turn off the idle lock altogether.
    /// </summary>
    [Fact]
    public void Every_offered_timeout_actually_locks()
    {
        Assert.NotEmpty(SettingsViewModel.Offered);

        foreach (var choice in SettingsViewModel.Offered)
        {
            Assert.InRange(
                choice.Seconds,
                AppSettings.MinimumIdleTimeoutSeconds,
                AppSettings.MaximumIdleTimeoutSeconds);
        }
    }

    /// <summary>
    /// A number the list does not offer is named rather than rounded off, because the alternative
    /// is a screen showing a timeout the vault is not using.
    /// </summary>
    [Fact]
    public void A_timeout_the_list_does_not_offer_is_shown_as_the_one_in_force()
    {
        using var fixture = new TempVault();
        Written(fixture, seconds: 137);

        var preferences = new DesktopPreferences(fixture.Home);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), preferences.IdleTimeout);
        using var model = new SettingsViewModel(session, fixture.Home, preferences);

        Assert.Equal(TimeSpan.FromSeconds(137), session.IdleTimeout);
        Assert.Equal(137, model.Idle.Seconds);
        Assert.Equal("2 minutes 17 seconds", model.Idle.Label);
        Assert.Equal(SettingsViewModel.Offered.Count + 1, model.IdleChoices.Count);
    }

    [Fact]
    public void The_agent_log_is_kept_a_year_until_chosen_and_a_choice_reaches_the_file_the_owner_reads()
    {
        using var fixture = new TempVault();
        var preferences = new DesktopPreferences(fixture.Home);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), preferences.IdleTimeout);
        using var model = new SettingsViewModel(session, fixture.Home, preferences);

        Assert.Equal(["90 days", "1 year", "2 years", "Forever"], model.KeepLogChoices.Select(choice => choice.Label));
        Assert.Equal(AuditRetention.DefaultDays, model.KeepLog.Days);

        model.KeepLog = model.KeepLogChoices.Single(choice => choice.Days == AuditRetention.Forever);

        Assert.Equal(AuditRetention.Forever, AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home)).KeepLogDays);
    }

    [Fact]
    public void An_offered_timeout_adds_nothing_to_the_list()
    {
        using var fixture = new TempVault();
        Written(fixture, seconds: 1800);

        var preferences = new DesktopPreferences(fixture.Home);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), preferences.IdleTimeout);
        using var model = new SettingsViewModel(session, fixture.Home, preferences);

        Assert.Equal("30 minutes", model.Idle.Label);
        Assert.Equal(SettingsViewModel.Offered.Count, model.IdleChoices.Count);
    }

    [Fact]
    public void Forgetting_them_all_empties_the_recent_list()
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();

        Assert.NotEmpty(RecentVaults.Load(KeypasteHome.RecentPath(fixture.Home)));

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var model = Screen(session, fixture);
        Assert.Equal("1 vault", model.RecentVaultsCount);

        model.AskForgetAllCommand.Press();

        Assert.True(model.IsConfirmingForgetAll);
        Assert.NotEmpty(RecentVaults.Load(KeypasteHome.RecentPath(fixture.Home)));

        model.CancelForgetAllCommand.Press();

        Assert.False(model.IsConfirmingForgetAll);
        Assert.NotEmpty(RecentVaults.Load(KeypasteHome.RecentPath(fixture.Home)));

        model.AskForgetAllCommand.Press();
        model.ForgetAllCommand.Press();

        Assert.False(model.IsConfirmingForgetAll);
        Assert.Empty(RecentVaults.Load(KeypasteHome.RecentPath(fixture.Home)));
        Assert.Equal("The recent vaults list is empty.", _said.Last);
        Assert.Equal(("None", false), (model.RecentVaultsCount, model.HasRecentVaults));
    }

    [Fact]
    public void Reduce_transparency_is_kept_in_app_toml_and_the_window_follows_at_once()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        var preferences = new DesktopPreferences(fixture.Home);
        using var model = new SettingsViewModel(session, fixture.Home, preferences);
        var told = 0;
        preferences.Changed += (_, _) => told++;

        model.ReduceTransparency = true;

        Assert.True(preferences.ReduceTransparency);
        Assert.Equal(1, told);
        Assert.True(AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home)).ReduceTransparency);
        Assert.True(new DesktopPreferences(fixture.Home).ReduceTransparency);
        Assert.Equal(OperatingSystem.IsMacOS(), SettingsViewModel.OffersReduceTransparency);
    }

    private SettingsViewModel Screen(AppVaultSession session, TempVault fixture, DesktopPreferences? preferences = null) =>
        new(session, fixture.Home, preferences ?? new DesktopPreferences(fixture.Home)) { Toast = _said.Tell };

    private static void Written(TempVault fixture, int seconds) =>
        AppSettings.Save(
            KeypasteHome.SettingsPath(fixture.Home),
            AppSettings.Default with { IdleTimeoutSeconds = seconds });
}
