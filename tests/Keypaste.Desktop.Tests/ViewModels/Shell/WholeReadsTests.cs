using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// What one click reads of the vault: the list's items once and no password or note, one item to open one, one project to choose it, and nothing for the sidebar's
/// numbers while the vault is the one they were counted from.
/// </summary>
[Trait("Level", "Integration")]
public sealed class WholeReadsTests : IDisposable
{
    private static readonly EntryName _login = new("Work", "Login 3");
    private static readonly EntryName _inProject = new("Work", "In a project");

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;
    private ShellViewModel? _shell;

    public WholeReadsTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            for (var login = 0; login < 6; login++)
            {
                vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = $"Login {login}", Username = $"user-{login}", Password = $"pw-{login}", Notes = "a note" });
            }

            Assert.True(vault.SetFields(_login, [new FieldWrite("Access key", "made-up", Type: FieldType.Secret)]));
            vault.AddEntry(new VaultEntry { GroupPath = _inProject.GroupPath, Title = _inProject.Title, Password = "pw" });
            Assert.True(vault.AddTag(_inProject, "env:shop"));
            new EnvStore(vault).Set("shop", "dev", "API_KEY", "value");
            new EnvStore(vault).Set("blog", "dev", "API_KEY", "value");
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
        Unlock();
    }

    private Vault Vault => _session.Unlocked!;

    private ShellViewModel Shell => _shell ??= new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock);

    private EntriesViewModel Items => Assert.IsType<EntriesViewModel>(Shell.Content);

    private VaultSection Section => Shell.Account.Vaults.Single();

    public void Dispose()
    {
        _shell?.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void The_first_list_reads_the_items_once_each_for_its_rows_the_sidebar_and_the_security_check_and_no_password_or_note()
    {
        var before = Vault.WholeReads;
        Assert.Equal(8, Items.Rows.Count);
        Assert.Equal((3, 0, 0), Since(before));
    }

    [Fact]
    public void Opening_an_item_in_no_project_reads_the_vault_only_for_the_tags_to_offer()
    {
        var row = Items.Rows.Single(row => row.Title == _login.Title);
        var before = Vault.WholeReads;

        Items.Selected = row;

        Assert.Equal("user-3", Items.Detail!.Username);
        Assert.Equal((1, 0, 0), Since(before));
    }

    [Fact]
    public void Opening_an_item_of_a_project_reads_no_item_outside_that_project()
    {
        var row = Items.Rows.Single(row => row.Title == _inProject.Title);
        var before = Vault.WholeReads;

        Items.Selected = row;

        Assert.Equal("shop", Assert.Single(Items.Detail!.Environments).Project);
        Assert.Equal((1, 0, 1), Since(before));
    }

    [Fact]
    public void Choosing_a_project_reads_that_project_once_and_no_other()
    {
        Assert.Equal(["blog", "shop"], Shell.Projects.Select(project => project.Name));
        var before = Vault.WholeReads;

        Shell.OpenProjectCommand.Execute("shop");

        Assert.Equal("shop", Assert.IsType<EnvSetsViewModel>(Shell.Content).OpenProject!.Name);
        Assert.Equal((1, 0, 1), Since(before));
        before = Vault.WholeReads;

        Shell.OpenProjectCommand.Execute("blog");

        Assert.Equal("blog", Assert.IsType<EnvSetsViewModel>(Shell.Content).OpenProject!.Name);
        Assert.Equal((0, 0, 1), Since(before));
    }

    [Fact]
    public async Task Saving_one_field_reads_the_items_again_for_what_shows_them_and_no_password_or_note()
    {
        Items.Selected = Items.Rows.Single(row => row.Title == _login.Title);
        var detail = Items.Detail!;
        detail.EditCommand.Press();
        detail.EditorOf("Access key").Value.TypeOver("changed");
        var before = Vault.WholeReads;

        await detail.SaveCommand.ExecuteAsync(null);

        Assert.Equal("changed", Vault.ReadField(_login, "Access key"));
        Assert.Equal((4, 0, 0), Since(before));
    }

    [Fact]
    public async Task Saving_a_projects_value_reads_that_project_and_no_other_items_value()
    {
        Shell.OpenProjectCommand.Execute("shop");
        var table = Assert.IsType<EnvSetsViewModel>(Shell.Content).OpenProject!.Table;
        table.Type("API_KEY", "dev", "changed");
        var before = Vault.WholeReads;

        Assert.True(await table.SaveAllAsync());

        Assert.Equal("changed", table.SavedCell("API_KEY", "dev")!.Read());
        Assert.Equal((3, 0, 3), Since(before));
    }

    [Fact]
    public async Task Saving_a_projects_value_leaves_the_window_nothing_to_read_and_the_security_check_begins_then()
    {
        // Before the shell's own, so it sees what the window has left to read as the save comes back to it.
        (int Items, int Secrets, int Projects) back = default;
        _session.WritingChanged += (_, _) => back = Vault.WholeReads;
        Shell.OpenProjectCommand.Execute("shop");
        var table = Assert.IsType<EnvSetsViewModel>(Shell.Content).OpenProject!.Table;
        table.Type("API_KEY", "dev", "changed");

        Assert.True(await table.SaveAllAsync());

        Assert.Equal("changed", table.SavedCell("API_KEY", "dev")!.Read());
        Assert.Equal((1, 0, 0), Since(back));
    }

    [Fact]
    public async Task Saving_an_items_field_leaves_the_window_only_the_tags_to_read()
    {
        (int Items, int Secrets, int Projects) back = default;
        _session.WritingChanged += (_, _) => back = Vault.WholeReads;
        Items.Selected = Items.Rows.Single(row => row.Title == _login.Title);
        var detail = Items.Detail!;
        detail.EditCommand.Press();
        detail.EditorOf("Access key").Value.TypeOver("changed");

        await detail.SaveCommand.ExecuteAsync(null);

        // The security check's too, which begins then, away from the window where it has a thread.
        Assert.Equal((2, 0, 0), Since(back));
        Assert.Equal(8, Items.Rows.Count);
    }

    /// <summary>A counted copy is no change of the vault's, so rows read before it would show the item as it was last copied before.</summary>
    [Fact]
    public async Task Rows_read_ahead_give_way_to_a_copy_counted_since()
    {
        Assert.Equal(8, Items.Rows.Count);
        await _session.WriteAsync(vault => vault.AddTag(_login, "one"), added => added);
        Assert.True(_session.CountUse(_login));

        Items.Reload();

        Assert.True(Items.Rows.Single(row => row.Title == _login.Title).CopyCount == 1);
    }

    [Fact]
    public void Typing_in_a_projects_own_value_reads_nothing_once_the_cell_is_open()
    {
        Shell.OpenProjectCommand.Execute("shop");
        var table = Assert.IsType<EnvSetsViewModel>(Shell.Content).OpenProject!.Table;
        table.BeginEdit(table.SavedCell("API_KEY", "dev")!);
        var (whole, keys) = (Vault.WholeReads, Vault.KeyReads);

        table.EditText!.TypeOver("changed");

        Assert.True(table.HasChanges);
        Assert.Equal((0, 0, 0), Since(whole));
        Assert.Equal(keys, Vault.KeyReads);
    }

    [Fact]
    public void The_numbers_are_counted_once_until_the_vault_changes()
    {
        Assert.Equal(8, Counted());
        var before = Vault.WholeReads;

        Section.Count();
        Assert.Equal((0, 0, 0), Since(before));

        Vault.AddEntry(new VaultEntry { Title = "Another" });
        Assert.Equal(9, Counted());
        Vault.Save();
        Assert.Equal(9, Counted());
    }

    [Fact]
    public void The_numbers_follow_an_edit_taken_back()
    {
        var checkpoint = Vault.Checkpoint();
        Vault.AddEntry(new VaultEntry { Title = "Another" });
        Assert.Equal(9, Counted());

        Vault.Restore(checkpoint);
        Assert.Equal(8, Counted());

        Vault.AddTag(_login, "Favorite");
        Section.Count();
        Assert.Equal((8, 1), (Section.CountOf(ItemPlace.All), Section.CountOf(ItemPlace.Favorites)));
    }

    [Fact]
    public async Task The_numbers_follow_a_reload_a_lock_and_the_next_unlock()
    {
        Assert.Equal(8, Counted());
        SaveElsewhere("One");
        Assert.Equal(ReloadOutcome.Reloaded, _session.Reload().Outcome);
        Assert.Equal(9, Counted());

        _session.Lock(VaultLockReason.Manual);
        await _session.LockFinished;
        Assert.Equal(0, Counted());
        Assert.Empty(Section.Folders);
        Assert.Equal([], Section.Projects!);

        SaveElsewhere("Two");
        Unlock();
        Assert.Equal(10, Counted());
    }

    [Fact]
    public void The_numbers_follow_a_merge()
    {
        using var authority = new AppAuthority(_session, approverOverride: null, () => new UnlockedScreens.NobodyAnswers());
        Assert.Equal(8, Counted());
        SaveElsewhere("One");
        Assert.Equal(VaultMergeSaveOutcome.Updated, _session.Merge()!.Outcome);
        Assert.Equal(9, Counted());
    }

    [Fact]
    public void A_saved_search_by_the_day_is_counted_again_though_the_vault_is_the_same()
    {
        Vault.WriteSmartGroups([SmartGroups.New("Today", [new SmartCondition(SmartRule.ChangedWithin, "0")])]);
        Section.Count();
        var before = Vault.WholeReads;

        Section.Count();
        Assert.NotEqual((0, 0, 0), Since(before));
        Assert.Single(Section.SmartGroups);
    }

    private int Counted()
    {
        Section.Count();
        return Section.CountOf(ItemPlace.All);
    }

    private (int Items, int Secrets, int Projects) Since((int Items, int Secrets, int Projects) before) =>
        (Vault.WholeReads.Items - before.Items, Vault.WholeReads.Secrets - before.Secrets, Vault.WholeReads.Projects - before.Projects);

    private void SaveElsewhere(string title)
    {
        using var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        vault.AddEntry(new VaultEntry { Title = title });
        vault.Save();
    }

    private void Unlock()
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }
}
