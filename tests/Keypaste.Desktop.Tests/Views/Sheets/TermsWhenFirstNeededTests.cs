using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Terms;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Settings;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Sheets;

/// <summary>
/// The terms of use are asked the first time something needs keypaste's online services: signing in, making a share link on
/// keypaste.com or turning crash reports on. Nothing asks at launch, Cancel sends nothing, and one agreement, kept in
/// <c>app.toml</c> where the CLI keeps it too, stands for every service until the terms' date changes.
/// </summary>
[Trait("Level", "UI")]
public sealed class TermsWhenFirstNeededTests
{
    private const string _signInAgreement = "Agreeing accepts the terms for keypaste's online services and sends your sign-in link.";

    private const string _shareAgreement = "Agreeing accepts the terms for keypaste's online services and makes the share link.";

    private const string _switchAgreement = "Agreeing accepts the terms for keypaste's online services and turns crash reports on.";

    private static readonly EntryName _example = new(string.Empty, "example");

    private static string Toml(string home) => KeypasteHome.SettingsPath(home);

    private static IEnumerable<string> Texts(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? string.Empty);

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(control => control.Name == name);

    private static void Key(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        WindowInput.Drain();
    }

    private static ClassicDesktopStyleApplicationLifetime Lifetime()
    {
        var lifetime = new ClassicDesktopStyleApplicationLifetime();
        typeof(ClassicDesktopStyleApplicationLifetime).GetMethod("SubscribeGlobalEvents", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(lifetime, null);
        return lifetime;
    }

    private static MainWindow ShowLink()
    {
        var window = new MainWindow { Width = WindowChrome.DefaultWidth, Height = WindowChrome.DefaultHeight };
        window.FindControl<ContentControl>("Root")!.Content = new TermsLink { DataContext = TermsOfUse.Carried };
        window.Show();
        RenderedShell.Drain();
        return window;
    }

    /// <summary>A shell over an unlocked vault, against a fake share service, whose gate answers as <see cref="Answer"/> says and remembers what it was asked.</summary>
    private sealed class Online : IDisposable
    {
        private readonly TempVault _fixture = new();
        private readonly AppVaultSession _session;
        private readonly Window _window;

        internal Online(bool signedIn)
        {
            Server = new FakeShareServer { Now = AppClock.Start, ConfirmAtOnce = true };
            _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home);
            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
            }

            if (signedIn)
            {
                TestAccount.SignIn(_fixture.Home);
            }

            Preferences = new DesktopPreferences(_fixture.Home);
            Gate = new TermsGate(Preferences) { Ask = AskAsync };
            Shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: new ManualClock(AppClock.Start), preferences: Preferences)
            {
                ShareTransport = Server,
                Terms = Gate,
            };
            _window = new Window { Width = 1280, Height = 800, Content = new ShellView { DataContext = Shell } };
            _window.Show();
            WindowInput.Drain();
        }

        internal FakeShareServer Server { get; }

        internal DesktopPreferences Preferences { get; }

        internal TermsGate Gate { get; }

        internal ShellViewModel Shell { get; }

        internal string Home => _fixture.Home;

        internal bool Answer { get; set; }

        internal List<TermsAgreementViewModel> Asked { get; } = [];

        internal string? AgreedOnDisk => AppSettings.Load(Toml(Home)).TermsAgreed;

        internal bool Shared => Server.Requests.Any(request => request.Method == HttpMethod.Post && request.Uri.AbsolutePath == "/v1/share");

        internal SharingViewModel OpenShare()
        {
            Shell.ShareCommand.Execute(_example);
            WindowInput.Drain();
            return Shell.Share!;
        }

        private Task<bool> AskAsync(TermsOfUse terms, string agreement, Action agree)
        {
            var asking = new TermsAgreementViewModel(terms, agreement, agree);
            Asked.Add(asking);
            if (Answer)
            {
                asking.AgreeCommand.Execute(null);
            }

            return Task.FromResult(asking.Agreed);
        }

        public void Dispose()
        {
            _window.Close();
            Shell.Dispose();
            _session.Dispose();
            Server.Dispose();
            _fixture.Dispose();
        }
    }

    [Fact]
    public Task A_start_at_login_and_the_window_it_then_opens_ask_for_no_terms_and_send_nothing() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        File.WriteAllText(Toml(fixture.Home), "[[settings]]\nstay_in_tray = 1\n");
        var written = File.ReadAllText(Toml(fixture.Home));
        var preferences = new DesktopPreferences(fixture.Home);
        using var crashes = new CrashReporting(fixture.Home, preferences, endpoint: null);
        crashes.Start();
        using var lifetime = Lifetime();
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences, Crashes = crashes };
        app.Launch(lifetime, background: true);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        RenderedShell.Drain();

        Assert.DoesNotContain(lifetime.Windows, window => window.IsVisible);

        app.OpenWindow();
        RenderedShell.Drain();

        Assert.IsType<UnlockView>(lifetime.MainWindow!.FindControl<ContentControl>("Root")!.Content);
        Assert.DoesNotContain(lifetime.Windows, window => window is TermsAgreementWindow);
        Assert.False(crashes.IsOn);
        Assert.False(crashes.Crash(new InvalidOperationException("SENTINEL-BACKGROUND")));
        Assert.False(Directory.Exists(crashes.Folder));
        Assert.Equal(written, File.ReadAllText(Toml(fixture.Home)));
    });

    [Fact]
    public Task A_share_on_keypaste_com_asks_before_its_first_link_Cancel_sends_nothing_and_Agree_is_asked_once() => HeadlessSession.On(async () =>
    {
        using var online = new Online(signedIn: true);
        var share = online.OpenShare();

        await share.CreateCommand.ExecuteAsync(null);

        Assert.Equal(_shareAgreement, Assert.Single(online.Asked).Agreement);
        Assert.False(online.Shared);
        Assert.Null(online.AgreedOnDisk);

        online.Answer = true;
        await share.CreateCommand.ExecuteAsync(null);

        Assert.Equal(2, online.Asked.Count);
        Assert.True(online.Shared);
        Assert.Equal(TermsOfUse.Carried.Version, online.AgreedOnDisk);

        online.Shell.Share?.CancelCommand.Execute(null);
        WindowInput.Drain();
        await online.OpenShare().CreateCommand.ExecuteAsync(null);
        Assert.Equal(2, online.Asked.Count);
    });

    [Fact]
    public Task Signing_in_asks_before_the_link_is_mailed_and_the_link_it_then_makes_asks_nothing_more() => HeadlessSession.On(async () =>
    {
        using var online = new Online(signedIn: false);
        var share = online.OpenShare();
        var signIn = share.SignIn!;
        signIn.Email = "sam@acme.dev";

        await signIn.SendCommand.ExecuteAsync(null);

        Assert.Equal(_signInAgreement, Assert.Single(online.Asked).Agreement);
        Assert.Empty(online.Server.Mailed);
        Assert.True(signIn.IsAsking);

        online.Answer = true;
        await signIn.SendCommand.ExecuteAsync(null);
        await signIn.Waiting.ConfigureAwait(true);

        Assert.Equal(["sam@acme.dev"], online.Server.Mailed);
        Assert.Equal(TermsOfUse.Carried.Version, online.AgreedOnDisk);

        await share.CreateCommand.ExecuteAsync(null);
        Assert.Equal(2, online.Asked.Count);
        Assert.True(online.Shared);
    });

    [Fact]
    public Task Settings_sign_in_asks_for_the_same_terms_before_it_mails_a_link() => HeadlessSession.On(async () =>
    {
        using var online = new Online(signedIn: false);
        online.Shell.Current = Navigation.Destinations.Of(Navigation.DestinationKind.Settings);
        WindowInput.Drain();
        var signIn = ((SettingsViewModel)online.Shell.Content!).Account!.SignIn;
        signIn.Email = "sam@acme.dev";

        await signIn.SendCommand.ExecuteAsync(null);

        Assert.Equal(_signInAgreement, Assert.Single(online.Asked).Agreement);
        Assert.Empty(online.Server.Mailed);
    });

    [Fact]
    public Task An_agreement_the_CLI_recorded_after_launch_is_taken_and_a_later_save_keeps_it() => HeadlessSession.On(async () =>
    {
        using var online = new Online(signedIn: true);
        TestAccount.AgreeToTerms(online.Home);

        await online.OpenShare().CreateCommand.ExecuteAsync(null);

        Assert.Empty(online.Asked);
        Assert.True(online.Shared);

        online.Preferences.Update(online.Preferences.Current with { LockOnSleep = false });
        Assert.Equal(TermsOfUse.Carried.Version, online.AgreedOnDisk);
    });

    [Fact]
    public Task An_agreement_to_an_earlier_date_is_asked_again() => HeadlessSession.On(async () =>
    {
        using var online = new Online(signedIn: true);
        File.WriteAllText(Toml(online.Home), "[[settings]]\nterms = \"2020-01-01\"\n");

        await online.OpenShare().CreateCommand.ExecuteAsync(null);

        Assert.Single(online.Asked);
        Assert.False(online.Shared);
    });

    [Fact]
    public Task The_window_says_what_agreeing_does_holds_Cancel_for_Return_and_Escape_and_only_Agree_records() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var preferences = new DesktopPreferences(fixture.Home);
        var window = new MainWindow { Width = WindowChrome.DefaultWidth, Height = WindowChrome.DefaultHeight };
        window.Show();
        var gate = new TermsGate(preferences) { Ask = AskInWindow };

        async Task<bool> AskInWindow(TermsOfUse terms, string agreement, Action agree)
        {
            var asking = new TermsAgreementViewModel(terms, agreement, agree);
            await new TermsAgreementWindow { DataContext = asking }.ShowDialog(window).ConfigureAwait(true);
            return asking.Agreed;
        }

        var cancelled = gate.AgreedFirstAsync(_signInAgreement);
        RenderedShell.Drain();
        var asking = Assert.IsType<TermsAgreementWindow>(Assert.Single(window.OwnedWindows));
        Assert.Contains(_signInAgreement, Texts(asking));
        Assert.Equal($"Terms of use. {_signInAgreement}", asking.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live")).Text);
        Assert.True(Named<Button>(asking, "OpenTerms").IsEffectivelyVisible);
        Assert.True(Named<Button>(asking, "Deny").IsFocused);
        asking.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.False(await cancelled.ConfigureAwait(true));

        var escaped = gate.AgreedFirstAsync(_signInAgreement);
        RenderedShell.Drain();
        var question = Assert.IsType<TermsAgreementWindow>(Assert.Single(window.OwnedWindows));
        var read = Named<Button>(question, "OpenTerms");
        WindowInput.Tap(question, read);
        var reader = Assert.IsType<LegalTextWindow>(Assert.Single(question.OwnedWindows));
        WindowInput.Escape(reader);
        Assert.True(read.IsFocused);
        question.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.False(await escaped.ConfigureAwait(true));
        Assert.False(File.Exists(Toml(fixture.Home)));

        var agreed = gate.AgreedFirstAsync(_signInAgreement);
        RenderedShell.Drain();
        var agreeing = Assert.IsType<TermsAgreementWindow>(Assert.Single(window.OwnedWindows));
        WindowInput.Tap(agreeing, Named<Button>(agreeing, "Agree"));
        RenderedShell.Drain();
        Assert.True(await agreed.ConfigureAwait(true));
        Assert.Empty(window.OwnedWindows);
        Assert.Equal(TermsOfUse.Carried.Version, AppSettings.Load(Toml(fixture.Home)).TermsAgreed);
        window.Close();
    });

    [Fact]
    public Task Diagnostics_switch_under_terms_not_agreed_to_asks_in_a_window_that_stays_off_on_Escape_and_starts_on_Agree() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        File.WriteAllText(Toml(fixture.Home), "[[settings]]\nstay_in_tray = 1\nsend_crash_reports = 0\nterms = \"2020-01-01\"\n");
        var preferences = new DesktopPreferences(fixture.Home);
        using var crashes = new CrashReporting(fixture.Home, preferences, endpoint: null);
        var settings = new DiagnosticsViewModel(session, fixture.Home, crashes);
        var window = new MainWindow { Width = WindowChrome.DefaultWidth, Height = WindowChrome.DefaultHeight };
        var root = window.FindControl<ContentControl>("Root")!;
        root.Content = new DiagnosticsView { DataContext = settings };
        window.Show();
        RenderedShell.Drain();
        var toggle = Named<ToggleSwitch>(window, "SendCrashReports");

        toggle.IsChecked = true;
        RenderedShell.Drain();

        var asking = Assert.IsType<TermsAgreementWindow>(Assert.Single(window.OwnedWindows));
        Assert.Contains(_switchAgreement, Texts(asking));
        Assert.True(Named<Button>(asking, "Deny").IsFocused);

        asking.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Empty(window.OwnedWindows);
        Assert.False(crashes.IsOn);

        toggle.IsChecked = true;
        RenderedShell.Drain();
        Assert.IsType<TermsAgreementWindow>(Assert.Single(window.OwnedWindows)).KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();
        Assert.Empty(window.OwnedWindows);
        Assert.False(crashes.IsOn);
        Assert.False(toggle.IsChecked);

        toggle.IsChecked = true;
        RenderedShell.Drain();
        var agreeing = Assert.IsType<TermsAgreementWindow>(Assert.Single(window.OwnedWindows));
        WindowInput.Tap(agreeing, Named<Button>(agreeing, "Agree"));
        RenderedShell.Drain();

        Assert.True(crashes.IsOn);
        Assert.True(toggle.IsChecked);
        window.Close();
    });

    [Fact]
    public Task A_lock_while_the_switch_asks_closes_the_question() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        File.WriteAllText(Toml(fixture.Home), "[[settings]]\nstay_in_tray = 1\nsend_crash_reports = 0\n");
        var preferences = new DesktopPreferences(fixture.Home);
        using var crashes = new CrashReporting(fixture.Home, preferences, endpoint: null);
        var settings = new DiagnosticsViewModel(session, fixture.Home, crashes);
        var window = new MainWindow { Width = WindowChrome.DefaultWidth, Height = WindowChrome.DefaultHeight };
        var root = window.FindControl<ContentControl>("Root")!;
        root.Content = new DiagnosticsView { DataContext = settings };
        window.Show();
        RenderedShell.Drain();
        settings.SendCrashReports = true;
        RenderedShell.Drain();
        Assert.Single(window.OwnedWindows);

        root.Content = null;
        RenderedShell.Drain();

        Assert.Empty(window.OwnedWindows);
        Assert.False(crashes.IsOn);
        window.Close();
    });

    [Fact]
    public Task The_link_opens_the_whole_terms_which_the_keyboard_scrolls_and_Escape_closes_back_to_the_link() => HeadlessSession.On(() =>
    {
        var window = ShowLink();
        var link = Named<Button>(window, "OpenTerms");
        link.Focus();
        RenderedShell.Drain();

        Key(window, PhysicalKey.Enter);
        RenderedShell.Drain();

        var terms = Assert.IsType<LegalTextWindow>(Assert.Single(window.OwnedWindows));
        var text = Named<ScrollViewer>(terms, "LegalText");
        Assert.True(text.IsFocused);
        var shown = Texts(terms).ToList();
        Assert.Contains(TermsOfUse.Carried.Title, shown);
        Assert.Contains(shown, words => words.StartsWith("Last updated ", StringComparison.Ordinal));
        Assert.All(TermsOfUse.Carried.Sections, section => Assert.Contains(section.Heading, shown));

        var paragraphs = terms.GetVisualDescendants().OfType<SelectableTextBlock>().Where(block => block.IsVisible).ToList();
        Assert.Equal(TermsOfUse.Carried.Sections.SelectMany(section => section.Paragraphs).Select(words => words.StartsWith("- ", StringComparison.Ordinal) ? "• " + words[2..] : words), paragraphs.Select(block => block.Text));
        Key(terms, PhysicalKey.Tab);
        Assert.True(Named<Button>(terms, "OpenOnline").IsFocused);
        Key(terms, PhysicalKey.Tab);
        Assert.True(Named<Button>(terms, "Dismiss").IsFocused);
        Key(terms, PhysicalKey.Tab);
        Assert.True(text.IsFocused);
        Key(terms, PhysicalKey.PageDown);
        Assert.True(text.Offset.Y > 0);
        Key(terms, PhysicalKey.PageUp);

        var moves = 0;
        terms.StartMove = _ => moves++;
        WindowInput.Tap(terms, paragraphs[0]);
        WindowInput.Tap(terms, paragraphs[0]);
        Assert.False(string.IsNullOrEmpty(paragraphs[0].SelectedText));
        Assert.Equal(0, moves);

        terms.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Empty(window.OwnedWindows);
        Assert.True(link.IsFocused);
        window.Close();
    });

    [Fact]
    public Task A_link_taken_off_screen_while_the_terms_are_open_closes_them() => HeadlessSession.On(() =>
    {
        var window = ShowLink();

        Named<Button>(window, "OpenTerms").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        RenderedShell.Drain();
        Assert.Single(window.OwnedWindows);

        window.FindControl<ContentControl>("Root")!.Content = null;
        RenderedShell.Drain();

        Assert.Empty(window.OwnedWindows);
        window.Close();
    });

    // A kept answer stands; a yes under older terms sends nothing until the new ones are agreed to, and nothing asks at a start.
    [Theory]
    [InlineData(1, true, true)]
    [InlineData(0, true, false)]
    [InlineData(1, false, false)]
    [InlineData(0, false, false)]
    public void A_kept_answer_stands_and_a_yes_under_older_terms_waits_for_the_new_ones(int chose, bool sameTerms, bool sends)
    {
        using var fixture = new TempVault();
        var terms = sameTerms ? TermsOfUse.Carried.Version : "2020-01-01";
        var written = $"[[settings]]\nsend_crash_reports = {chose}\nterms = \"{terms}\"\n";
        File.WriteAllText(Toml(fixture.Home), written);

        using var crashes = new CrashReporting(fixture.Home, new DesktopPreferences(fixture.Home), endpoint: null);
        crashes.Start();

        Assert.Equal(sends, crashes.IsOn);
        Assert.Equal(written, File.ReadAllText(Toml(fixture.Home)));
    }

    [Fact]
    public void Agree_under_new_terms_keeps_sending_under_them_at_the_next_start()
    {
        using var fixture = new TempVault();
        File.WriteAllText(Toml(fixture.Home), "[[settings]]\nsend_crash_reports = 1\nterms = \"2020-01-01\"\n");

        using (var crashes = new CrashReporting(fixture.Home, new DesktopPreferences(fixture.Home), endpoint: null))
        {
            crashes.Agree(send: true);
            Assert.True(crashes.IsOn);
        }

        using var next = new CrashReporting(fixture.Home, new DesktopPreferences(fixture.Home), endpoint: null);
        Assert.True(next.IsOn);
    }

    [Fact]
    public void Diagnostics_shows_its_plain_switch_whatever_the_file_says_and_turning_it_off_stops_reports()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        var preferences = new DesktopPreferences(fixture.Home);
        using var crashes = new CrashReporting(fixture.Home, preferences, endpoint: null);
        var settings = new DiagnosticsViewModel(session, fixture.Home, crashes);
        crashes.Agree(send: true);

        Assert.True(settings.HasCrashReports);
        Assert.True(settings.SendCrashReports);

        settings.SendCrashReports = false;

        Assert.False(crashes.IsOn);
        Assert.Equal(false, AppSettings.Load(Toml(fixture.Home)).SendCrashReports);
    }
}
