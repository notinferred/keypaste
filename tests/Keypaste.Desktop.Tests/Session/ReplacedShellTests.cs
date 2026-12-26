using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Keypaste.Core.Browser;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>When the vault the window was built on locks and another stays open, the window gets a new shell, and nothing of the vault still open keeps the old one.</summary>
[Trait("Level", "UI")]
public sealed class ReplacedShellTests
{
    [Fact]
    public Task A_login_the_browser_asked_for_moves_to_the_new_shell_without_the_old_one() => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        var old = running.WithLoginFromTheBrowser("typed");

        await running.LockTheFirstAsync();
        await Freed(old);

        running.CancelLogin("typed");
        Assert.Equal(1, running.HandedBack);
    });

    [Fact]
    public Task An_export_sheet_still_open_leaves_with_the_old_shell() => HeadlessSession.On(async () =>
    {
        using var running = await Running.StartAsync();
        var old = running.WithExportSheet();

        await running.LockTheFirstAsync();
        await Freed(old);
    });

    [Fact]
    public Task A_file_slow_to_say_whether_it_can_be_written_does_not_keep_the_old_shell() => HeadlessSession.On(async () =>
    {
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        using var running = await Running.StartAsync();
        var old = running.Shell();

        // Only the watch waits: the window asks too, and would never come back to answer.
        running.AnswerWith(() =>
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                asked.Set();
                answer.Wait();
            }

            return null;
        });
        var checking = Task.Factory.StartNew(running.Second.Watch.Check, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            Assert.True(asked.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the file was never asked");

            await running.LockTheFirstAsync();
            await Freed(old);
            Assert.False(checking.IsCompleted);
        }
        finally
        {
            answer.Set();
            await checking;
        }
    });

    private static Task Freed(WeakReference shell) => Eventually.HoldsAsync(
        () =>
        {
            WindowInput.Drain();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !shell.IsAlive;
        },
        TimeSpan.FromSeconds(10),
        "the old shell stayed in memory");

    /// <summary>A launched app with two vaults open, its shell built on the first.</summary>
    /// <remarks>What touches a shell is not inlined, so no caller's frame keeps it.</remarks>
    private sealed class Running : IDisposable
    {
        private readonly ClassicDesktopStyleApplicationLifetime _lifetime = new();
        private readonly TempVault _fixture = new();
        private readonly App _app;

        private Running() => _app = new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = new DesktopPreferences(_fixture.Home),
            QuickUnlockKeys = () => null,
            HideApp = () => HandedBack++,
        };

        internal int HandedBack { get; private set; }

        internal OpenVault Second { get; private set; } = null!;

        private object? Screen => _lifetime.MainWindow!.FindControl<ContentControl>("Root")!.Content;

        private ShellViewModel Shown => Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(Screen).DataContext);

        internal static async Task<Running> StartAsync()
        {
            var running = new Running();
            ClosingTheMainWindowTests.Attach(running._lifetime);
            running._app.Launch(running._lifetime);
            running._lifetime.MainWindow!.Show();
            WindowInput.Drain();
            await running.UnlockFirstAsync();
            await ClosingTheMainWindowTests.Until(() => running.Screen is ShellView);

            var path = Path.Combine(running._fixture.Home, "acme.kdbx");

            using (var created = ClaimedVault.Create(path, TempVault.Password))
            {
                created.Save();
            }

            running.Second = running._app.Vaults!.Add(path);
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, running.Second.Session.TryUnlock(path, master.Value));
            running.ListBoth();
            WindowInput.Drain();
            return running;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Task UnlockFirstAsync()
        {
            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Screen).DataContext);
            Assert.True(unlock.Offer(_fixture.Path_));

            foreach (var c in TempVault.Password)
            {
                unlock.Type(c);
            }

            return unlock.UnlockAsync();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ListBoth() => Shown.CountWhenAVaultChanged();

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference Shell() => new(Shown);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference WithLoginFromTheBrowser(string title)
        {
            var shell = Shown;
            shell.StartLogin("acme", NewLoginPage.Of("https://github.com/login")!, awaitsClick: false);
            Assert.IsType<EntriesViewModel>(shell.Content).NewItem!.Title = title;
            WindowInput.Drain();
            return new WeakReference(shell);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal WeakReference WithExportSheet()
        {
            var shell = Shown;
            shell.ShowVaultOf(Second.Session);
            shell.ExportCommand.Press();
            WindowInput.Drain();
            Assert.Contains("acme", Assert.IsType<ExportSheetViewModel>(shell.ExportSheet).Title, StringComparison.Ordinal);
            return new WeakReference(shell);
        }

        /// <summary>Cancels the login the new shell shows, once it is seen to be the one titled <paramref name="title"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void CancelLogin(string title)
        {
            var entries = Assert.IsType<EntriesViewModel>(Shown.Content);
            Assert.Equal(title, entries.NewItem!.Title);
            Assert.Equal(0, HandedBack);
            entries.CancelAddCommand.Press();
        }

        /// <summary>Has the second vault's file answer through <paramref name="ask"/> whether it can be written.</summary>
        internal void AnswerWith(Func<string?> ask) =>
            typeof(AppVaultSession).GetField("<Changes>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Second.Session, new VaultChanges(ask));

        /// <summary>Locks the vault the shell was built on, and waits for the shell built on the other.</summary>
        internal async Task LockTheFirstAsync()
        {
            _app.Vaults!.LockAlone(_app.Vaults.InView);
            await ClosingTheMainWindowTests.Until(IsReplaced);
            Assert.True(Second.Session.IsUnlocked);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool IsReplaced() => Screen is ShellView { DataContext: ShellViewModel shell } && ReferenceEquals(shell.Anchor, Second.Session);

        public void Dispose()
        {
            _app.Dispose();
            _lifetime.Dispose();
            _fixture.Dispose();
        }
    }
}
