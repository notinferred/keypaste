using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.App.Session;
using Keypaste.App.Terms;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>
/// The terms of use are agreed to once, on one first-launch screen whose action is Agree, beside a yes of its own for
/// crash reports that starts off: nothing is sent without that yes, a kept answer stands, and nothing else in the app asks.
/// </summary>
public sealed class FirstLaunchTermsTests
{
    private const string _agreement = "keypaste's online services have terms. The app is open source.";

    private const string _switchAgreement = "Agreeing accepts the terms for keypaste's online services and turns crash reports on.";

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

    private static MainWindow ShowScreen(Action<bool> agree)
    {
        var window = new MainWindow { Width = WindowChrome.DefaultWidth, Height = WindowChrome.DefaultHeight };
        window.FindControl<ContentControl>("Root")!.Content = new FirstLaunchView { DataContext = new FirstLaunchViewModel(TermsOfUse.Carried, agree) };
        window.Show();
        RenderedShell.Drain();
        return window;
    }

    [Fact]
    public Task The_screen_says_what_agreeing_means_links_the_terms_asks_crash_reports_apart_and_Return_agrees() => HeadlessSession.On(() =>
    {
        var agreed = new List<bool>();
        var window = ShowScreen(agreed.Add);

        Assert.Contains(_agreement, Texts(window));
        Assert.True(Named<Button>(window, "OpenTerms").IsEffectivelyVisible);
        var crashReports = Assert.Single(window.GetVisualDescendants().OfType<CheckBox>());
        Assert.Equal(("SendCrashReports", false), (crashReports.Name, crashReports.IsChecked));
        Assert.True(Named<Button>(window, "OpenSourceCode").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "Quit").IsEffectivelyVisible);
        var action = Named<Button>(window, "Agree");
        Assert.Contains("primary", action.Classes);
        Assert.True(action.IsFocused);

        Key(window, PhysicalKey.Enter);
        crashReports.IsChecked = true;
        Key(window, PhysicalKey.Enter);

        Assert.Equal([false, true], agreed);
        window.Close();
    });

    [Fact]
    public Task The_screen_says_what_agreeing_means_to_a_screen_reader_as_it_opens() => HeadlessSession.On(() =>
    {
        var window = ShowScreen(_ => { });

        var live = window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live"));
        Assert.Equal($"Terms of use. {_agreement}", live.Text);
        window.Close();
    });

    [Fact]
    public Task Diagnostics_switch_under_terms_not_agreed_to_asks_in_a_window_that_stays_off_on_Escape_and_starts_on_Agree() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(new ManualClock(AppClock.Start), home: fixture.Home);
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
        Named<Button>(Assert.IsType<TermsAgreementWindow>(Assert.Single(window.OwnedWindows)), "Agree").Command!.Execute(null);
        RenderedShell.Drain();

        Assert.True(crashes.IsOn);
        Assert.True(toggle.IsChecked);
        window.Close();
    });

    [Fact]
    public Task A_lock_while_the_switch_asks_closes_the_question() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(new ManualClock(AppClock.Start), home: fixture.Home);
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
    public Task The_link_opens_the_whole_terms_which_the_keyboard_scrolls_and_Escape_closes_back_to_the_link_with_nothing_agreed() => HeadlessSession.On(() =>
    {
        var agreed = 0;
        var window = ShowScreen(_ => agreed++);
        var link = Named<Button>(window, "OpenTerms");
        link.Focus();
        RenderedShell.Drain();

        Key(window, PhysicalKey.Enter);
        RenderedShell.Drain();

        var terms = Assert.IsType<TermsWindow>(Assert.Single(window.OwnedWindows));
        var text = Named<ScrollViewer>(terms, "TermsText");
        Assert.True(text.IsFocused);
        var shown = Texts(terms).ToList();
        Assert.Contains(TermsOfUse.Carried.Title, shown);
        Assert.Contains(TermsOfUse.Carried.Status, shown);
        Assert.All(TermsOfUse.Carried.Sections, section => Assert.Contains(section.Heading, shown));

        Key(terms, PhysicalKey.PageDown);
        Assert.True(text.Offset.Y > 0);

        terms.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Empty(window.OwnedWindows);
        Assert.True(link.IsFocused);
        Assert.Equal(0, agreed);
        window.Close();
    });

    [Fact]
    public Task A_screen_replaced_while_the_terms_are_open_closes_them() => HeadlessSession.On(() =>
    {
        var window = ShowScreen(_ => { });

        Named<Button>(window, "OpenTerms").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        RenderedShell.Drain();
        Assert.Single(window.OwnedWindows);

        window.FindControl<ContentControl>("Root")!.Content = null;
        RenderedShell.Drain();

        Assert.Empty(window.OwnedWindows);
        window.Close();
    });

    [Fact]
    public Task A_start_at_login_opens_no_window_and_sends_nothing_until_the_screen_it_then_shows_is_agreed_to() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        File.WriteAllText(Toml(fixture.Home), "[[settings]]\nstay_in_tray = 1\n");
        var written = File.ReadAllText(Toml(fixture.Home));
        var preferences = new DesktopPreferences(fixture.Home);
        using var crashes = new CrashReporting(fixture.Home, preferences, endpoint: null);
        crashes.Start();
        using var lifetime = Lifetime();
        using var app = new App { Preferences = preferences, Crashes = crashes };
        app.Launch(lifetime, background: true);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        RenderedShell.Drain();

        Assert.DoesNotContain(lifetime.Windows, window => window.IsVisible);
        Assert.False(crashes.IsOn);
        Assert.False(crashes.Crash(new InvalidOperationException("SENTINEL-BACKGROUND")));
        Assert.False(Directory.Exists(crashes.Folder));
        Assert.Equal(written, File.ReadAllText(Toml(fixture.Home)));

        app.OpenWindow();
        RenderedShell.Drain();
        var view = Assert.IsType<FirstLaunchView>(lifetime.MainWindow!.FindControl<ContentControl>("Root")!.Content);
        Assert.False(crashes.IsOn);

        var screen = Assert.IsType<FirstLaunchViewModel>(view.DataContext);
        screen.SendCrashReports = true;
        screen.AgreeCommand.Press();
        RenderedShell.Drain();

        Assert.True(crashes.IsOn);
        Assert.IsType<UnlockView>(lifetime.MainWindow!.FindControl<ContentControl>("Root")!.Content);
        Assert.Equal((true, TermsOfUse.Carried.Version), (AppSettings.Load(Toml(fixture.Home)).SendCrashReports, AppSettings.Load(Toml(fixture.Home)).TermsAgreed));
    });

    // A no keeps it off and is not asked even under a new date, a yes keeps on, and a yes under older terms sees the screen once more before anything sends.
    [Theory]
    [InlineData(1, true, true, false)]
    [InlineData(0, true, false, false)]
    [InlineData(1, false, false, true)]
    [InlineData(0, false, false, false)]
    public void A_kept_answer_stands_and_only_a_yes_under_older_terms_is_shown_the_screen(int chose, bool sameTerms, bool sends, bool asks)
    {
        using var fixture = new TempVault();
        var terms = sameTerms ? TermsOfUse.Carried.Version : "2020-01-01";
        var written = $"[[settings]]\nsend_crash_reports = {chose}\nterms = \"{terms}\"\n";
        File.WriteAllText(Toml(fixture.Home), written);

        using var crashes = new CrashReporting(fixture.Home, new DesktopPreferences(fixture.Home), endpoint: null);
        crashes.Start();

        Assert.Equal((asks, sends), (crashes.AsksTerms, crashes.IsOn));
        Assert.Equal(written, File.ReadAllText(Toml(fixture.Home)));
    }

    [Fact]
    public void Agree_under_new_terms_keeps_sending_under_them_and_the_next_start_does_not_ask()
    {
        using var fixture = new TempVault();
        File.WriteAllText(Toml(fixture.Home), "[[settings]]\nsend_crash_reports = 1\nterms = \"2020-01-01\"\n");

        using (var crashes = new CrashReporting(fixture.Home, new DesktopPreferences(fixture.Home), endpoint: null))
        {
            crashes.Agree(send: true);
            Assert.True(crashes.IsOn);
            Assert.False(crashes.AsksTerms);
        }

        using var next = new CrashReporting(fixture.Home, new DesktopPreferences(fixture.Home), endpoint: null);
        Assert.Equal((true, false), (next.IsOn, next.AsksTerms));
    }

    [Fact]
    public void Diagnostics_shows_its_plain_switch_whatever_the_file_says_and_turning_it_off_stops_reports()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(new ManualClock(AppClock.Start), home: fixture.Home);
        var preferences = new DesktopPreferences(fixture.Home);
        using var crashes = new CrashReporting(fixture.Home, preferences, endpoint: null);
        var settings = new DiagnosticsViewModel(session, fixture.Home, crashes);
        crashes.Agree(send: true);

        Assert.True(settings.HasCrashReports);
        Assert.True(settings.SendCrashReports);

        settings.SendCrashReports = false;

        Assert.False(crashes.IsOn);
        Assert.False(crashes.AsksTerms);
        Assert.Equal(false, AppSettings.Load(Toml(fixture.Home)).SendCrashReports);
    }

    [Fact]
    public Task Share_opens_on_its_form_with_no_terms_step_and_records_nothing_of_them() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        TestAccount.SignIn(shell.Home);
        shell.Shell.ShareCommand.Press(new EntryName(string.Empty, "github"));
        RenderedShell.Drain();

        Assert.True(shell.Named<Border>("ShareDialog").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("CreateLink").IsFocused);
        Assert.True(shell.Shell.Share!.CreateCommand.CanExecute(null));
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), control => control.Name == "OpenTerms");
        Assert.Null(shell.Shell.Preferences.Current.TermsAgreed);
    });

    /// <summary>Signed out, the sheet opens on its sign-in, with the keyboard in the email, and still no terms step.</summary>
    [Fact]
    public Task Share_signed_out_opens_on_its_sign_in_with_no_terms_step() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Shell.ShareCommand.Press(new EntryName(string.Empty, "github"));
        RenderedShell.Drain();

        Assert.True(shell.Named<StackPanel>("ShareSignIn").IsEffectivelyVisible);
        Assert.True(shell.Named<TextBox>("SignInEmail").IsFocused);
        Assert.False(shell.Shell.Share!.CreateCommand.CanExecute(null));
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), control => control.Name == "OpenTerms");
        Assert.Null(shell.Shell.Preferences.Current.TermsAgreed);
    });
}
