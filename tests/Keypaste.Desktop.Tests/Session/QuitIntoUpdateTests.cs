using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core.Clients;
using Keypaste.Core.Login;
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

        run.Preferences.Update(run.Preferences.Current with { CheckForUpdates = false });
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
            run.App.Menus!.All.Single(command => command.Header == Resources.Strings.UninstallKeypasteEllipsis).Run();
            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(run.Lifetime.MainWindow!.FindControl<ContentControl>("Root")!.Content).DataContext);
            var removal = Assert.IsType<ComputerRemovalViewModel>(unlock.Removal);
            await ClosingTheMainWindowTests.Until(() => removal.IsConfirming);

            await removal.RemoveCommand.ExecuteAsync(null);
            WindowInput.Drain();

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

        private Running(ILoginItem? login)
        {
            var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? _home.Path : null, McpClientMachine.CurrentPlatform);
            Preferences = new DesktopPreferences(_home.Path);
            Preferences.Update(Preferences.Current with { InstallUpdatesAutomatically = true });
            Preferences.KeepUpdateRecords(new FoundRelease("1.0.1", Clock.GetUtcNow() - TimeSpan.FromHours(49)), null);
            Lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(Lifetime);
            App = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = Preferences,
                Clock = Clock,
                UpdaterFor = _ => Updater,
                RemovalFor = () => new ComputerRemoval(machine, new NothingRuns()) { Login = login },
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

        /// <summary>Starts it; Uninstall keypaste… finds only <paramref name="login"/>, Open at login's entry, when one is given.</summary>
        internal static async Task<Running> StartAsync(ILoginItem? login = null)
        {
            var run = new Running(login);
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

        public void ClearStaging()
        {
        }

        public void Dispose()
        {
        }

        private static SemanticVersion Parse(string text) => SemanticVersion.TryParse(text, out var version) ? version : throw new ArgumentException(text, nameof(text));
    }
}
