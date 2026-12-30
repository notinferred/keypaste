using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Generator;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The app does not end while a copied secret is still being cleared, however often it is asked to quit and even once its vault has locked.</summary>
/// <remarks>
/// The app is launched as <see cref="ClosingTheMainWindowTests"/> launches it. The lifetime is taken from it before the first request, since the
/// shutdown it ends with would end the dispatcher this assembly shares, and each request is cancelled once the app has answered it.
/// </remarks>
[Trait("Level", "UI")]
public sealed class QuitWithACopyTests
{
    private const string _secret = "SENTINEL-QUIT-WITH-A-COPY-e2705b";

    [Fact]
    public Task A_second_quit_waits_for_the_clear_the_first_began() => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        running.Clipboard.ClearFails = true;

        Assert.True(running.HoldsTheQuit());
        Assert.True(running.HoldsTheQuit());

        running.Clipboard.ClearFails = false;
        await Until(() => running.Clipboard.Content is null && !running.Main.IsVisible);
    });

    [Fact]
    public Task A_quit_from_the_unlock_screen_waits_for_a_clear_the_lock_could_not_finish() => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        running.Clipboard.ClearFails = true;
        await running.App.Authority!.Session.LockAsync(VaultLockReason.Manual);
        await Until(() => running.Root.Content is UnlockView);
        Assert.Equal(_secret, running.Clipboard.Content);

        Assert.True(running.HoldsTheQuit());

        running.Clipboard.ClearFails = false;
        await Until(() => running.Clipboard.Content is null && !running.Main.IsVisible);
    });

    [Fact]
    public Task A_quit_from_the_unlock_screen_with_nothing_left_to_clear_does_not_wait() => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        await running.App.Authority!.Session.LockAsync(VaultLockReason.Manual);
        await Until(() => running.Root.Content is UnlockView);
        Assert.Null(running.Clipboard.Content);

        Assert.False(running.HoldsTheQuit());
    });

    /// <summary>A locked app holds nothing of the vault it showed, whether or not its copy could be cleared.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_lock_lets_go_of_the_shell(bool refused) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        running.Clipboard.ClearFails = refused;
        var shell = running.Shell();
        await running.App.Authority!.Session.LockAsync(VaultLockReason.Manual);
        await Until(() => running.Root.Content is UnlockView);

        await Freed(shell);

        Assert.Equal(refused, running.Clipboard.Content is not null);
    });

    /// <summary>The generator's window outlives every shell, and holds nothing of the one it stood over.</summary>
    [Fact]
    public Task A_lock_with_the_generator_open_lets_go_of_the_shell() => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        var shell = running.ShellUnderTheGenerator();

        await running.App.Authority!.Session.LockAsync(VaultLockReason.Idle);
        await Until(() => running.Root.Content is UnlockView);

        await Freed(shell);
    });

    /// <summary>A window that is hidden or minimized isn't drawn, and still holds nothing of the vault that locks behind it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_lock_behind_a_window_out_of_sight_lets_go_of_the_shell(bool minimized) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        var shell = running.Shell();
        PutAway(running, minimized);

        await running.App.Authority!.Session.LockAsync(VaultLockReason.Idle);
        await Until(() => running.Root.Content is UnlockView);
        await Freed(shell);

        await BringBack(running, minimized);
    });

    /// <summary>The shell stays for the vault still open, and the hidden window holds none of the items of the one that locked.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task One_vault_locking_behind_a_window_out_of_sight_leaves_none_of_its_items(bool minimized) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        using var second = new TempVault();
        var other = running.App.Vaults!.Add(second.Path_);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, other.Session.TryUnlock(second.Path_, master.Value));
        }

        var item = running.FirstItemOf(other);
        Assert.Equal(Path.GetFileNameWithoutExtension(second.Path_), running.NameInGenerator(other));
        PutAway(running, minimized);

        running.App.Vaults.LockAlone(other);
        await Freed(item);
        Assert.Null(running.NameInGenerator(running.App.Vaults.InView));

        Assert.IsType<ShellView>(running.Root.Content);
    });

    /// <summary>The window can go before it has drawn the unlock screen a lock put up.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_window_put_away_right_after_a_lock_lets_go_of_the_shell(bool minimized) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        var shell = running.Shell();

        // The unlock screen is up but not drawn yet, and the window goes before it is.
        running.Root.PropertyChanged += (_, change) =>
        {
            if (change.Property == ContentControl.ContentProperty && change.NewValue is UnlockView)
            {
                Dispatcher.UIThread.Post(() => PutAway(running, minimized), DispatcherPriority.Send);
            }
        };

        await running.App.Authority!.Session.LockAsync(VaultLockReason.Manual);
        await Until(() => running.Root.Content is UnlockView);
        await Freed(shell);

        await BringBack(running, minimized);
    });

    private static void PutAway(Running running, bool minimized)
    {
        if (minimized)
        {
            Turn(running.Main, WindowState.Minimized);
        }
        else
        {
            running.Main.Hide();
        }
    }

    // A headless window keeps its new state to itself, where a real one reports it back, and Avalonia stops or starts drawing on that report.
    private static void Turn(Window window, WindowState state)
    {
        window.WindowState = state;
        typeof(Window).GetMethod("HandleWindowStateChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [state]);
    }

    // What the window draws is what a press lands on, so a press on the unlock screen's middle shows it is drawn again.
    private static async Task BringBack(Running running, bool minimized)
    {
        if (minimized)
        {
            Turn(running.Main, WindowState.Normal);
        }
        else
        {
            running.Main.Show();
        }

        await Until(() => running.Main.InputHitTest(new Point(running.Main.Bounds.Width / 2, running.Main.Bounds.Height / 2)) is Visual at && at.FindAncestorOfType<UnlockView>(true) is not null);
    }

    /// <summary>The shell's status tick can be waiting behind the unlock screen when the vault locks, and must not bring the shell back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_status_tick_after_the_lock_leaves_the_shell_gone(bool refused) => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        running.Clipboard.ClearFails = refused;
        var shell = running.Shell();

        // A tick of its own would see the lock before the shell goes, and what it builds then goes with the shell.
        StopTicks(shell);
        WindowInput.Drain();

        // Raised off this thread once the unlock screen is queued, so the tick waits behind it.
        using var ticked = new ManualResetEventSlim();
        running.App.Vaults!.Locked += (_, _) =>
        {
            Tick(shell);
            ticked.Set();
        };

        var locking = running.App.Authority!.Session.LockAsync(VaultLockReason.Manual);
        Assert.True(ticked.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the vault never locked");
        Assert.IsType<ShellView>(running.Root.Content);

        await locking;
        await Until(() => running.Root.Content is UnlockView);
        await Freed(shell);

        Assert.Equal(refused, running.Clipboard.Content is not null);
    });

    [Fact]
    public Task A_lock_lets_go_of_the_shell_while_the_computer_is_still_asked_what_to_suggest() => HeadlessSession.On(async () =>
    {
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        var keys = new FakeQuickUnlockKeys { Available = false };
        using var running = await Running.StartAsync(keys);

        // Only the look waits; the unlock screen checks the keys too.
        keys.WhileChecking = () =>
        {
            keys.WhileChecking = null;
            asked.Set();
            answer.Wait();
        };

        try
        {
            var shell = running.LookingShell();
            Assert.True(asked.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the look never asked");

            await running.App.Authority!.Session.LockAsync(VaultLockReason.Manual);
            await Until(() => running.Root.Content is UnlockView);
            await Freed(shell);
        }
        finally
        {
            answer.Set();
        }
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StopTicks(WeakReference shell) =>
        Assert.True(((ITimer)typeof(ShellViewModel).GetField("_statusTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell.Target)!).Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));

    /// <summary>What the shell's status timer does each second: posts the tick.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Tick(WeakReference shell)
    {
        var tick = typeof(ShellViewModel).GetMethod("OnStatusTick", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action>(shell.Target);
        typeof(ShellViewModel).GetMethod("Post", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shell.Target, [tick]);
    }

    private static Task Freed(WeakReference shell) => Until(() =>
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return !shell.IsAlive;
    });

    private static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(() => { WindowInput.Drain(); return condition(); }, TimeSpan.FromSeconds(10), "the app never reached that state");

    /// <summary>A launched app, unlocked with a secret copied.</summary>
    private sealed class Running : IDisposable
    {
        private readonly ClassicDesktopStyleApplicationLifetime _lifetime = new();
        private readonly TempVault _fixture = new();
        private ClipboardCountdown? _copy;
        private bool _held;

        private Running(IQuickUnlockKeys? keys) => App = new App
        {
            QuickUnlockKeys = keys is null ? null : () => keys,
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = new DesktopPreferences(_fixture.Home),
            Clipboards = _ => Clipboard,
        };

        internal App App { get; }

        internal HeldClipboard Clipboard { get; } = new();

        internal Window Main => _lifetime.MainWindow!;

        internal ContentControl Root => Main.FindControl<ContentControl>("Root")!;

        internal static async Task<Running> StartAsync(IQuickUnlockKeys? keys = null)
        {
            var running = new Running(keys);
            typeof(ClassicDesktopStyleApplicationLifetime).GetMethod("SubscribeGlobalEvents", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(running._lifetime, null);
            running.App.Launch(running._lifetime);
            running._lifetime.ShutdownRequested += (_, e) =>
            {
                running._held = e.Cancel;
                e.Cancel = true;
            };
            running.Main.Show();
            WindowInput.Drain();

            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(running.Root.Content).DataContext);
            Assert.True(unlock.Offer(running._fixture.Path_, null));

            foreach (var c in TempVault.Password)
            {
                unlock.Type(c);
            }

            await unlock.UnlockCommand.PressAsync();
            await Until(() => running.Root.Content is ShellView);
            running._copy = Assert.IsType<ShellViewModel>(((ShellView)running.Root.Content!).DataContext).Clipboard;
            await running._copy.CopyAsync(_secret, "Password");
            Assert.Equal(_secret, running.Clipboard.Content);

            typeof(App).GetField("_desktop", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(running.App, null);
            return running;
        }

        // Not inlined, so no caller's frame keeps the shell.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference Shell() => new(((ShellView)Root.Content!).DataContext);

        /// <summary>The shell, with the generator open over it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference ShellUnderTheGenerator()
        {
            var shell = (ShellViewModel)((ShellView)Root.Content!).DataContext!;
            shell.OpenGeneratorCommand.Press();
            WindowInput.Drain();
            Assert.Contains(_lifetime.Windows, window => window is GeneratorWindow { IsVisible: true });
            return new WeakReference(shell);
        }

        /// <summary>What the generator calls <paramref name="vault"/>, or null where it names none.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal string? NameInGenerator(OpenVault vault) =>
            ((ShellViewModel)((ShellView)Root.Content!).DataContext!).Generators.VaultName(vault.Session);

        /// <summary>The first row of <paramref name="vault"/>'s list, which the window has drawn.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference FirstItemOf(OpenVault vault)
        {
            var shell = (ShellViewModel)((ShellView)Root.Content!).DataContext!;
            shell.CountWhenAVaultChanged();
            shell.ShowVaultOf(vault.Session);
            WindowInput.Drain();
            var list = Assert.IsType<EntriesViewModel>(shell.Content);
            Assert.Same(vault.Session, list.Home);
            return new WeakReference(list.Rows[0]);
        }

        /// <summary>The shell, looking again for what to suggest.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference LookingShell()
        {
            var shell = (ShellViewModel)((ShellView)Root.Content!).DataContext!;
            shell.LookForSuggestions();
            return new WeakReference(shell);
        }

        /// <summary>Asks the app to quit, and whether it said not yet.</summary>
        internal bool HoldsTheQuit()
        {
            Assert.False(_lifetime.TryShutdown());
            return _held;
        }

        public void Dispose()
        {
            // A clear still refused would be tried again for as long as the tests run.
            Clipboard.ClearFails = false;
            _ = _copy?.ClearNowAsync();
            App.Dispose();
            _lifetime.Dispose();
            _fixture.Dispose();
        }
    }
}
