using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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

/// <summary>What is typed for one vault as the other is locked from its menu, mostly for the vault the window was built on; <see cref="WindowVaultLockTests"/> locks that one.</summary>
[Trait("Level", "UI")]
public sealed class VaultLockOrderTests
{
    [Theory]
    [InlineData("table", false)]
    [InlineData("still typing", false)]
    [InlineData("still typing", true)]
    [InlineData("new key", false)]
    [InlineData("edit with every vault listed", false)]
    public Task What_is_typed_for_one_vault_stays_as_the_other_locks(string work, bool typedInTheSecond) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var other = new TempVault();
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();

        foreach (var path in new[] { fixture.Path_, other.Path_ })
        {
            using var seeded = ClaimedVault.Open(path, TempVault.Password);
            ProjectTableSample.Fill(seeded);
            seeded.AddTag(new EntryName(string.Empty, "example"), Favorites.Tag);
            seeded.Save();
        }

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
        var shell = Current(main);
        shell.UnlockedElsewhere(second.Session);
        var (kept, locked) = typedInTheSecond ? (second, first) : (first, second);
        shell.ShowVaultOf(kept.Session);
        WindowInput.Drain();
        ProjectTableViewModel? table = null;

        if (work is "table" or "still typing" or "new key")
        {
            shell.Current = Destinations.Of(DestinationKind.EnvSets);
            WindowInput.Drain();
            var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);
            projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
            WindowInput.Drain();
            table = projects.OpenProject!.Table;

            if (work == "table")
            {
                table.Type("SESSION_SECRET", "dev", "made-up-new");
            }
            else if (work == "still typing")
            {
                table.BeginEdit(table.Find("SESSION_SECRET")!["dev"]);
                table.EditText!.TypeOver("made-up-new");
            }
            else
            {
                table.AddKey("NEW_KEY");
                table.NewKey!.Values["dev"].Load("made-up-new");
            }
        }
        else
        {
            shell.ShowVaultOf(locked.Session);
            WindowInput.Drain();
            shell.SelectedSidebarRow = shell.Place(ItemPlace.Favorites);

            var entries = shell.EntriesInView!;
            entries.Selected = entries.Rows.Single(row => ReferenceEquals(row.Vault, kept.Session) && row.Title == "example");
            entries.Detail!.EditCommand.Press();
            entries.Detail.DraftUsername = "made-up-new";
        }

        WindowInput.Drain();

        await shell.LockAloneAsync(shell.Account.Vaults.Single(vault => ReferenceEquals(vault.Session, locked.Session)));
        await ClosingTheMainWindowTests.Until(() => !locked.Session.IsUnlocked);
        WindowInput.Drain();

        Assert.True(kept.Session.IsUnlocked);
        var after = Current(main);
        Assert.False(after.HasDiscardPrompt);
        Assert.Empty(after.Toasts.Lost);

        if (table is not null)
        {
            var shown = Assert.IsType<EnvSetsViewModel>(after.Content).OpenProject!.Table;
            Assert.Same(table, shown);
            Assert.True(shown.HoldsWork);

            if (work == "new key")
            {
                Assert.True(shown.FinishNewKey());
            }

            Assert.True(await shown.SaveAllAsync());
            Assert.Equal("made-up-new", kept.Session.Read(vault => ProjectTable.ReadValue(vault, ProjectTableSample.Shopfront, work == "new key" ? "NEW_KEY" : "SESSION_SECRET", "dev"), null));
        }
        else
        {
            Assert.True(after.EntriesInView!.Detail!.IsEditing);
            Assert.Equal("made-up-new", after.EntriesInView.Detail.DraftUsername);
        }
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
