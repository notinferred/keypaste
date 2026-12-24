using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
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

        await Until(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !shell.IsAlive;
        });

        Assert.Equal(refused, running.Clipboard.Content is not null);
    });

    private static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(() => { WindowInput.Drain(); return condition(); }, TimeSpan.FromSeconds(10), "the app never reached that state");

    /// <summary>A launched app, unlocked with a secret copied.</summary>
    private sealed class Running : IDisposable
    {
        private readonly ClassicDesktopStyleApplicationLifetime _lifetime = new();
        private readonly TempVault _fixture = new();
        private bool _held;

        private Running() => App = new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = new DesktopPreferences(_fixture.Home),
            Clipboards = _ => Clipboard,
        };

        internal App App { get; }

        internal HeldClipboard Clipboard { get; } = new();

        internal Window Main => _lifetime.MainWindow!;

        internal ContentControl Root => Main.FindControl<ContentControl>("Root")!;

        internal static async Task<Running> StartAsync()
        {
            var running = new Running();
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
            await Assert.IsType<ShellViewModel>(((ShellView)running.Root.Content!).DataContext).Clipboard.CopyAsync(_secret, "Password");
            Assert.Equal(_secret, running.Clipboard.Content);

            typeof(App).GetField("_desktop", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(running.App, null);
            return running;
        }

        // Not inlined, so no caller's frame keeps the shell.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference Shell() => new(((ShellView)Root.Content!).DataContext);

        /// <summary>Asks the app to quit, and whether it said not yet.</summary>
        internal bool HoldsTheQuit()
        {
            Assert.False(_lifetime.TryShutdown());
            return _held;
        }

        public void Dispose()
        {
            App.Dispose();
            _lifetime.Dispose();
            _fixture.Dispose();
        }
    }
}
