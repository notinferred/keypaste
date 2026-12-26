using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>Unsaved changes in a project of one vault as the vault the window was built on locks: they stay with their vault while it is open.</summary>
[Trait("Level", "UI")]
public sealed class WindowVaultLockTests
{
    [Theory]
    [InlineData("person")]
    [InlineData("terminal")]
    [InlineData("idle")]
    [InlineData("while saving")]
    public Task Unsaved_project_changes_of_another_vault_stay_or_are_reported(string how) => HeadlessSession.On(async () =>
    {
        using var window = await TwoVaults.OpenAsync();
        var (main, vaults, first, second, table) = (window.Main, window.Vaults, window.First, window.Second, window.Table);
        table.Type("SESSION_SECRET", "dev", "made-up-new");
        Assert.True(table.HasChanges);

        using ManualResetEventSlim write = new(how != "while saving");
        var earlier = second.Session.WritingAsync(() => write.Wait(TimeSpan.FromSeconds(30)));

        if (how == "while saving")
        {
            _ = table.SaveAllAsync();
        }

        switch (how)
        {
            case "person" or "while saving": vaults.LockAlone(first); break;
            case "terminal": Assert.True(vaults.LockRequested(window.Path)); break;
            default: first.Session.Lock(VaultLockReason.Idle); break;
        }

        // Not a drain, which waits for the save that is held back here.
        Dispatcher.UIThread.RunJobs();
        Assert.False(first.Session.IsUnlocked);

        if (how == "idle")
        {
            // The idle lock takes every vault with it; the second is opened again.
            Assert.False(second.Session.IsUnlocked);
            await ClosingTheMainWindowTests.Until(() => Root(main) is UnlockView);
            await UnlockAsync(main, window.Path);
            Open(second.Session, window.OtherPath);
            Current(main).UnlockedElsewhere(second.Session);
            WindowInput.Drain();
        }

        Assert.True(second.Session.IsUnlocked);
        var after = Current(main);

        if (how == "idle")
        {
            Assert.Contains(ProjectTableSample.Shopfront, Assert.Single(after.Toasts.Lost).Message, StringComparison.Ordinal);
            return;
        }

        write.Set();
        Assert.True(await earlier);
        Assert.Same(second.Session, after.VaultInView.Session);
        var shown = Assert.IsType<EnvSetsViewModel>(after.Content).OpenProject!.Table;
        Assert.Same(table, shown);
        Assert.Empty(after.Toasts.Lost);

        if (how != "while saving")
        {
            Assert.Equal("made-up-new", shown.Find("SESSION_SECRET")!["dev"].Read());
            Assert.True(await shown.SaveAllAsync());
        }

        await ClosingTheMainWindowTests.Until(() => second.Session.Read(vault => ProjectTable.ReadValue(vault, ProjectTableSample.Shopfront, "SESSION_SECRET", "dev"), null) == "made-up-new");
        WindowInput.Drain();
        Assert.False(shown.HasChanges);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_save_that_fails_after_the_window_changed_keeps_what_was_typed(bool typesMeanwhile) => HeadlessSession.On(async () =>
    {
        using var window = await TwoVaults.OpenAsync();
        window.Table.Type("NEW_KEY", "dev", "made-up-new-key");
        using var held = LockDuringASaveTests.Held.At(window.Second.Session.Unlocked!, "writing", new VaultException("There is not enough space on the disk."));
        var saving = window.Table.SaveAllAsync();
        held.WaitUntilReached();
        window.LockFirst();
        var shown = window.Shown;

        if (typesMeanwhile)
        {
            shown.AddKey("TYPED_SINCE");
            shown.NewKey!.Values["dev"].Load("made-up-typed-since");
        }

        held.Release();
        Assert.False(await saving);
        WindowInput.Drain();

        Assert.Equal("made-up-new-key", shown.Find("NEW_KEY")?["dev"].Read());
        Assert.True(shown.HasChanges);
        Assert.Equal(typesMeanwhile ? "made-up-typed-since" : null, shown.NewKey is { } adding ? adding.Values["dev"].Compose() : null);
    });

    [Fact]
    public Task A_key_typed_after_a_save_began_stays_when_the_window_changes() => HeadlessSession.On(async () =>
    {
        using var window = await TwoVaults.OpenAsync();
        window.Table.Type("SESSION_SECRET", "dev", "made-up-new");
        window.Table.AddKey(string.Empty);
        using var held = LockDuringASaveTests.Held.At(window.Second.Session.Unlocked!, "writing");
        var saving = window.Table.SaveAllAsync();
        held.WaitUntilReached();
        window.Table.NewKey!.Name = "TYPED_SINCE";
        window.Table.NewKey.Values["dev"].Load("made-up-typed-since");
        window.LockFirst();

        held.Release();
        await saving;
        WindowInput.Drain();

        Assert.Equal("TYPED_SINCE", window.Shown.NewKey?.Name);
        Assert.Equal("made-up-typed-since", window.Shown.NewKey!.Values["dev"].Compose());
        Assert.Contains(window.Shell.Toasts.Shown, toast => toast.HasOffer);
    });

    [Fact]
    public Task A_new_key_the_same_everywhere_stays_so_and_keeps_its_other_values_when_the_window_changes() => HeadlessSession.On(async () =>
    {
        using var window = await TwoVaults.OpenAsync();
        window.Table.AddKey("NEW_KEY");
        window.Table.NewKey!.Values["dev"].Load("made-up-dev");
        window.Table.NewKey.Values["prod"].Load("made-up-prod");
        window.Table.NewKey.IsSame = true;

        window.LockFirst();

        var adding = window.Shown.NewKey!;
        Assert.True(adding.IsSame);
        adding.IsSame = false;
        Assert.Equal(("made-up-dev", "made-up-prod"), (adding.ValueFor("dev").Compose(), adding.ValueFor("prod").Compose()));
    });

    /// <summary>An offer belongs to the window it is shown in, so its values go with that window.</summary>
    [Fact]
    public Task An_Undo_on_screen_as_the_window_changes_is_let_go_of() => HeadlessSession.On(async () =>
    {
        using var window = await TwoVaults.OpenAsync();
        window.Table.Type("SESSION_SECRET", "dev", "made-up-new");
        Assert.True(await window.Table.SaveAllAsync());
        var offer = Assert.Single(window.Shell.Toasts.Shown, toast => toast.HasOffer).Content.Offer!;
        window.Table.Type("NODE_ENV", "dev", "made-up-waiting");

        window.LockFirst();
        offer.Run();
        WindowInput.Drain();

        Assert.Equal("made-up-new", window.Second.Session.Read(vault => ProjectTable.ReadValue(vault, ProjectTableSample.Shopfront, "SESSION_SECRET", "dev"), null));
        Assert.False(window.Second.Session.IsWriting);
        Assert.Equal("made-up-waiting", window.Shown.Find("NODE_ENV")!["dev"].Read());
    });

    /// <summary>The project's own vault can lock while the window is built again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Changes_the_next_window_cannot_show_are_told_and_cleared(bool aThirdStaysOpen) => HeadlessSession.On(async () =>
    {
        using TempVault third = new();
        using var window = await TwoVaults.OpenAsync();

        if (aThirdStaysOpen)
        {
            var open = window.Vaults.Add(third.Path_);
            Open(open.Session, third.Path_);
            window.Shell.UnlockedElsewhere(open.Session);
        }

        window.Table.Type("SESSION_SECRET", "dev", "made-up-new");
        var typed = window.Table.Find("SESSION_SECRET")!["dev"].Draft!.Value!;
        window.Main.FindControl<ContentControl>("Root")!.PropertyChanged += (_, change) =>
        {
            if (change.Property == ContentControl.ContentProperty && window.Second.Session.IsUnlocked)
            {
                window.Second.Session.Lock(VaultLockReason.Manual);
            }
        };

        window.LockFirst();
        await ClosingTheMainWindowTests.Until(() => typed.IsZeroed);

        Assert.False(window.Second.Session.IsUnlocked);
        Assert.True(typed.IsZeroed);

        // Told once the vault that lost it is open again.
        if (!aThirdStaysOpen)
        {
            await ClosingTheMainWindowTests.Until(() => Root(window.Main) is UnlockView);
            await UnlockAsync(window.Main, window.Path);
        }

        Open(window.Second.Session, window.OtherPath);
        window.Shell.UnlockedElsewhere(window.Second.Session);
        WindowInput.Drain();

        Assert.Contains(ProjectTableSample.Shopfront, Assert.Single(window.Shell.Toasts.Lost).Message, StringComparison.Ordinal);
    });

    /// <summary>A save can end after the window that would have offered to undo it is gone.</summary>
    [Fact]
    public Task A_notice_for_a_window_that_is_gone_lets_go_of_its_offer() => HeadlessSession.On(async () =>
    {
        using var window = await TwoVaults.OpenAsync();
        var gone = 0;
        var before = window.Shell;
        window.LockFirst();
        Assert.NotSame(before, window.Shell);

        before.ShowToast("made up", ToastTone.Success, ToastAction.Undo(() => { }) with { Gone = () => gone++ });

        Assert.Equal(1, gone);
    });

    private static void Open(AppVaultSession session, string path)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
    }

