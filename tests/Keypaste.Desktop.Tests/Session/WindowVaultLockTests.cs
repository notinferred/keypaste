using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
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
        using var fixture = new TempVault();
        using var other = new TempVault();

        using (var seeded = ClaimedVault.Open(other.Path_, TempVault.Password))
        {
            ProjectTableSample.Fill(seeded);
            seeded.Save();
        }

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(fixture.Home), QuickUnlockKeys = () => null };
        app.Launch(lifetime);
        var main = lifetime.MainWindow!;
        main.Show();
        await UnlockAsync(main, fixture.Path_);
        var vaults = app.Vaults!;
        var first = vaults.InView;
        var second = vaults.Add(other.Path_);
        Open(second.Session, other.Path_);

        var before = Current(main);
        before.UnlockedElsewhere(second.Session);
        before.ShowVaultOf(second.Session);
        before.Current = Destinations.Of(DestinationKind.EnvSets);
        WindowInput.Drain();
        Assert.Same(second.Session, before.VaultInView.Session);
        var projects = Assert.IsType<EnvSetsViewModel>(before.Content);
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        WindowInput.Drain();
        var table = projects.OpenProject!.Table;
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
            case "terminal": Assert.True(vaults.LockRequested(fixture.Path_)); break;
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
            await UnlockAsync(main, fixture.Path_);
            Open(second.Session, other.Path_);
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
        Assert.NotSame(table, shown);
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
}
