using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Login;
using Keypaste.Core.Online;
using Keypaste.Core.Removal;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Core.Updates;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app installs a ready update at the person's own quit once <see cref="AppUpdates.MayInstallAtQuit"/> allows it, never
/// at a quit the system asks for, such as a logout, and Update now finishes the update and quits (T-67).
/// </summary>
/// <remarks>
/// The mutation each must fail: the install called on any shutdown request, or on none; Update now quitting without
/// finishing; a quit after Check for updates automatically was turned off installing; the quit that finishes an
/// uninstall installing, or marking every later session's quit too. The app runs on the unlock screen,
/// with no shell, so the test can cancel its shutdown as ClosingTheMainWindowTests does.
/// </remarks>
[Trait("Level", "UI")]
public sealed class QuitIntoUpdateTests
{
    [Fact]
    public Task The_persons_own_quit_installs_a_ready_update_and_stays_closed() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync();

        run.App.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
        WindowInput.Drain();

        Assert.Equal([(Environment.ProcessId, false)], run.Updater.Finished);
        Assert.True(run.QuitAsked);
    });

    [Fact]
    public Task A_quit_the_system_asks_for_installs_nothing() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync();

        run.Lifetime.TryShutdown();
        WindowInput.Drain();

        Assert.True(run.QuitAsked);
        Assert.Empty(run.Updater.Finished);
    });

    [Fact]
    public Task Update_now_finishes_the_update_and_quits_opening_the_new_version() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync();

        await run.App.Updates!.UpdateCommand.ExecuteAsync(null);
        WindowInput.Drain();

        Assert.Equal([(Environment.ProcessId, true)], run.Updater.Finished);
        Assert.True(run.QuitAsked);
    });

    [Fact]
    public Task A_quit_after_check_for_updates_was_turned_off_installs_nothing() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync();

        run.Preferences.Update(settings => settings with { CheckForUpdates = false });
        run.App.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
        WindowInput.Drain();

        Assert.True(run.QuitAsked);
        Assert.Empty(run.Updater.Finished);
    });

    /// <summary>
    /// Finishing Help › Uninstall keypaste… quits without installing the ready update, which would put back the copy the person
    /// is removing; the next session's own quit installs it again, so the removal's quit marks only its own session.
    /// </summary>
    [Fact]
    public Task Finishing_uninstall_quits_without_installing_and_the_next_sessions_quit_still_installs() => HeadlessSession.On(async () =>
    {
        var login = new RecordingLoginItem();
        using (var run = await Running.StartAsync(login))
        {
            await run.UninstallAsync();

            Assert.Equal(1, login.Disables);
            Assert.True(run.QuitAsked);
            Assert.Empty(run.Updater.Finished);
        }

        using var next = await Running.StartAsync();
        next.App.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
        WindowInput.Drain();

        Assert.Equal([(Environment.ProcessId, false)], next.Updater.Finished);
    });

    /// <summary>
    /// Uninstalling where keypaste can remove the app starts that removal once, waiting for this process, and quits without installing
    /// the ready update; where nothing was given to remove the app, as in every other test, it only quits.
    /// </summary>
    [Fact]
    public Task Finishing_uninstall_starts_the_apps_own_removal_for_this_process_and_quits() => HeadlessSession.On(async () =>
    {
        var removal = new RecordedRemoval();
        using var run = await Running.StartAsync(new RecordingLoginItem(), removal);

        var asked = await run.UninstallAsync();

        Assert.Equal((Resources.Strings.TheApp, Resources.Strings.RemovalRemoved), (asked.Rows[0].Text, asked.Rows[0].Value));
        var started = Assert.Single(removal.Started);
        Assert.Equal(Environment.ProcessId.ToString(CultureInfo.InvariantCulture), started[4]);
        Assert.Equal(KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable)), started[5]);
        Assert.True(run.QuitAsked);
        Assert.Empty(run.Updater.Finished);
    });

    /// <summary>What a readied update left in keypaste's folder goes only with what the removal names there, never the updater's whole folder.</summary>
    [Fact]
    public Task Uninstalling_never_empties_the_updaters_folder_itself() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(new RecordingLoginItem(), new RecordedRemoval());
        var before = run.Updater.Cleared;

        await run.UninstallAsync();

        Assert.True(run.QuitAsked);
        Assert.Equal(before, run.Updater.Cleared);
    });

    /// <summary>The sign-in ends once the removal has started, so one that can't start leaves the person signed in.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_sign_in_ends_only_once_the_removal_has_started(bool fails) => HeadlessSession.On(async () =>
    {
        var home = KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
        using var server = new FakeShareServer();
        var removal = new RecordedRemoval { Fails = fails ? new System.ComponentModel.Win32Exception(2) : null };
        using var run = await Running.StartAsync(new RecordingLoginItem(), removal, server: server);
        TestAccount.SignIn(home);
        var startedFirst = false;
        server.OnRequest = _ => startedFirst = removal.Started.Count == 1;

        await run.UninstallAsync();
        await ClosingTheMainWindowTests.Until(() => fails || run.QuitAsked);

        Assert.Equal((!fails, !fails), (startedFirst, run.QuitAsked));
        Assert.Equal(fails, File.Exists(KeypasteHome.AccountPath(home)));
        Assert.Equal(!fails, UninstalledMark.IsLeft(home));
        new AccountStore(home).Forget();
    });

    [Fact]
    public Task A_removal_the_system_could_not_start_keeps_the_app_open_and_says_what_is_left() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(new RecordingLoginItem(), new RecordedRemoval { Fails = new System.ComponentModel.Win32Exception(2) });

        var asked = await run.UninstallAsync();

        Assert.True(asked.IsUnfinished);
        Assert.Equal((Resources.Strings.TheApp, Resources.Strings.YouDeleteIt), (asked.NotRemoved[0].Text, asked.NotRemoved[0].Value));
        Assert.False(run.QuitAsked);
    });

    [Fact]
    public Task The_app_started_again_after_its_removal_failed_says_so_over_the_unlock_screen() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(removal: new RecordedRemoval(), notRemoved: true);

        Assert.True(run.Unlock.Removal is { IsUnfinished: true, NotRemoved: [{ Text: "The app" }, ..] });
    });

    /// <summary>
    /// The ready notice sits at the window's foot with an × named Dismiss that the keyboard reaches; it hides the notice until
    /// the next start without dropping the update, and the next start shows it again.
    /// </summary>
    [Fact]
    public Task The_ready_notice_at_the_foot_has_a_keyboard_reachable_dismiss_that_hides_it_until_the_next_start() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync();
        var main = run.Lifetime.MainWindow!;
        WindowInput.Drain();
        var host = main.FindControl<UpdateNoticeView>("UpdateNoticeHost")!;
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Bottom, host.VerticalAlignment);
        var notice = host.FindControl<Border>("UpdateNotice")!;
        Assert.True(notice.IsEffectivelyVisible);
        var dismiss = host.FindControl<Button>("UpdateNoticeDismiss")!;
        Assert.Equal(Resources.Strings.Dismiss, AutomationProperties.GetName(dismiss));
        Assert.Equal(Resources.Strings.Dismiss, ToolTip.GetTip(dismiss));
        Assert.True(dismiss.Focusable && dismiss.IsTabStop && dismiss.IsEffectivelyEnabled);

        dismiss.Focus(NavigationMethod.Tab);
        main.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        main.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WindowInput.Drain();

        Assert.False(notice.IsEffectivelyVisible);
        Assert.True(run.App.Updates!.IsReady);
        using var restarted = new AppUpdates(run.Updater, run.Preferences, run.Clock, action => action());
        restarted.Start();
        run.Clock.Advance(AppUpdates.FirstCheck);
        await ClosingTheMainWindowTests.Until(() => restarted.IsReady);
        Assert.True(restarted.ShowsNotice);
    });

    /// <summary>The app on its unlock screen with 1.0.1 ready, found 49 hours ago and offered by a check just now.</summary>
    private sealed class Running : IDisposable
    {
        private readonly TempHome _home = new();

        private Running(ILoginItem? login, RecordedRemoval? removal, bool notRemoved, FakeShareServer? server)
        {
            var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? _home.Path : null, McpClientMachine.CurrentPlatform);
            Preferences = new DesktopPreferences(_home.Path);
            Preferences.Update(settings => settings with { InstallUpdatesAutomatically = true });
            Preferences.KeepUpdateRecords(new FoundRelease("1.0.1", Clock.GetUtcNow() - TimeSpan.FromHours(49)), null);
            Lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(Lifetime);
            App = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = Preferences,
                Clock = Clock,
                UpdaterFor = (_, _) => Updater,
                RemovalFor = () => new ComputerRemoval(machine, new NothingRuns()) { Login = login },
                AppRemovalFor = removal is null ? null : _ => removal.App(),
                NotRemoved = notRemoved,
                ShareTransport = server,
            };
            App.Launch(Lifetime);
            Lifetime.ShutdownRequested += (_, e) =>
            {
                QuitAsked = true;
                e.Cancel = true;
            };
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal ReadyUpdater Updater { get; } = new();

        internal DesktopPreferences Preferences { get; }

        internal ClassicDesktopStyleApplicationLifetime Lifetime { get; }

        internal App App { get; }

        internal bool QuitAsked { get; private set; }

        internal UnlockViewModel Unlock => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Lifetime.MainWindow!.FindControl<ContentControl>("Root")!.Content).DataContext);

        /// <summary>Asks for Help › Uninstall keypaste… and agrees.</summary>
        internal async Task<ComputerRemovalViewModel> UninstallAsync()
        {
            App.Menus!.All.Single(command => command.Header == Resources.Strings.UninstallKeypasteEllipsis).Run();
            var removal = Assert.IsType<ComputerRemovalViewModel>(Unlock.Removal);
            await ClosingTheMainWindowTests.Until(() => removal.IsConfirming);
            await removal.RemoveCommand.ExecuteAsync(null);
            WindowInput.Drain();
            return removal;
        }

        /// <summary>Starts it; Uninstall keypaste… finds only <paramref name="login"/>, Open at login's entry, when one is given.</summary>
        internal static async Task<Running> StartAsync(ILoginItem? login = null, RecordedRemoval? removal = null, bool notRemoved = false, FakeShareServer? server = null)
        {
            var run = new Running(login, removal, notRemoved, server);
            run.Lifetime.MainWindow!.Show();
            run.Clock.Advance(AppUpdates.FirstCheck);
            await ClosingTheMainWindowTests.Until(() => run.App.Updates!.IsReady);
            Assert.True(run.App.Updates!.MayInstallAtQuit);
            return run;
        }

        public void Dispose()
        {
            App.Dispose();
            Lifetime.Dispose();
            _home.Dispose();
        }
    }

    /// <summary>An updater whose feed offers 1.0.1 to 1.0.0 and whose package passes every check, recording each finish.</summary>
    internal sealed class ReadyUpdater : IAppUpdater
    {
        internal List<(int ProcessId, bool Reopen)> Finished { get; } = [];

        public SemanticVersion Running => Parse("1.0.0");

        public Task<UpdateCheck> CheckAsync(CancellationToken ct)
        {
            var feed = new UpdateFeed(Parse("1.0.1"), null);
            return Task.FromResult(new UpdateCheck(true, feed, feed));
        }

        public Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct) =>
            Task.FromResult(UpdateInstall.Ready((id, reopen) => Finished.Add((id, reopen))));

        internal int Cleared { get; private set; }

        public void ClearStaging() => Cleared++;

        public void Dispose()
        {
        }

        private static SemanticVersion Parse(string text) => SemanticVersion.TryParse(text, out var version) ? version : throw new ArgumentException(text, nameof(text));
    }
}
