using Keypaste.Core.CrashReports;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// Diagnostics' Send crash reports switch shows whether reports are sent and changes it, and Diagnostics lists each report
/// waiting as a row whose View shows the exact JSON a request would carry, with Delete.
/// </summary>
[Trait("Level", "Integration")]
public sealed class CrashReportScreensTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;
    private readonly DesktopPreferences _preferences;
    private readonly CrashReporting _crashes;
    private readonly SaidNotices _said = new();

    public CrashReportScreensTests()
    {
        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
        _preferences = new DesktopPreferences(_fixture.Home);
        _crashes = new CrashReporting(_fixture.Home, _preferences, endpoint: null, _clock);
    }

    private string SettingsFile => KeypasteHome.SettingsPath(_fixture.Home);

    public void Dispose()
    {
        _crashes.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void The_switch_shows_the_state_and_turning_it_off_deletes_what_waits_and_saves_zero()
    {
        _crashes.SetSending(true);
        _crashes.Crash(Thrown());
        var settings = Diagnostics();

        Assert.True(settings.HasCrashReports);
        Assert.True(settings.SendCrashReports);

        settings.SendCrashReports = false;

        Assert.False(settings.SendCrashReports);
        Assert.False(_crashes.IsOn);
        Assert.Empty(_crashes.Waiting());
        Assert.False(Directory.Exists(_crashes.Folder));
        Assert.False(AppSettings.Load(SettingsFile).SendCrashReports);
        Assert.Empty(_said.All);

        settings.SendCrashReports = true;

        Assert.True(_crashes.IsOn);
        Assert.Equal((true, null), (AppSettings.Load(SettingsFile).SendCrashReports, AppSettings.Load(SettingsFile).TermsAgreed));
    }

    [Fact]
    public void A_preference_changed_after_the_switch_keeps_it()
    {
        _crashes.SetSending(true);
        _crashes.SetSending(false);
        Diagnostics().SendCrashReports = true;
        using var settings = new SettingsViewModel(_session, _fixture.Home, _preferences);

        settings.LockOnSleep = false;

        var saved = AppSettings.Load(SettingsFile);
        Assert.Equal((true, false), (saved.SendCrashReports, saved.LockOnSleep));
        Assert.True(_crashes.IsOn);
    }

    [Fact]
    public void Untouched_the_switch_shows_on()
    {
        Assert.True(Diagnostics().SendCrashReports);
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public void Without_crash_reports_composed_the_switch_is_not_offered()
    {
        var settings = new DiagnosticsViewModel(_session, _fixture.Home);

        Assert.False(settings.HasCrashReports);
        Assert.False(settings.SendCrashReports);

        settings.SendCrashReports = true;

        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public void Diagnostics_lists_each_waiting_report_as_its_exact_json_and_delete_removes_it()
    {
        _crashes.SetSending(true);
        _crashes.Crash(Thrown());
        _crashes.Unexpected(Thrown(), CrashSites.PromptSite);
        var waiting = _crashes.Waiting();

        var diagnostics = new DiagnosticsViewModel(_session, _fixture.Home, _crashes);

        Assert.True(diagnostics.HasCrashReports);
        Assert.Equal(waiting.Select(report => report.Text), diagnostics.Reports.Select(row => AsSent(row.Json)));
        Assert.Equal(
            "2 crash reports are waiting to be sent. This copy of keypaste was not built as one of its packages, so it sends none of them.",
            diagnostics.ReportsSummary);

        diagnostics.Reports[0].AskDeleteCommand.Press();
        Assert.True(diagnostics.Reports[0].IsConfirming);
        Assert.Equal(2, _crashes.Waiting().Count);
        diagnostics.Reports[0].CancelDeleteCommand.Press();
        Assert.False(diagnostics.Reports[0].IsConfirming);
        Assert.Equal(2, _crashes.Waiting().Count);

        diagnostics.Reports[0].DeleteCommand.Press();

        Assert.Equal([waiting[1].Text], diagnostics.Reports.Select(row => AsSent(row.Json)));
        Assert.Equal([waiting[1].Text], _crashes.Waiting().Select(report => report.Text));
        Assert.StartsWith("1 crash report is waiting to be sent.", diagnostics.ReportsSummary, StringComparison.Ordinal);

        diagnostics.Reports[0].DeleteCommand.Press();

        Assert.Empty(diagnostics.Reports);
        Assert.Equal("No crash reports are waiting to be sent.", diagnostics.ReportsSummary);
    }

    // The sheet's lines without what sets them out, which is what the request carries.
    private static string AsSent(string lines) => string.Concat(lines.Split('\n').Select(line => line.TrimStart(' '))).Replace("\": ", "\":", StringComparison.Ordinal);

    [Fact]
    public void A_waiting_report_reads_as_its_day_and_exception_and_View_opens_and_closes_its_json()
    {
        _crashes.SetSending(true);
        _crashes.Crash(Thrown());

        var row = Assert.Single(Diagnostics().Reports);

        // A35: the row is named by its day as the person's culture writes it, its value the exception's type.
        var day = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime).ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal($"Crash on {day}", row.Named);
        Assert.Equal("InvalidOperationException", row.Kind);
        Assert.Equal($"Crash on {day} · InvalidOperationException", row.Title);
        Assert.Equal(($"Crash on {day}", "{\n  \"schema\": "), (row.Heading, row.Json[..14]));
        Assert.False(row.IsViewing);
        row.ViewCommand.Press();
        Assert.True(row.IsViewing);
        row.CloseViewCommand.Press();
        Assert.False(row.IsViewing);
        row.AskDeleteCommand.Press();
        Assert.Equal("Delete this report? It won't be sent.", row.Shown);
        Assert.Equal(row.Shown, row.Named);
    }

    [Fact]
    public void Diagnostics_says_when_the_switch_is_off_and_where_nothing_is_composed_shows_no_list()
    {
        _crashes.SetSending(true);
        _crashes.SetSending(false);

        Assert.Equal("Send crash reports is off, so none are kept.", new DiagnosticsViewModel(_session, _fixture.Home, _crashes).ReportsSummary);

        var none = new DiagnosticsViewModel(_session, _fixture.Home);
        Assert.False(none.HasCrashReports);
        Assert.Empty(none.Reports);
    }

    [Fact]
    public void Diagnostics_names_reports_a_sending_build_has_waiting_with_nothing_more()
    {
        using var sending = new CrashReporting(_fixture.Home, _preferences, CrashSender.KeypasteApi, _clock, () => new FakeCrashServer());
        sending.SetSending(true);
        sending.Crash(Thrown());

        Assert.Equal(
            "1 crash report is waiting to be sent.",
            new DiagnosticsViewModel(_session, _fixture.Home, sending).ReportsSummary);
    }

    [Fact]
    public void The_shell_tells_crash_reports_each_screen_it_shows()
    {
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        using var shell = new ShellViewModel(_session, _fixture.Home, null, clock: _clock, preferences: _preferences) { Crashes = _crashes };

        Assert.Equal("items", _crashes.Screen);

        shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.Equal("settings", _crashes.Screen);

        shell.Current = Destinations.Of(DestinationKind.Diagnostics);
        Assert.Equal("diagnostics", _crashes.Screen);
        Assert.True(Assert.IsType<DiagnosticsViewModel>(shell.Content).HasCrashReports);
    }

    private DiagnosticsViewModel Diagnostics() => new(_session, _fixture.Home, _crashes) { Toast = _said.Tell };

    private static InvalidOperationException Thrown()
    {
        try
        {
            throw new InvalidOperationException("SENTINEL-SCREENS-MESSAGE");
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }
}
