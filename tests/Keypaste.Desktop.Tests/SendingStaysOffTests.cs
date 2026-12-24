using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Session;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>What the person stopped being sent is still stopped at the next start, whatever became of <c>app.toml</c> while the app ran, unless the file itself says otherwise.</summary>
[Trait("Level", "Integration")]
public sealed class SendingStaysOffTests : IDisposable
{
    private const string _broken = "[[settings]\nhalf an edit";

    private readonly TempVault _fixture = new();

    private string SettingsFile => KeypasteHome.SettingsPath(_fixture.Home);

    public void Dispose() => _fixture.Dispose();

    /// <summary>When the app writes what it runs as into the file: a change in Settings, something it records itself, an unlock, and Settings being opened.</summary>
    public static TheoryData<string> Moments => ["change", "record", "unlock", "settings opened"];

    [Theory]
    [MemberData(nameof(Moments))]
    public void A_file_deleted_while_the_app_runs_is_written_again_with_what_it_runs_as(string moment)
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\nsend_crash_reports = 0\n");
        var preferences = new DesktopPreferences(_fixture.Home);
        File.WriteAllText(SettingsFile, _broken);
        preferences.Update(settings => settings with { OfflineMode = true });
        File.Delete(SettingsFile);

        Reach(moment, preferences);

        var next = AppSettings.Load(SettingsFile);
        Assert.Equal((true, false, 900), (next.OfflineMode, next.SendCrashReports, next.IdleTimeoutSeconds));
    }

    /// <summary>What <c>keypaste use</c> makes of a deleted file holds no answer on what is sent, so the app's go into it; the vault it chose stays.</summary>
    [Theory]
    [MemberData(nameof(Moments))]
    public void A_file_a_terminal_command_made_again_gets_what_the_person_stopped(string moment)
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nsend_crash_reports = 0\n[[updates]]\ncheck_automatically = 0\n[[internet]]\noffline_mode = 1\n");
        var preferences = new DesktopPreferences(_fixture.Home);
        File.Delete(SettingsFile);
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(_fixture.Home, _fixture.Path_, onlyIfNone: false));

        Reach(moment, preferences);

        Assert.Equal((false, false, true), Next());
        Assert.True(ChosenVault.Same(_fixture.Path_, AppSettings.Load(SettingsFile).Vault));
    }

    [Theory]
    [MemberData(nameof(Moments))]
    public void An_answer_put_in_the_file_while_the_app_runs_stays(string moment)
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nsend_crash_reports = 0\n[[updates]]\ncheck_automatically = 0\n[[internet]]\noffline_mode = 1\n");
        var preferences = new DesktopPreferences(_fixture.Home);
        File.WriteAllText(SettingsFile, "[[settings]]\nsend_crash_reports = 1\n[[updates]]\ncheck_automatically = 1\n[[internet]]\noffline_mode = 0\n");

        Reach(moment, preferences);
        Reach(moment, preferences);

        Assert.Equal((true, true, false), Next());
    }

    /// <summary>A stop that couldn't be saved is saved once the file is mended, whether it had an answer from before the stop or none, with nothing to switch again.</summary>
    [Theory]
    [InlineData("change", true)]
    [InlineData("change", false)]
    [InlineData("record", true)]
    [InlineData("record", false)]
    [InlineData("unlock", true)]
    [InlineData("unlock", false)]
    [InlineData("settings opened", true)]
    [InlineData("settings opened", false)]
    public void A_stop_a_broken_file_could_not_take_is_saved_once_it_reads_again(string moment, bool answered)
    {
        var whole = answered ? "[[settings]]\nsend_crash_reports = 1\n[[updates]]\ncheck_automatically = 1\n[[internet]]\noffline_mode = 0\n" : "[[settings]]\nidle_timeout_seconds = 900\n";
        File.WriteAllText(SettingsFile, whole);
        var preferences = new DesktopPreferences(_fixture.Home);
        File.WriteAllText(SettingsFile, _broken);
        preferences.Update(settings => settings with { SendCrashReports = false });
        preferences.Update(settings => settings with { CheckForUpdates = false });
        preferences.Update(settings => settings with { OfflineMode = true });
        File.WriteAllText(SettingsFile, whole);
        var wentOnline = false;
        preferences.Changed += (_, _) => wentOnline |= !preferences.Internet.IsOffline;

        Reach(moment, preferences);

        Assert.Equal((false, false, true), Next());
        Assert.False(wentOnline);
    }

    /// <summary>Mending the file with an answer it didn't have before is a choice too, and the later one.</summary>
    [Fact]
    public void An_answer_added_while_mending_the_file_stays()
    {
        File.WriteAllText(SettingsFile, "[[settings]]\nidle_timeout_seconds = 900\n");
        var preferences = new DesktopPreferences(_fixture.Home);
        File.WriteAllText(SettingsFile, _broken);
        preferences.Update(settings => settings with { OfflineMode = true });
        File.WriteAllText(SettingsFile, "[[internet]]\noffline_mode = 0\n");

        preferences.ReadAgain();

        Assert.False(AppSettings.Load(SettingsFile).OfflineMode);
    }

    /// <summary>What a run only assumed of a file it never read isn't written, whoever makes the file again.</summary>
    [Theory]
    [MemberData(nameof(Moments))]
    public void Nothing_assumed_of_a_file_never_read_is_written(string moment)
    {
        File.WriteAllText(SettingsFile, _broken);
        var preferences = new DesktopPreferences(_fixture.Home);
        File.Delete(SettingsFile);
        ChosenVault.Choose(_fixture.Home, _fixture.Path_, onlyIfNone: false);

        Reach(moment, preferences);

        Assert.Equal((true, true, false), Next());
        Assert.DoesNotContain("send_crash_reports", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
        Assert.DoesNotContain("offline_mode", File.ReadAllText(SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void Turning_it_on_again_in_Settings_is_what_the_file_keeps()
    {
        var preferences = new DesktopPreferences(_fixture.Home);
        preferences.Update(settings => settings with { OfflineMode = true, SendCrashReports = false, CheckForUpdates = false });
        preferences.Update(settings => settings with { OfflineMode = false, SendCrashReports = true, CheckForUpdates = true });

        preferences.ReadAgain();

        Assert.Equal((true, true, false), Next());
    }

    /// <summary>Whether crash reports, update checks and Offline mode are on at the next start.</summary>
    private (bool Reports, bool Updates, bool Offline) Next()
    {
        var next = new DesktopPreferences(_fixture.Home).Current;
        return (next.SendCrashReports != false, next.CheckForUpdates, next.OfflineMode);
    }

    private void Reach(string moment, DesktopPreferences preferences)
    {
        switch (moment)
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
                Unlock(preferences);
                break;
        }
    }

    private void Unlock(DesktopPreferences preferences)
    {
        AppVaultSession NewSession() => new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
#pragma warning disable CA2000 // The open vaults own the session.
        using var vaults = new OpenVaults(NewSession(), NewSession, (_, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk()), preferences: preferences);
#pragma warning restore CA2000
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, vaults.InView.Session.TryUnlock(_fixture.Path_, master.Value));
        Assert.Single(AppSettings.Load(SettingsFile).AccountVaults);
    }
}
