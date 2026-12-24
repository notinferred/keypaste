using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.CrashReports;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Settings › General's Offline mode: while it is on nothing reaches a server, what was asked says why, and every other setting
/// keeps its value and works again when it is off.
/// </summary>
/// <remarks>The updates' part is in <c>AppUpdatesTests</c>, and the gate every client sends through in <c>InternetAccessTests</c>.</remarks>
[Trait("Level", "UI")]
public sealed class OfflineModeTests
{
    private const string _why = "Offline mode is on; turn it off in keypaste's Settings.";

    private static readonly EntryName _example = new(string.Empty, "example");

    [Fact]
    public Task The_switch_is_the_last_section_of_General_and_leaves_every_other_setting_alone() => HeadlessSession.On(() =>
    {
        using var app = new Opened(signedIn: false);
        var settings = app.Settings();
        var before = app.Preferences.Current;
        var toggle = app.Named<ToggleSwitch>("OfflineMode");
        Assert.False(toggle.IsChecked);

        var headings = app.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.Classes.Contains("section-heading") && text.IsEffectivelyVisible)
            .Select(text => text.Text)
            .ToList();
        Assert.Equal("Internet", headings[^1]);
        Assert.Equal(
            "Nothing is sent over the internet. Share links, signing in and updates don't work until you turn it off.",
            app.Named<TextBlock>("OfflineModeNote").Text);

        toggle.IsChecked = true;
        WindowInput.Drain();

        Assert.True(settings.OfflineMode);
        Assert.Equal(before with { OfflineMode = true }, app.Preferences.Current);
        Assert.True(AppSettings.Load(KeypasteHome.SettingsPath(app.Home)).OfflineMode);

        toggle.IsChecked = false;
        WindowInput.Drain();
        Assert.False(AppSettings.Load(KeypasteHome.SettingsPath(app.Home)).OfflineMode);
    });

    /// <summary>With a settings file that can't be read keypaste is offline without anyone having chosen it, so General says why until it reads.</summary>
    [Fact]
    public Task General_says_why_it_is_offline_while_the_settings_file_cannot_be_read() => HeadlessSession.On(() =>
    {
        using var app = new Opened(signedIn: false, settings: "[[settings]]\nvault = ");
        app.Settings();
        Assert.Equal(
            "keypaste can't read app.toml, its settings file, which may say Offline mode is on. Nothing is sent over the internet until it can.",
            app.Named<TextBlock>("OfflineModeNote").Text);
        var toggle = app.Named<ToggleSwitch>("OfflineMode");
        Assert.True(toggle.IsChecked);

        toggle.IsChecked = false;
        WindowInput.Drain();
        Assert.True(app.Named<ToggleSwitch>("OfflineMode").IsChecked);
        Assert.True(app.Preferences.Internet.IsOffline);

        app.Shell.Current = Destinations.Of(DestinationKind.Diagnostics);
        WindowInput.Drain();
        app.Named<ToggleSwitch>("SendCrashReports").IsChecked = true;
        WindowInput.Drain();
        Assert.False(app.Named<ToggleSwitch>("SendCrashReports").IsChecked);
        app.Settings();

        // It reads now, and the change made on the open screen shows the file's own choices beside it.
        File.WriteAllText(KeypasteHome.SettingsPath(app.Home), "[[settings]]\nidle_timeout_seconds = 900\n");
        app.Settings().LockOnSleep = false;
        WindowInput.Drain();
        Assert.False(app.Named<ToggleSwitch>("OfflineMode").IsChecked);
        Assert.StartsWith("Nothing is sent over the internet. Share links", app.Named<TextBlock>("OfflineModeNote").Text, StringComparison.Ordinal);
        Assert.Equal(900, app.Settings().Idle.Seconds);
        Assert.False(app.Preferences.Internet.IsOffline);
    });

    [Fact]
    public Task Opening_Settings_reads_a_file_that_reads_again() => HeadlessSession.On(() =>
    {
        using var app = new Opened(signedIn: false, settings: "[[settings]]\nvault = ");
        Assert.True(app.Preferences.Internet.IsOffline);
        File.WriteAllText(KeypasteHome.SettingsPath(app.Home), "[[settings]]\nidle_timeout_seconds = 900\n");

        app.Settings();

        Assert.False(app.Preferences.Internet.IsOffline);
        Assert.False(app.Named<ToggleSwitch>("OfflineMode").IsChecked);
    });

    [Fact]
    public Task A_share_says_why_it_cannot_be_made_and_asks_no_terms() => HeadlessSession.On(async () =>
    {
        using var app = new Opened(signedIn: true);
        app.TurnOffline(true);

        var share = app.OpenShare();

        Assert.Equal(_why, share.Unavailable);
        Assert.Equal(_why, app.Named<TextBlock>("Unavailable").Text);
        Assert.False(share.CanRetry);
        Assert.False(share.CreateCommand.CanExecute(null));
        await share.CreateCommand.ExecuteAsync(null);
        Assert.Empty(app.Server.Requests);
        Assert.Equal(0, app.TermsAsked);
    });

    [Fact]
    public Task Signing_in_says_why_it_cannot_be_done_and_asks_no_terms() => HeadlessSession.On(async () =>
    {
        using var app = new Opened(signedIn: false);
        app.TurnOffline(true);
        var signIn = app.Settings().Account!.SignIn;
        signIn.Email = "sam@acme.dev";

        await signIn.SendCommand.ExecuteAsync(null);

        Assert.Equal(_why, signIn.Error);
        Assert.False(signIn.IsWaiting);
        Assert.Empty(app.Server.Requests);
        Assert.Equal(0, app.TermsAsked);

        // The Share sheet has said so already, so its Send can't be pressed.
        var share = app.OpenShare();
        share.SignIn!.Email = "sam@acme.dev";
        Assert.Equal(_why, share.Unavailable);
        Assert.False(share.SignIn.SendCommand.CanExecute(null));
    });

    [Fact]
    public Task A_link_check_and_an_end_of_a_link_say_why_and_send_nothing_and_work_when_it_is_off() => HeadlessSession.On(async () =>
    {
        using var app = new Opened(signedIn: true);
        TestAccount.AgreeToTerms(app.Home);
        await app.OpenShare().CreateCommand.ExecuteAsync(null);
        app.Shell.Share!.CancelCommand.Execute(null);
        var made = app.Server.Requests.Count;

        app.TurnOffline(true);
        app.Shell.Current = Destinations.Of(DestinationKind.Sharing);
        WindowInput.Drain();
        var links = Assert.IsType<SharingViewModel>(app.Shell.Content);
        await links.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(_why, links.CheckedText);

        links.Selected = links.Rows[0];
        await links.RevokeCommand.ExecuteAsync(null);
        Assert.Equal($"{_why} The link still opens.", links.Error);
        Assert.Equal(made, app.Server.Requests.Count);

        app.TurnOffline(false);
        await links.RefreshCommand.ExecuteAsync(null);
        Assert.StartsWith("Status checked ", links.CheckedText, StringComparison.Ordinal);
        Assert.True(app.Server.Requests.Count > made);
    });

    [Fact]
    public Task A_wait_for_a_sign_in_link_ends_as_it_is_turned_on() => HeadlessSession.On(async () =>
    {
        using var app = new Opened(signedIn: false);
        TestAccount.AgreeToTerms(app.Home);
        app.Server.ConfirmAtOnce = false;
        var signIn = app.Settings().Account!.SignIn;
        signIn.Email = "sam@acme.dev";
        await signIn.SendCommand.ExecuteAsync(null);
        Assert.True(signIn.IsWaiting);

        app.TurnOffline(true);
        app.Clock.Advance(TimeSpan.FromSeconds(30));
        await signIn.Waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(_why, signIn.Error);
        Assert.False(signIn.IsWaiting);
    });

    [Fact]
    public async Task Crash_reports_wait_and_are_sent_once_it_is_off()
    {
        using var home = new TempHome();
        var clock = new ManualClock(AppClock.Start);
        using var server = new FakeCrashServer();
        var preferences = new DesktopPreferences(home.Path);
        using var crashes = new CrashReporting(home.Path, preferences, CrashSender.KeypasteApi, clock, () => new Lent(server));
        crashes.Start();
        Assert.True(crashes.HasSender);

        preferences.Update(settings => settings with { OfflineMode = true });
        Assert.False(crashes.HasSender);
        Assert.True(crashes.IsOn);
        Assert.True(crashes.Crash(new InvalidOperationException("SENTINEL-OFFLINE")));
        clock.Advance(TimeSpan.FromHours(3));
        Assert.Empty(server.Requests);
        Assert.Single(crashes.Waiting());

        preferences.Update(settings => settings with { OfflineMode = false });
        Assert.True(crashes.HasSender);
        clock.Advance(TimeSpan.FromSeconds(30));
        await server.NextRequestAsync();
        Assert.Single(server.Requests);
    }

    /// <summary>A report kept while Offline mode was on never goes once crash reports are off, though the file can't be read and the choice isn't saved.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Crash_reports_kept_while_it_was_on_never_go_once_they_are_turned_off(bool broken)
    {
        using var home = new TempHome();
        var clock = new ManualClock(AppClock.Start);
        using var server = new FakeCrashServer();
        var preferences = new DesktopPreferences(home.Path);
        using var crashes = new CrashReporting(home.Path, preferences, CrashSender.KeypasteApi, clock, () => new Lent(server));
        crashes.Start();
        preferences.Update(settings => settings with { OfflineMode = true });
        Assert.True(crashes.Crash(new InvalidOperationException("SENTINEL-KEPT")));
        var file = KeypasteHome.SettingsPath(home.Path);
        var written = File.ReadAllText(file);

        if (broken)
        {
            File.WriteAllText(file, "[[settings]\nhalf an edit");
        }

        Assert.Equal(broken ? DesktopPreferences.NotKeptUnread : null, crashes.SetSending(false));
        Assert.Empty(crashes.Waiting());

        File.WriteAllText(file, broken ? written : File.ReadAllText(file));
        Assert.Null(preferences.Update(settings => settings with { OfflineMode = false }));
        clock.Advance(TimeSpan.FromHours(3));
        Assert.False(crashes.HasSender);
        Assert.Empty(server.Requests);
    }

    /// <summary>The server behind a handler the sender may dispose.</summary>
    private sealed class Lent(HttpMessageHandler inner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The app's shell over an unlocked vault and a fake share service.</summary>
    private sealed class Opened : IDisposable
    {
        private readonly TempVault _fixture = new();
        private readonly AppVaultSession _session;
        private readonly CrashReporting _crashes;

        internal Opened(bool signedIn, string? settings = null)
        {
            if (settings is not null)
            {
                File.WriteAllText(KeypasteHome.SettingsPath(_fixture.Home), settings);
            }

            Clock = new ManualClock(AppClock.Start);
            Server = new FakeShareServer { Now = AppClock.Start, ConfirmAtOnce = true };
            Preferences = new DesktopPreferences(_fixture.Home);
            _crashes = new CrashReporting(_fixture.Home, Preferences, endpoint: null, Clock);
            _session = new AppVaultSession(CheapKeyDerivation.Policy, Clock, home: _fixture.Home) { Internet = Preferences.Internet };
            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
            }

            if (signedIn)
            {
                TestAccount.SignIn(_fixture.Home);
            }

            Shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: Clock, preferences: Preferences)
            {
                Crashes = _crashes,
                ShareTransport = Server,
                Terms = new TermsGate(Preferences)
                {
                    Ask = (_, _, _) =>
                    {
                        TermsAsked++;
                        return Task.FromResult(false);
                    },
                },
            };
            Window = new Window { Width = 1280, Height = 1600, Content = new ShellView { DataContext = Shell } };
            Window.Show();
            WindowInput.Drain();
        }

        internal ManualClock Clock { get; }

        internal FakeShareServer Server { get; }

        internal DesktopPreferences Preferences { get; }

        internal ShellViewModel Shell { get; }

        internal Window Window { get; }

        internal int TermsAsked { get; private set; }

        internal string Home => _fixture.Home;

        internal void TurnOffline(bool on) => Preferences.Update(settings => settings with { OfflineMode = on });

        internal SettingsViewModel Settings()
        {
            Shell.Current = Destinations.Of(DestinationKind.Settings);
            WindowInput.Drain();
            return Assert.IsType<SettingsViewModel>(Shell.Content);
        }

        internal SharingViewModel OpenShare()
        {
            Shell.ShareCommand.Execute(_example);
            WindowInput.Drain();
            return Shell.Share!;
        }

        internal T Named<T>(string name)
            where T : Control =>
            Window.GetVisualDescendants().OfType<T>().First(control => control.Name == name);

        public void Dispose()
        {
            Window.Close();
            Shell.Dispose();
            _crashes.Dispose();
            _session.Dispose();
            Server.Dispose();
            _fixture.Dispose();
        }
    }
}
