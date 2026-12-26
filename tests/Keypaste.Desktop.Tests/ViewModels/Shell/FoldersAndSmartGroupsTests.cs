using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// A vault's folders and smart groups in the sidebar: folders one level deep, nested ones by their path, never restructured; moving items between
/// them, several at once, with Undo; and smart groups kept in the vault file, made from rules or from a tag in one click.
/// </summary>
[Trait("Level", "UI")]
public sealed class FoldersAndSmartGroupsTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;

    public FoldersAndSmartGroupsTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = "gh", Url = "https://github.com", GroupPath = "Work" });
            vault.AddEntry(new VaultEntry { Title = "console", Username = "ops", Password = "aws", Url = "https://console.aws.amazon.com", GroupPath = "Work/AWS" });
            vault.AddEntry(new VaultEntry { Title = "gmail", Username = "me", Password = "gm", Url = "https://mail.google.com" });
            vault.AddEntry(new VaultEntry { Title = "STRIPE_KEY", Password = "sk", GroupPath = "env/billing" });
            Assert.True(vault.AddTag(new EntryName("Work", "github"), "work"));
            Assert.True(vault.AddTag(new EntryName(string.Empty, "gmail"), "Favorite"));
            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    /// <summary>Waits for a notice's Undo, which the shell runs on its own, to show an item back in its folder.</summary>
    private static void UntilListedIn(ShellViewModel shell, string title, string groupPath) =>
        Eventually.Holds(() => Items(shell).Rows.Any(row => row.Title == title && row.GroupPath == groupPath), TimeSpan.FromSeconds(30), $"{title} never came back to {groupPath}");

    private ShellViewModel Shell() => new(_session, _fixture.Home, authority: null, clock: _clock);

    private static FolderRow Folder(ShellViewModel shell, string name) => shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == name);

    private static EntriesViewModel Items(ShellViewModel shell) => Assert.IsType<EntriesViewModel>(shell.Content);

    [Fact]
    public void A_vaults_folders_sit_under_their_label_after_Projects_one_per_path_and_projects_stay_projects()
    {
        using var shell = Shell();
        var rows = shell.SidebarRows.ToList();

        Assert.Equal([("Work", "1"), ("Work / AWS", "1")], rows.OfType<FolderRow>().Select(row => (row.Name, row.Count)));
        Assert.True(rows.IndexOf(shell.Place(ItemPlace.Environments)) > rows.IndexOf(rows.OfType<PlaceRow>().Single(row => row.Place == ItemPlace.Trash)));
        Assert.True(rows.IndexOf(Folder(shell, "Work")) > rows.IndexOf(rows.OfType<SectionRow>().Single(row => row.Place == ItemPlace.Folder)));
        Assert.True(rows.IndexOf(rows.OfType<SectionRow>().Single(row => row.Place == ItemPlace.Folder)) > rows.IndexOf(shell.Place(ItemPlace.Environments)));
        Assert.DoesNotContain(rows.OfType<FolderRow>(), row => row.GroupPath.StartsWith("env", StringComparison.Ordinal) || row.GroupPath.StartsWith(ReservedGroups.Root, StringComparison.Ordinal));
        Assert.Equal(Folder(shell, "Work / AWS"), rows[^1]);
        Assert.DoesNotContain(rows, row => row is SmartGroupRow);
    }

    [Fact]
    public void Choosing_a_folder_lists_what_it_holds_itself_and_a_new_item_goes_into_it()
    {
        using var shell = Shell();

        shell.SelectedSidebarRow = Folder(shell, "Work");
        var entries = Items(shell);

        Assert.Equal("Work", entries.ListTitle);
        Assert.Equal(["github"], entries.Rows.Select(row => row.Title));
        Assert.Equal(Folder(shell, "Work"), shell.SelectedSidebarRow);

        var form = NewItemForm.Open(entries, "gitlab");
        Assert.Equal("Folders › Work", form.LocationLine);
        entries.ConfirmAddCommand.Press();

        Assert.False(form.HasTitleProblem);
        Assert.NotNull(_session.Unlocked!.Find(new EntryName("Work", "gitlab")));
        Assert.Contains("gitlab", entries.Rows.Select(row => row.Title));
    }

    [Fact]
    public void Moving_an_item_out_of_its_folder_names_the_same_destination_before_and_after()
    {
        using var shell = Shell();
        shell.SelectedSidebarRow = Folder(shell, "Work");
        var entries = Items(shell);
        var github = entries.Rows.Single(row => row.Title == "github");
        entries.Selected = github;
        entries.Chosen = [github];

        Assert.Equal("Move github to No folder", entries.MoveCaption(_session, string.Empty));
        Assert.True(entries.MoveChosenAsync(string.Empty).Finish());
        Assert.Equal("Moved to No folder.", Assert.Single(shell.Toasts.Shown).Message);
        Assert.NotNull(_session.Unlocked!.Find(new EntryName(string.Empty, "github")));
    }

    /// <summary>An item moved out of the folder in view leaves its list at once, and the toast's Undo restores it without changing folders.</summary>
    [Fact]
    public void An_item_moved_out_of_the_folder_in_view_leaves_its_list_and_Undo_returns_it()
    {
        using var shell = Shell();
        shell.SelectedSidebarRow = Folder(shell, "Work");
        var entries = Items(shell);
        var github = entries.Rows.Single(row => row.Title == "github");
        entries.Selected = github;
        entries.Chosen = [github];

        Assert.True(entries.MoveChosenAsync("Work/AWS").Finish());

        Assert.DoesNotContain("github", entries.Rows.Select(row => row.Title));
        Assert.Null(entries.Selected);
        var toast = Assert.Single(shell.Toasts.Shown);
        Assert.Equal("Moved to Work / AWS.", toast.Message);

        Assert.Equal("Undo", toast.OfferLabel);
        toast.ActCommand.Execute(null);
        UntilListedIn(shell, "github", "Work");

        Assert.Equal(Folder(shell, "Work"), shell.SelectedSidebarRow);
        Assert.Contains("github", Items(shell).Rows.Select(row => row.Title));
        Assert.Empty(shell.Toasts.Shown);
    }

    /// <summary>The moved items leave a list that no longer holds them at once, and a toast says where they went, with Undo.</summary>
    [Fact]
    public void Several_chosen_items_move_to_a_folder_in_one_save_and_Undo_moves_each_back()
    {
        using var shell = Shell();
        var entries = Items(shell);
        var github = entries.Rows.Single(row => row.Title == "github");
        var gmail = entries.Rows.Single(row => row.Title == "gmail");
        entries.Selected = github;
        entries.Chosen = [github, gmail];

        Assert.Contains(entries.MoveChoices, choice => choice.Name == "Work / AWS");
        Assert.Equal("Move 2 items to Work / AWS", shell.DropCaption(Folder(shell, "Work / AWS")));

        shell.DropOnAsync(Folder(shell, "Work / AWS")).Finish();

        Assert.Null(entries.Error);
        Assert.Null(entries.Notice);
        var toast = Assert.Single(shell.Toasts.Shown);
        Assert.Equal("Moved 2 items to Work / AWS.", toast.Message);
        Assert.Equal("Undo", toast.OfferLabel);
        Assert.NotNull(_session.Unlocked!.Find(new EntryName("Work/AWS", "github")));
        Assert.NotNull(_session.Unlocked.Find(new EntryName("Work/AWS", "gmail")));
        Assert.Equal("3", Folder(shell, "Work / AWS").Count);

        // Every item stays listed, so the selected one is still selected where it now is.
        Assert.Equal("github", entries.Selected?.Title);
        Assert.Equal("Work/AWS", entries.Selected?.GroupPath);

        toast.ActCommand.Execute(null);
        UntilListedIn(shell, "github", "Work");

        Assert.NotNull(_session.Unlocked.Find(new EntryName("Work", "github")));
        Assert.NotNull(_session.Unlocked.Find(new EntryName(string.Empty, "gmail")));
    }

    /// <summary>The notice's Undo of a move takes the item out of the folder in view, and an edit of it stays open, typed in or not.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Undo_of_a_move_leaves_an_edit_of_the_moved_item_open(bool typed)
    {
        using var shell = Shell();
        var entries = Items(shell);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        entries.Chosen = [entries.Selected];
        Assert.True(entries.MoveChosenAsync("Work/AWS").Finish());
        shell.SelectedSidebarRow = Folder(shell, "Work / AWS");
        entries = Items(shell);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        var detail = entries.Detail!;
        detail.EditCommand.Press();

        if (typed)
        {
            detail.DraftUsername = "half-typed";
        }

        Assert.Single(shell.Toasts.Shown).ActCommand.Execute(null);
        Eventually.Holds(() => shell.Toasts.Shown.Any(toast => toast.Message == EntriesViewModel.UndoneBesideForm), TimeSpan.FromSeconds(30), "Undo never said it was done");

        Assert.NotNull(_session.Unlocked!.Find(new EntryName("Work", "github")));
        Assert.Same(detail, Items(shell).Detail);
        Assert.True(detail.IsEditing);
        Assert.Equal(typed ? "half-typed" : "me", detail.DraftUsername);
        Assert.Equal("1", Folder(shell, "Work").Count);
    }

    /// <summary>Undo of a move puts back every item or none: one item's old folder gone since leaves both where the move put them, and says so.</summary>
    [Fact]
    public void Undoing_a_move_one_item_cannot_return_from_moves_none_back()
    {
        Assert.Equal(GroupOutcome.Created, _session.Unlocked!.CreateGroup(string.Empty, "Solo", out _));
        _session.Unlocked.AddEntry(new VaultEntry { Title = "note", Notes = "n", GroupPath = "Solo" });
        Assert.Equal(GroupOutcome.Created, _session.Unlocked.CreateGroup(string.Empty, "Personal", out _));
        using var shell = Shell();
        var entries = Items(shell);
        var note = entries.Rows.Single(row => row.Title == "note");
        var gmail = entries.Rows.Single(row => row.Title == "gmail");
        entries.Selected = gmail;
        entries.Chosen = [gmail, note];
        Assert.True(entries.MoveChosenAsync("Personal").Finish());

        // An empty folder's deletion touches no item, so the move's Undo is still offered.
        Assert.Equal(GroupOutcome.Deleted, _session.Unlocked.DeleteGroup("Solo"));
        Assert.True(entries.CanUndo);
        entries.UndoCommand.Press();

        Assert.NotNull(entries.Error);
        Assert.NotNull(_session.Unlocked.Find(new EntryName("Personal", "gmail")));
        Assert.NotNull(_session.Unlocked.Find(new EntryName("Personal", "note")));
    }

    /// <summary>Move to folder's New folder… with a name keypaste keeps for itself, in any case, is refused under the field and moves nothing.</summary>
    [Fact]
    public void New_folder_for_a_move_refuses_a_reserved_name_and_moves_nothing()
    {
        using var shell = Shell();
        var entries = Items(shell);
        entries.Selected = entries.Rows.Single(row => row.Title == "gmail");

        entries.NewFolderForChosenItemsCommand.Execute(null);
        shell.FolderPrompt!.Name = ".Keypaste";
        shell.FolderPrompt.ConfirmCommand.Press();

        Assert.NotNull(shell.FolderPrompt?.Problem);
        Assert.DoesNotContain(_session.Unlocked!.ReadGroupPaths(includeReserved: true), path => path.Equals(".Keypaste", StringComparison.Ordinal));
        Assert.NotNull(_session.Unlocked.Find(new EntryName(string.Empty, "gmail")));
    }

    [Fact]
    public void A_move_a_name_in_the_folder_refuses_moves_nothing()
    {
        Assert.True(_session.Unlocked!.CreateGroup(string.Empty, "Personal", out _) == GroupOutcome.Created);
        _session.Unlocked.AddEntry(new VaultEntry { Title = "github", Password = "other", GroupPath = "Personal" });
        using var shell = Shell();
        var entries = Items(shell);
        var github = entries.Rows.Single(row => row is { Title: "github", GroupPath: "Work" });
        var gmail = entries.Rows.Single(row => row.Title == "gmail");
        entries.Selected = gmail;
        entries.Chosen = [gmail, github];

        Assert.False(entries.MoveChosenAsync("Personal").Finish());

        Assert.NotNull(entries.Error);
        Assert.NotNull(_session.Unlocked.Find(new EntryName(string.Empty, "gmail")));
        Assert.NotNull(_session.Unlocked.Find(new EntryName("Work", "github")));
    }

    [Fact]
    public void Items_of_two_vaults_cannot_move_to_one_folder()
    {
        using var shell = Shell();
        using var other = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        var entries = Items(shell);
        var gmail = entries.Rows.Single(row => row.Title == "gmail");
        entries.Selected = gmail;
        entries.Chosen = [gmail, gmail with { Uuid = gmail.Uuid, Vault = other }];

        Assert.Null(entries.ChosenVault);
        Assert.False(entries.MoveChosenAsync("Work").Finish());
        Assert.Null(shell.DropCaption(Folder(shell, "Work")));
    }

    [Fact]
    public void New_folder_makes_a_top_level_folder_and_rename_and_delete_ask_and_act_on_the_group_alone()
    {
        using var shell = Shell();
        var vault = shell.VaultInView;

        shell.NewFolder(vault);
        var prompt = shell.FolderPrompt!;
        prompt.Name = "Shared/Team";
        prompt.ConfirmCommand.Press();
        Assert.NotNull(prompt.Problem);

        prompt.Name = "Archive";
        prompt.ConfirmCommand.Press();
        Assert.Null(shell.FolderPrompt);
        Assert.Equal(string.Empty, Folder(shell, "Archive").Count);
        Assert.Contains("Archive", _session.Unlocked!.ReadGroupPaths());

        shell.RenameFolder(Folder(shell, "Work / AWS"));
        Assert.Equal("AWS", shell.FolderPrompt!.Name);
        shell.FolderPrompt.Name = "Cloud";
        shell.FolderPrompt.ConfirmCommand.Press();
        Assert.NotNull(_session.Unlocked.Find(new EntryName("Work/Cloud", "console")));
        Assert.Contains(shell.SidebarRows.OfType<FolderRow>(), row => row.Name == "Work / Cloud");

        shell.DeleteFolder(Folder(shell, "Work"));
        var asked = shell.FolderPrompt!;
        Assert.True(asked.IsDanger);
        Assert.Contains("Work / Cloud", asked.Detail, StringComparison.Ordinal);
        Assert.Contains("2 items", asked.Detail, StringComparison.Ordinal);
        Assert.NotNull(_session.Unlocked.Find(new EntryName("Work", "github")));

        asked.ConfirmCommand.Press();

        Assert.Null(_session.Unlocked.Find(new EntryName("Work", "github")));
        Assert.Contains(_session.Unlocked.ReadRecycled(), row => row.Title == "github");
        Assert.DoesNotContain(shell.SidebarRows.OfType<FolderRow>(), row => row.Name.StartsWith("Work", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deleting_a_folder_during_a_save_says_what_the_folder_holds_now()
    {
        _session.Unlocked!.CreateGroup(string.Empty, "Archive", out _);
        _session.Unlocked.Save();
        using var shell = Shell();
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var saving = _session.WriteAsync(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "old", Password = "made-up", GroupPath = "Archive" });
                reached.Set();
                release.Wait(TimeSpan.FromSeconds(20));
                return true;
            },
            added => added);
        Assert.True(reached.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the edit never ran");

        shell.DeleteFolder(Folder(shell, "Archive"));

        Assert.Equal(UseText.DeletingFolder(1, 0, string.Empty), shell.FolderPrompt!.Detail);
        release.Set();
        await saving;
    }

    [Fact]
    public async Task Deleting_a_folder_that_a_save_filled_after_the_question_asks_again()
    {
        _session.Unlocked!.CreateGroup(string.Empty, "Archive", out _);
        _session.Unlocked.Save();
        using var shell = Shell();
        using var release = new ManualResetEventSlim();
        var filling = _session.WriteAsync(
            vault =>
            {
                release.Wait(TimeSpan.FromSeconds(20));
                vault.AddEntry(new VaultEntry { Title = "old", Password = "made-up", GroupPath = "Archive" });
                return true;
            },
            added => added);
        shell.DeleteFolder(Folder(shell, "Archive"));
        Assert.Equal(UseText.DeletingFolder(0, 0, string.Empty), shell.FolderPrompt!.Detail);

        var deleting = shell.FolderPrompt.ConfirmCommand.ExecuteAsync(null);
        release.Set();
        await filling;
        await deleting;

        Assert.NotNull(_session.Unlocked.Find(new EntryName("Archive", "old")));
        Assert.Equal(UseText.DeletingFolder(1, 0, string.Empty), shell.FolderPrompt?.Detail);

        await shell.FolderPrompt!.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(shell.FolderPrompt);
        Assert.Contains(_session.Unlocked.ReadRecycled(), row => row.Title == "old");
    }

    /// <summary>Another KeePass program can keep the recycle bin inside a folder, which is no name keypaste keeps for itself.</summary>
    [Fact]
    public void A_folder_that_holds_the_vaults_Trash_says_so_instead_of_being_deleted()
    {
        _session.Lock(VaultLockReason.Manual);
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.RemoveEntry(new EntryName(string.Empty, "gmail"), out _);
            vault.Save();
        }

        ForeignEdit.MoveRecycleBinInto(_fixture.Path_, TempVault.Password, "Work");
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        using var shell = Shell();

        shell.DeleteFolder(Folder(shell, "Work"));
        shell.FolderPrompt!.ConfirmCommand.Press();

        Assert.Equal("This folder holds the vault's Trash, so it can't be deleted.", shell.FolderPrompt?.Problem);
        Assert.NotNull(_session.Unlocked!.Find(new EntryName("Work", "github")));
        Assert.Contains(_session.Unlocked.ReadRecycled(), row => row.Title == "gmail");
    }

    [Fact]
    public void A_smart_group_is_saved_in_the_vault_lists_what_meets_every_condition_and_counts_it()
    {
        using var shell = Shell();

        shell.BeginSmartGroup(shell.VaultInView, null);
        var editor = shell.SmartGroupEditor!;
        editor.Name = "Work logins";
        editor.Conditions[0].Value = "work";
        Assert.Equal("1 item matches", editor.MatchCount);
        editor.AddConditionCommand.Execute(null);
        editor.Conditions[1].Value = "github";
        editor.SaveCommand.Press();

        Assert.Null(shell.SmartGroupEditor);
        var saved = Assert.Single(_session.Unlocked!.ReadSmartGroups());
        Assert.Equal("Work logins", saved.Name);
        var row = shell.SavedSearches.Single();
        Assert.Equal("1", row.Count);
        Assert.Equal("Work logins", Items(shell).ListTitle);
        Assert.Equal(shell.Place(ItemPlace.All), shell.SelectedSidebarRow);
        Assert.Equal(["github"], Items(shell).Rows.Select(listed => listed.Title));

        shell.DeleteSmartGroupAsync(row.Vault, row.Group).Finish();

        Assert.Empty(_session.Unlocked.ReadSmartGroups());
        Assert.Empty(shell.SavedSearches);
    }

    [Fact]
    public void A_smart_group_without_a_name_or_value_is_refused_and_nothing_is_written()
    {
        using var shell = Shell();

        shell.BeginSmartGroup(shell.VaultInView, null);
        shell.SmartGroupEditor!.SaveCommand.Press();

        Assert.NotNull(shell.SmartGroupEditor.Problem);
        Assert.Empty(_session.Unlocked!.ReadSmartGroups());
    }

    private const string _forgottenFailure = "a save nothing waited for failed";

    /// <summary>A save the window does not wait for that fails says so in a toast, and its failure is observed there rather than raised again as unobserved (D.6).</summary>
    [Fact]
    public void A_save_nothing_waits_for_that_fails_says_so_once()
    {
        using var shell = Shell();
        var unobserved = 0;

        void Count(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.InnerExceptions.Any(inner => inner.Message == _forgottenFailure))
            {
                Interlocked.Increment(ref unobserved);
            }
        }

        TaskScheduler.UnobservedTaskException += Count;

        try
        {
            ForgetAFailure(shell);
            Eventually.Holds(
                () => shell.Toasts.Shown.Any(toast => toast.Message == Resources.Strings.ThatCouldntBeSavedTryAgain),
                TimeSpan.FromSeconds(20),
                "the failure was never shown");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Count;
        }
    }

    // Not inlined, so the failed task is unreachable once it returns and a collection would finalize it.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ForgetAFailure(ShellViewModel shell) => shell.Forget(Task.FromException(new InvalidOperationException(_forgottenFailure)));

    [Fact]
    public void An_imported_Favorite_tag_counts_as_a_favorite_and_the_star_takes_it_off()
    {
        using var shell = Shell();
        var favorites = shell.SidebarRows.OfType<PlaceRow>().Single(row => row.IsTop && row.Place == ItemPlace.Favorites);
        Assert.Equal("1", favorites.Count);

        var entries = Items(shell);
        entries.Selected = entries.Rows.Single(row => row.Title == "gmail");
        Assert.True(entries.Selected!.IsFavorite);
        Assert.True(entries.Detail!.IsFavorite);

        entries.Detail.ToggleFavoriteCommand.Press();

        Assert.DoesNotContain(_session.Unlocked!.Tags(new EntryName(string.Empty, "gmail"))!, Favorites.IsFavoriteTag);
    }

    [Fact]
    public void Group_by_folder_names_sections_as_the_sidebar_names_folders()
    {
        using var shell = Shell();
        var entries = Items(shell);

        entries.GroupByCommand.Execute(ListGrouping.Folder);

        var titles = entries.ListedRows.OfType<ListSection>().Select(section => section.Title).ToList();
        Assert.Equal(shell.SidebarRows.OfType<FolderRow>().Select(row => row.Name), titles.Intersect(shell.SidebarRows.OfType<FolderRow>().Select(row => row.Name)));
    }
}