    private static async Task UnlockAsync(Window main, string path)
    {
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root(main)).DataContext);
        Assert.True(unlock.Offer(path));

        foreach (var c in TempVault.Password)
        {
            unlock.Type(c);
        }

        await unlock.UnlockAsync();
        WindowInput.Drain();
        await ClosingTheMainWindowTests.Until(() => Root(main) is ShellView);
    }

    private static ShellViewModel Current(Window window) => Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(Root(window)).DataContext);

    private static object? Root(Window main) => main.FindControl<ContentControl>("Root")!.Content;

    /// <summary>The window built on one vault with a project of a second open in it.</summary>
    private sealed class TwoVaults : IDisposable
    {
        private readonly TempVault _fixture = new();
        private readonly TempVault _other = new();
        private readonly ClassicDesktopStyleApplicationLifetime _lifetime = new();
        private readonly App _app;

        private TwoVaults() =>
            _app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(_fixture.Home), QuickUnlockKeys = () => null };

        internal string Path => _fixture.Path_;

        internal string OtherPath => _other.Path_;

        internal Window Main => _lifetime.MainWindow!;

        internal OpenVaults Vaults => _app.Vaults!;

        internal OpenVault First { get; private set; } = null!;

        internal OpenVault Second { get; private set; } = null!;

        internal ProjectTableViewModel Table { get; private set; } = null!;

        internal ShellViewModel Shell => Current(Main);

        internal ProjectTableViewModel Shown => Assert.IsType<EnvSetsViewModel>(Shell.Content).OpenProject!.Table;

        internal static async Task<TwoVaults> OpenAsync()
        {
            var window = new TwoVaults();

            using (var seeded = ClaimedVault.Open(window.OtherPath, TempVault.Password))
            {
                ProjectTableSample.Fill(seeded);
                seeded.Save();
            }

            ClosingTheMainWindowTests.Attach(window._lifetime);
            window._app.Launch(window._lifetime);
            window.Main.Show();
            await UnlockAsync(window.Main, window.Path);
            window.First = window.Vaults.InView;
            window.Second = window.Vaults.Add(window.OtherPath);
            Open(window.Second.Session, window.OtherPath);

            window.Shell.UnlockedElsewhere(window.Second.Session);
            window.Shell.ShowVaultOf(window.Second.Session);
            window.Shell.Current = Destinations.Of(DestinationKind.EnvSets);
            WindowInput.Drain();
            Assert.Same(window.Second.Session, window.Shell.VaultInView.Session);
            var projects = Assert.IsType<EnvSetsViewModel>(window.Shell.Content);
            projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
            WindowInput.Drain();
            window.Table = projects.OpenProject!.Table;
            return window;
        }

        /// <summary>Locks the vault the window is built on, without waiting for a save that is held back.</summary>
        internal void LockFirst()
        {
            Vaults.LockAlone(First);
            Dispatcher.UIThread.RunJobs();
            Assert.False(First.Session.IsUnlocked);
        }

        public void Dispose()
        {
            _app.Dispose();
            _lifetime.Dispose();
            _other.Dispose();
            _fixture.Dispose();
        }
    }
}
