using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Settings;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Lock on sleep and Lock when the screen locks (THREATS T-23), over the app launch composes, since a saved setting that reaches no
/// behaviour reads correctly in the file: every vault locks, and what every other lock takes back goes too.
/// </summary>
[Trait("Level", "UI")]
[Collection(nameof(RevealTimeChanged))]
public sealed class AwayLockTests
{
    [Theory]
    [InlineData("sleep", nameof(VaultLockReason.Slept))]
    [InlineData("screen", nameof(VaultLockReason.ScreenLocked))]
    public Task Each_locks_every_vault_with_nothing_chosen_and_takes_the_copied_value_back(string signal, string reason) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var running = await Running.UnlockedAsync(fixture);
        var second = running.AddUnlocked(fixture);

        await running.Shell.Clipboard.CopyAsync("SENTINEL-AWAY", "Password");
        Assert.Equal("SENTINEL-AWAY", running.Clipboard.Content);
        System.Collections.Concurrent.ConcurrentQueue<VaultLockReason> locked = [];
        running.App.Vaults!.InView.Session.Locked += (_, why) => locked.Enqueue(why);
        second.Session.Locked += (_, why) => locked.Enqueue(why);

        running.Signal(signal);

        await Eventually.HoldsAsync(() => running.Root is UnlockView && running.Clipboard.Content is null, TimeSpan.FromSeconds(10), "the lock left the shell or the copied value");
        Assert.False(running.App.Vaults.InView.Session.IsUnlocked);
        Assert.False(second.Session.IsUnlocked);
        Assert.Equal([Enum.Parse<VaultLockReason>(reason), Enum.Parse<VaultLockReason>(reason)], locked);
    });

    /// <summary>
    /// The computer may sleep only once nothing of the vaults is left: judged at that moment, since what is still queued then is
    /// what someone finds on waking. A counted copy leaves a use to save, and the key goes only once that save is done.
    /// </summary>
    [Fact]
    public Task The_computer_sleeps_only_once_the_copy_the_key_and_the_vault_on_screen_are_gone() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var running = await Running.UnlockedAsync(fixture);
        var vault = running.App.Vaults!.InView.Session.Unlocked!;
        await running.Shell.Clipboard.CopyAsync("SENTINEL-AWAY", "Password");
        Assert.True(running.App.Vaults.InView.Session.CountUse(new EntryName(string.Empty, "example")));
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        vault.WhileWriting = _ =>
        {
            writing.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        };
        (bool Shell, string? Copied, bool Key)? asleep = null;

        // Ahead of anything still queued for the window, which would hide that it was.
        var sleeping = running.System.SleepAsync(() => Dispatcher.UIThread.Invoke(
            () => asleep = (running.Root is ShellView, running.Clipboard.Content, HoldsKey(vault)), DispatcherPriority.Send));
        await Eventually.HoldsAsync(() => writing.IsSet, TimeSpan.FromSeconds(10), "the lock never saved the use");
        var early = asleep;
        release.Set();
        await sleeping;

        Assert.Null(early);
        Assert.Equal((false, null, false), asleep);
    });

    /// <summary>
    /// One vault still saving, or waiting for another's save, locks at once like the others and holds up the computer no longer than the
    /// system's limit; that save, which ends inside the lock's own wait, reaches the file.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_slow_save_holds_up_no_lock_and_reaches_the_file_after_its_vault_locks(bool waits) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var running = await Running.UnlockedAsync(fixture);
        var second = running.AddUnlocked(fixture);
        var third = running.AddUnlocked(fixture);
        var slow = running.App.Vaults!.InView.Session;
        await running.Shell.Clipboard.CopyAsync("SENTINEL-AWAY", "Password");
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var writes = waits ? second.Session : slow;
        writes.Unlocked!.WhileWriting = _ =>
        {
            writing.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        };

        if (waits)
        {
            _ = writes.WriteAsync(vault => { vault.AddEntry(new VaultEntry { Title = "first", Password = "x" }); return true; }, added => added);
            await Eventually.HoldsAsync(() => writing.IsSet, TimeSpan.FromSeconds(10), "the other vault's save never started");
        }

        var begun = false;
        var saving = slow.WriteAsync(vault => { vault.AddEntry(new VaultEntry { Title = "slow", Password = "x" }); Volatile.Write(ref begun, true); return true; }, added => added);
        await Eventually.HoldsAsync(() => writing.IsSet && Volatile.Read(ref begun), TimeSpan.FromSeconds(10), "the save never started");
        (bool Slow, bool Second, bool Third, string? Copied)? asleep = null;

        var sleeping = running.System.SleepAsync(() => asleep = (slow.IsUnlocked, second.Session.IsUnlocked, third.Session.IsUnlocked, running.Clipboard.Content));
        await Eventually.HoldsAsync(() => !slow.IsUnlocked && !second.Session.IsUnlocked && !third.Session.IsUnlocked && running.Clipboard.Content is null, TimeSpan.FromSeconds(5), "the slow save held up a vault's lock or the copied value");
        Assert.Null(asleep);

        running.System.Clock.Advance(running.System.Limit);
        await sleeping;
        Assert.Equal((false, false, false, null), asleep);

        release.Set();
        Assert.Equal(WriteOutcome.Saved, (await saving).Outcome);
        await Eventually.HoldsAsync(() => running.Root is UnlockView, TimeSpan.FromSeconds(10), "the window never showed the lock");
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, slow.TryUnlock(fixture.Path_, master.Value));
        Assert.NotNull(slow.Unlocked!.Find("slow"));
    });

    /// <summary>
    /// A password unlock whose Touch ID question is still open when the computer sleeps: the sleep ends the unlock, and the
    /// answer opens nothing. The screen was already there from the lock before, so the lock under the question replaces nothing.
    /// </summary>
    [Fact]
    public Task An_answer_given_after_the_computer_slept_leaves_the_unlock_screen_up() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var touchId = new FakeQuickUnlockKeys("Touch ID");
        using var running = await Running.UnlockedAsync(fixture, touchId);
        var session = running.App.Vaults!.InView.Session;
        await running.App.Vaults.LockAllAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => running.Root is UnlockView, TimeSpan.FromSeconds(10), "the lock never reached the window");
        var screen = running.Root;
        var form = running.Form;
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        touchId.WhileAsking = () =>
        {
            asked.Set();
            answer.Wait(TimeSpan.FromSeconds(20));
        };

        var unlocking = running.UnlockAsync(fixture);
        await Eventually.HoldsAsync(() => asked.IsSet, TimeSpan.FromSeconds(10), "Touch ID never asked");
        Assert.False(session.IsUnlocked);
        await running.System.SleepAsync();
        Assert.False(session.IsUnlocked);
        answer.Set();
        await unlocking;
        WindowInput.Drain();

        Assert.Same(screen, running.Root);
        Assert.Equal((0, string.Empty, true), (form.MaskedLength, form.Message, form.Resumable));

        touchId.WhileAsking = null;
        await running.UnlockAsync(fixture);
        await Eventually.HoldsAsync(() => running.Root is ShellView, TimeSpan.FromSeconds(10), "the vault never opened again");
    });

    private static bool HoldsKey(Vault vault)
    {
        try
        {
            _ = vault.ReadUses();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    [Theory]
    [InlineData("sleep")]
    [InlineData("screen")]
    public Task Turning_one_off_in_Settings_leaves_the_vault_open_at_once_and_the_other_on(string signal) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var running = await Running.UnlockedAsync(fixture);
        running.Shell.Current = Destinations.Of(DestinationKind.Settings);
        var settings = Assert.IsType<SettingsViewModel>(running.Shell.Content);
        Assert.True(settings.LockOnSleep && settings.LockWithScreen);

        if (signal == "sleep")
        {
            settings.LockOnSleep = false;
        }
        else
        {
            settings.LockWithScreen = false;
        }

        running.Signal(signal);
        Assert.True(running.App.Vaults!.InView.Session.IsUnlocked, "a lock turned off still locked");

        var saved = AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home));
        Assert.Equal((signal != "sleep", signal != "screen"), (saved.LockOnSleep, saved.LockWithScreen));

        running.Signal(signal == "sleep" ? "screen" : "sleep");
        await Eventually.HoldsAsync(() => !running.App.Vaults.InView.Session.IsUnlocked, TimeSpan.FromSeconds(10), "the lock left on did not lock");
    });

    /// <summary>
    /// A file from a keypaste that locked as its window was minimized opens at the locks that took its place, both on: a minimize locks
    /// nothing, and the computer's sleep does.
    /// </summary>
    [Fact]
    public Task Minimizing_locks_nothing_and_sleep_does_where_an_earlier_keypaste_locked_on_minimize() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        File.WriteAllText(KeypasteHome.SettingsPath(fixture.Home), "[[settings]]\nidle_timeout_seconds = 900\nlock_when_minimized = 1\n");
        using var running = await Running.UnlockedAsync(fixture);

        running.Main.WindowState = WindowState.Minimized;
        WindowInput.Drain();
        Assert.True(running.App.Vaults!.InView.Session.IsUnlocked);

        await running.System.SleepAsync();
        Assert.False(running.App.Vaults.InView.Session.IsUnlocked);
    });

    /// <summary>The unlock screen can hold a checked backup's password one click from an open vault, so that goes as the vaults would.</summary>
    [Fact]
    public Task With_every_vault_locked_it_drops_a_restore_waiting_on_the_unlock_screen() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var running = await Running.UnlockedAsync(fixture);

        // A save through the app, which keeps the copy a restore offers.
        var write = running.App.Vaults!.InView.Session.Write(vault => { vault.AddEntry(new VaultEntry { Title = "added", Password = "x" }); return true; }, added => added);
        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        await running.App.Vaults.LockAllAsync(VaultLockReason.Manual);
        await Eventually.HoldsAsync(() => running.Root is UnlockView, TimeSpan.FromSeconds(10), "the lock never reached the window");
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(running.Root).DataContext);
        Assert.True(unlock.Offer(fixture.Path_));
        unlock.StartRestoreCommand.Press();
        foreach (var c in TempVault.Password)
        {
            unlock.Restore!.Type(c);
        }

        Assert.NotEqual(0, unlock.Restore!.MaskedLength);

        running.Signal("sleep");

        Assert.Equal(0, unlock.Restore!.MaskedLength);
    });

    /// <summary>Hide a revealed value after reaches the places that show one from launch, and again at each change in Settings.</summary>
    [Fact]
    public Task The_time_a_revealed_value_stays_follows_Settings_from_launch() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        AppSettings.Save(KeypasteHome.SettingsPath(fixture.Home), AppSettings.Default with { HideRevealedSeconds = 30 });
        var before = Mask.HideRevealedAfter;

        try
        {
            using var running = await Running.UnlockedAsync(fixture);
            Assert.Equal(TimeSpan.FromSeconds(30), Mask.HideRevealedAfter);

            running.Shell.Current = Destinations.Of(DestinationKind.Settings);
            var settings = Assert.IsType<SettingsViewModel>(running.Shell.Content);
            settings.HideRevealed = settings.HideRevealedChoices.Single(choice => choice.Seconds == 15);
            Assert.Equal(TimeSpan.FromSeconds(15), Mask.HideRevealedAfter);
        }
        finally
        {
            Mask.HideRevealedAfter = before;
        }
    });

    [Fact]
    public Task Quitting_stops_listening() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var running = await Running.UnlockedAsync(fixture);
        Assert.True(running.System.Started);

        running.Dispose();

        Assert.True(running.System.Disposed);
    });

    /// <summary>A protective switch where the system never says so would promise a lock that never comes, so it is left out.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public Task Each_switch_shows_only_where_the_system_says_so(bool sleep, bool screen) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var away = new FakeSystemAway { TellsSleep = sleep, TellsScreenLock = screen };
        using var settings = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home)) { Away = away, Section = SettingsSectionChoice.LockingAndPrivacy };
        var window = new Window { Content = new SettingsView { DataContext = settings } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var shown = window.GetVisualDescendants().OfType<ToggleSwitch>().Where(toggle => toggle.IsEffectivelyVisible).Select(toggle => toggle.Name).ToList();

        Assert.Equal(sleep, shown.Contains("LockOnSleep"));
        Assert.Equal(screen, shown.Contains("LockWithScreen"));
        window.Close();
    });

    /// <summary>The app composed by launch over one vault, unlocked on its own screen, with a computer a test puts to sleep.</summary>
    private sealed class Running : IDisposable
    {
        private readonly ClassicDesktopStyleApplicationLifetime _lifetime = new();

        private Running(TempVault fixture, IQuickUnlockKeys? quickUnlock)
        {
            ClosingTheMainWindowTests.Attach(_lifetime);
            App = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = new DesktopPreferences(fixture.Home),
                Clipboards = _ => Clipboard,
                QuickUnlockKeys = () => quickUnlock,
                AwayFor = () => System,
            };
            App.Launch(_lifetime);
            _lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        }

        internal App App { get; }

        internal FakeSystemAway System { get; } = new();

        internal FakeClipboard Clipboard { get; } = new();

        internal Window Main => _lifetime.MainWindow!;

        internal object? Root => _lifetime.MainWindow!.FindControl<ContentControl>("Root")!.Content;

        internal ShellViewModel Shell => Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(Root).DataContext);

        internal UnlockViewModel Form => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root).DataContext);

        /// <summary>Unlocks the vault with its password on the unlock screen.</summary>
        internal Task UnlockAsync(TempVault fixture)
        {
            var form = Form;
            Assert.True(form.Offer(fixture.Path_));

            foreach (var c in TempVault.Password)
            {
                form.Type(c);
            }

            return form.UnlockAsync();
        }

        internal static async Task<Running> UnlockedAsync(TempVault fixture, IQuickUnlockKeys? quickUnlock = null)
        {
            var running = new Running(fixture, quickUnlock);

            if (quickUnlock is not null)
            {
                running.App.Vaults!.InView.Session.TurnedOnEarlier(fixture.Path_);
            }

            running._lifetime.MainWindow!.Show();
            await running.UnlockAsync(fixture);
            await Eventually.HoldsAsync(() => running.Root is ShellView, TimeSpan.FromSeconds(10), "the vault never opened");
            return running;
        }

        /// <summary>Another vault made in the same home, open beside the first.</summary>
        internal OpenVault AddUnlocked(TempVault fixture)
        {
            var path = Path.Combine(fixture.Home, Guid.NewGuid().ToString("N") + ".kdbx");
            using (var made = ClaimedVault.Create(path, TempVault.Password))
            {
                made.Save();
            }

            var place = App.Vaults!.Add(path);
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, place.Session.TryUnlock(path, master.Value));
            return place;
        }

        internal void Signal(string signal)
        {
            if (signal == "sleep")
            {
                _ = System.SleepAsync();
            }
            else
            {
                System.LockScreen();
            }
        }

        public void Dispose()
        {
            App.Dispose();
            _lifetime.Dispose();
        }
    }
}

/// <summary>Tests that change how long a revealed value stays, which the whole process shares, so they run with no other.</summary>
[CollectionDefinition(nameof(RevealTimeChanged), DisableParallelization = true)]
public sealed class RevealTimeChanged;
