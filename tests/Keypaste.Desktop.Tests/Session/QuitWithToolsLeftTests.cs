using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Removal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// While Uninstall keypaste… names the AI tools it can't be taken out of and says keypaste goes once the person quits, every quit they make
/// removes it, as the window's own button does, a logout or a shutdown removes nothing, and a lock keeps the list in view.
/// </summary>
/// <remarks>
/// The mutation each must fail: a quit that only quits, or installs the ready update; a logout taken for the person's quit; the shell
/// disposed at a lock with the list still in it.
/// </remarks>
[Trait("Level", "UI")]
public sealed class QuitWithToolsLeftTests
{
    [Theory]
    [InlineData("the window's button")]
    [InlineData("the menu")]
    [InlineData("the tray")]
    [InlineData("the Dock")]
    [InlineData("closing the window")]
    [InlineData("Update now")]
    public Task Every_quit_the_person_makes_removes_keypaste_and_installs_nothing(string quit) => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(staysInTray: false);
        var removal = await run.UninstallAsync();
        Assert.Empty(run.Removal.Started);

        await run.QuitAsync(quit, removal);
        await ClosingTheMainWindowTests.Until(() => run.QuitAsked);

        Assert.Single(run.Removal.Started);
        Assert.True(UninstalledMark.IsLeft(Home), "without the mark the removal would find keypaste opened again");
        Assert.Empty(run.Updater.Finished);
    });

    [Fact]
    public Task A_logout_removes_nothing() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(quitByPerson: false);
        await run.UninstallAsync();

        run.Lifetime.TryShutdown();
        WindowInput.Drain();

        Assert.True(run.QuitAsked);
        Assert.Empty(run.Removal.Started);
        Assert.False(UninstalledMark.IsLeft(Home));
        Assert.Empty(run.Updater.Finished);
    });

    /// <summary>macOS's own reason for the quit, which Avalonia does not make public, is still there to read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_logout_is_told_from_the_Docks_quit(bool ending)
    {
        var asked = new ShutdownRequestedEventArgs();
        typeof(ShutdownRequestedEventArgs).GetProperty("IsOSShutdown", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(asked, ending);
        using var app = new App();

        Assert.Equal(ending, MacDock.SystemIsEnding(asked));
        Assert.Equal(OperatingSystem.IsMacOS() && !ending, app.AskedByPerson(asked));
    }

    [Fact]
    public Task A_lock_shows_the_same_list_over_the_unlock_screen_and_keypaste_goes_at_the_next_quit() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(unlocked: true);
        var removal = await run.UninstallAsync();
        var left = removal.NotRemoved;

        await run.App.Vaults!.LockAllAsync(VaultLockReason.Idle);
        await ClosingTheMainWindowTests.Until(() => run.Root is UnlockView);

        Assert.Same(removal, run.InView);
        Assert.Equal((RemovalStage.ToolsLeft, true), (removal.Stage, removal.IsOpen));
        Assert.Same(left, removal.NotRemoved);
        Assert.Empty(run.Removal.Started);
        Assert.False(UninstalledMark.IsLeft(Home));
        var button = run.Main.GetVisualDescendants().OfType<Button>().Single(found => found.Name == "QuitAfterRemoval");
        Assert.True(button.IsEffectivelyVisible);
        var focused = run.Main.FocusManager?.GetFocusedElement() as Control;
        Assert.True(focused?.GetVisualAncestors().OfType<Control>().Any(around => around.Name == "RemovalDialog") == true, $"the keyboard is in {focused?.Name ?? "nothing"}, behind the list");

        await run.QuitAsync("the menu", removal);
        await ClosingTheMainWindowTests.Until(() => run.QuitAsked);

        Assert.Single(run.Removal.Started);
    });

    /// <summary>A lock while keypaste is being removed shows what comes of it on the unlock screen.</summary>
    [Fact]
    public Task A_lock_in_the_middle_of_removing_still_says_what_is_left() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(unlocked: true);
        using var hold = new ManualResetEventSlim();
        run.Tools.Runner.HoldChanges = hold;
        run.Tools.Runner.DoesNotStart = null;
        run.Tools.Runner.Refuses = "claude mcp remove";
        var removal = await run.AskAsync();
        var removing = removal.RemoveCommand.ExecuteAsync(null);

        await run.App.Vaults!.LockAllAsync(VaultLockReason.Idle);
        await ClosingTheMainWindowTests.Until(() => run.Root is UnlockView);
        Assert.Same(removal, run.InView);
        Assert.True(removal.IsRemoving);

        hold.Set();
        await removing;
        WindowInput.Drain();

        Assert.Equal(RemovalStage.ToolsLeft, removal.Stage);
        Assert.Equal("Claude Code", removal.NotRemoved[0].Text);
    });

    [Fact]
    public Task A_lock_that_leaves_another_vault_open_keeps_the_list_over_the_window() => HeadlessSession.On(async () =>
    {
        using var other = new TempVault();
        using var run = await Running.StartAsync(unlocked: true);
        var vaults = run.App.Vaults!;
        var first = vaults.InView;
        var second = vaults.Add(other.Path_);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, second.Session.TryUnlock(other.Path_, master.Value));
        }

        var removal = await run.UninstallAsync();
        var before = run.Root;

        vaults.LockAlone(first);
        await ClosingTheMainWindowTests.Until(() => !ReferenceEquals(before, run.Root));

        Assert.IsType<ShellView>(run.Root);
        Assert.Same(removal, run.InView);
        Assert.Equal(RemovalStage.ToolsLeft, removal.Stage);
    });

    /// <summary>The tray's Quit with the window closed brings it back to say keypaste could not be removed, and keypaste stays open.</summary>
    [Fact]
    public Task A_removal_that_cannot_start_from_the_tray_says_so_in_the_window() => HeadlessSession.On(async () =>
    {
        using var run = await Running.StartAsync(fails: true);
        var removal = await run.UninstallAsync();
        run.App.CloseToTray();
        Assert.Same(removal, run.InView);
        Assert.False(run.Main.IsVisible);

        await run.QuitAsync("the tray", removal);

        Assert.Equal(RemovalStage.Unfinished, removal.Stage);
        Assert.True(run.Main.IsVisible);
        Assert.False(run.QuitAsked);
        Assert.False(UninstalledMark.IsLeft(Home));
    });

    private static string Home => KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));

    /// <summary>The app with a ready update, holding keypaste in a Claude Code that doesn't start.</summary>
    private sealed class Running : IDisposable
    {
        private readonly TempVault _vault = new();
        private readonly TempHome _computer = new();

        private Running(bool quitByPerson, bool fails, bool staysInTray)
        {
            UninstalledMark.Clear(Home);
            Tools = new FakeTools(_computer.Path).ClaudeCode(connected: true);
            Tools.Runner.DoesNotStart = "claude";
            Removal = new RecordedRemoval { Fails = fails ? new System.ComponentModel.Win32Exception(2) : null };
            var preferences = ClosingTheMainWindowTests.Tray(_vault, staysInTray);
            preferences.Update(settings => settings with { InstallUpdatesAutomatically = true });
            preferences.KeepUpdateRecords(new Core.Settings.FoundRelease("1.0.1", Clock.GetUtcNow() - TimeSpan.FromHours(49)), null);
            Lifetime = new ClassicDesktopStyleApplicationLifetime();
            ClosingTheMainWindowTests.Attach(Lifetime);
            App = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = preferences,
                QuickUnlockKeys = () => null,
                Clock = Clock,
                UpdaterFor = (_, _) => Updater,
                RemovalFor = () => new ComputerRemoval(Tools.Machine, Tools.Runner) { Login = new RecordingLoginItem() },
                AppRemovalFor = _ => Removal.App(),
                AskedByPerson = _ => quitByPerson,
            };
            App.Launch(Lifetime);
            Lifetime.ShutdownRequested += (_, e) =>
            {
                QuitAsked = !e.Cancel || App.Vaults is null;
                e.Cancel = true;
            };
        }

        internal ManualClock Clock { get; } = new(AppClock.Start);

        internal QuitIntoUpdateTests.ReadyUpdater Updater { get; } = new();

        internal FakeTools Tools { get; }

        internal RecordedRemoval Removal { get; }

        internal ClassicDesktopStyleApplicationLifetime Lifetime { get; }

        internal App App { get; }

        /// <summary>Whether the app went as far as quitting, rather than putting the quit off.</summary>
        internal bool QuitAsked { get; private set; }

        internal Window Main => Lifetime.MainWindow!;

        internal object? Root => Main.FindControl<ContentControl>("Root")!.Content;

        internal ComputerRemovalViewModel? InView => (Root as Control)?.DataContext switch
        {
            ShellViewModel shell => shell.Removal,
            UnlockViewModel unlock => unlock.Removal,
            _ => null,
        };

        internal static async Task<Running> StartAsync(bool unlocked = false, bool quitByPerson = true, bool fails = false, bool staysInTray = true)
        {
            var run = new Running(quitByPerson, fails, staysInTray);
            run.Main.Show();
            run.Clock.Advance(AppUpdates.FirstCheck);
            await ClosingTheMainWindowTests.Until(() => run.App.Updates!.IsReady);
            Assert.True(run.App.Updates!.MayInstallAtQuit);

            if (unlocked)
            {
                var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(run.Root).DataContext);
                Assert.True(unlock.Offer(run._vault.Path_));

                foreach (var c in TempVault.Password)
                {
                    unlock.Type(c);
                }

                await unlock.UnlockAsync();
                await ClosingTheMainWindowTests.Until(() => run.Root is ShellView);
            }

            return run;
        }

        /// <summary>Asks for Help › Uninstall keypaste… and waits for its list.</summary>
        internal async Task<ComputerRemovalViewModel> AskAsync()
        {
            App.Menus!.All.Single(command => command.Header == Resources.Strings.UninstallKeypasteEllipsis).Run();
            var removal = Assert.IsType<ComputerRemovalViewModel>(InView);
            await ClosingTheMainWindowTests.Until(() => removal.IsConfirming);
            return removal;
        }

        /// <summary>Uninstalls as far as the list of what is left in Claude Code.</summary>
        internal async Task<ComputerRemovalViewModel> UninstallAsync()
        {
            var removal = await AskAsync();
            await removal.RemoveCommand.ExecuteAsync(null);
            WindowInput.Drain();
            Assert.Equal(RemovalStage.ToolsLeft, removal.Stage);
            return removal;
        }

        internal async Task QuitAsync(string quit, ComputerRemovalViewModel removal)
        {
            switch (quit)
            {
                case "the window's button":
                    removal.QuitCommand.Press();
                    break;
                case "the menu":
                    App.Menus!.All.Single(command => command.Header == Resources.Strings.QuitKeypaste).Run();
                    break;
                case "the tray":
                    App.Tray!.Menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == AppTray.QuitHeader).Command!.Press();
                    break;
                case "the Dock":
                    Lifetime.TryShutdown();
                    break;
                case "closing the window":
                    Main.Close();
                    break;
                default:
                    await App.Updates!.UpdateCommand.ExecuteAsync(null);
                    break;
            }

            WindowInput.Drain();
        }

        public void Dispose()
        {
            App.Dispose();
            Lifetime.Dispose();
            _computer.Dispose();
            _vault.Dispose();
            UninstalledMark.Clear(Home);
        }
    }
}
