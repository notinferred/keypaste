using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class ItemDraftTests
{
    private static readonly EntryName _github = new(string.Empty, "github");

    private static EntryDetailViewModel OpenEdit(RenderedShell shell)
    {
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        shell.Settle();
        return detail;
    }

    /// <summary>An edit that ends while its item stays open keeps nothing typed in it, in the form or in its boxes, whether it was discarded or saved.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task An_edit_that_ends_keeps_nothing_typed_in_it(bool saves) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-edit-ends-");
        var detail = OpenEdit(shell);

        // A new title would open the renamed item in a pane of its own.
        TextBox[] boxes = [.. (saves ? new[] { "DraftUsername", "DraftUrl" } : ["DraftTitle", "DraftUsername", "DraftUrl"]).Select(name => shell.Named<Control>(name).GetSelfAndVisualDescendants().OfType<TextBox>().First())];

        foreach (var box in boxes)
        {
            box.Focus();
            box.SelectAll();
            WindowInput.Type(shell.Window, "typed");
        }

        Assert.Equal((saves ? "github" : "typed", "typed", "typed"), (detail.DraftTitle, detail.DraftUsername, detail.DraftUrl));
        Assert.Contains(detail.Username, detail.UsedUsernames);
        Assert.Contains("typed", Suggesting());

        if (saves)
        {
            await detail.SaveCommand.ExecuteAsync(null);
        }
        else
        {
            detail.CancelCommand.Press();
        }

        shell.Settle();
        Assert.False(detail.IsEditing);
        Assert.Same(detail, shell.Shell.EntriesInView!.Detail);
        Assert.Equal((string.Empty, string.Empty, string.Empty), (detail.DraftTitle, detail.DraftUsername, detail.DraftUrl));
        Assert.Empty(detail.UsedUsernames);
        Assert.Equal(string.Empty, Suggesting());
        Assert.All(boxes, box => Assert.Equal((string.Empty, false), (box.Text ?? string.Empty, box.CanUndo)));

        detail.EditCommand.Press();
        shell.Settle();
        Assert.Equal((detail.Title, detail.Username, detail.Url), (detail.DraftTitle, detail.DraftUsername, detail.DraftUrl));

        // The text the suggestions were last looked up for, which they keep beside the usernames they offer.
        string Suggesting()
        {
            const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var suggestions = typeof(EntryDetailViewModel).GetField("_usernames", own)!.GetValue(detail)!;
            return suggestions.GetType().GetField("_matchedText", own)!.GetValue(suggestions) as string ?? string.Empty;
        }
    });

    /// <summary>Undo in an edit opened again brings back nothing of the edit discarded before it, a box emptied before Cancel included.</summary>
    [Theory]
    [InlineData("DraftTitle")]
    [InlineData("DraftUsername")]
    [InlineData("DraftUrl")]
    public Task Undo_in_an_edit_opened_again_brings_back_nothing_discarded(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-undo-", vault => vault.AddEntry(new VaultEntry { Title = "bare", Password = "b-secret" }));
        var entries = shell.Show<EntriesViewModel>(Navigation.DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "bare");
        shell.Settle();
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        var box = shell.Named<Control>(name).GetSelfAndVisualDescendants().OfType<TextBox>().First();
        box.Focus();
        box.SelectAll();
        WindowInput.Type(shell.Window, "typed");
        box.SelectAll();
        shell.Window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Backspace, Avalonia.Input.RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(string.Empty, box.Text ?? string.Empty);
        detail.CancelCommand.Press();
        shell.Settle();

        detail.EditCommand.Press();
        shell.Settle();
        box = shell.Named<Control>(name).GetSelfAndVisualDescendants().OfType<TextBox>().First();
        box.Focus();

        for (var step = 0; step < 4; step++)
        {
            box.Undo();
            Assert.DoesNotContain("typed", box.Text ?? string.Empty, StringComparison.Ordinal);
        }
    });

    [Fact]
    public Task A_queued_save_keeps_the_edit_still_until_it_finishes() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        var password = shell.Named<SecretEditor>("ReplacementPassword");
        Assert.True(password.Focus());
        detail.NewPassword.Type('a');
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(5);
        var holding = shell.Session.WritingAsync(() =>
        {
            held.Set();
            release.Wait(timeout, TestContext.Current.CancellationToken);
            return false;
        });
        Assert.True(held.Wait(timeout, TestContext.Current.CancellationToken));
        var saving = detail.SaveCommand.ExecuteAsync(null);
        try
        {
            Assert.True(detail.IsSaving);
            Assert.False(release.IsSet);
            Assert.False(password.IsEffectivelyEnabled);
            Assert.False(shell.Named<TextBox>("DraftTitle").IsEffectivelyEnabled);
            Assert.False(shell.Named<Button>("CancelEdit").IsEffectivelyEnabled);
            Assert.False(detail.CancelCommand.CanExecute(null));
            Assert.False(detail.SaveCommand.CanExecute(null));
            shell.Window.KeyTextInput("z");
            Assert.Equal(RenderedShell.Current + "a", detail.NewPassword.Compose());
            Assert.False(holding.IsCompleted);
        }
        finally
        {
            release.Set();
            holding.Finish();
            saving.Finish();
        }

        shell.Settle();
        Assert.False(detail.IsEditing);
        Assert.Equal(RenderedShell.Current + "a", shell.Session.Unlocked!.Find(_github)!.Password);
    });

    [Theory]
    [InlineData("ChecksChoice")]
    [InlineData("BrowserFillChoice")]
    public Task Mark_changes_keep_the_visible_custom_draft(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        var row = detail.EditorOf("API_TOKEN");
        row.Value.Type('x');
        var expected = row.Value.Compose();
        var mark = shell.Named<ComboBox>(name);
        Assert.True(mark.IsEffectivelyEnabled);
        mark.SelectedIndex = 1;
        shell.Settle();
        Assert.True(detail.IsEditing);
        Assert.Equal(1, mark.SelectedIndex);
        Assert.Same(row, detail.Fields.Single(field => field.Name == "API_TOKEN").Editor);
        var editor = shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(input => input.IsEffectivelyVisible && input.DataContext == row);
        Assert.Equal(expected, row.Value.Compose());
        Assert.True(editor.IsEffectivelyEnabled);
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.Equal(expected, shell.Session.Unlocked!.ReadField(_github, "API_TOKEN"));
    });

    [Fact]
    public Task A_removed_field_has_no_interactive_editor() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        var row = detail.EditorOf("API_TOKEN");
        row.RemoveCommand.Press();
        shell.Settle();
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<SecretEditor>(),
            control => control.IsEffectivelyVisible && control.DataContext == row);
        Assert.True(row.Value.IsZeroed);
        detail.CancelCommand.Press();
        shell.Settle();
        Assert.True(ItemEditTests.FieldRowOf(shell, "API_TOKEN").IsEffectivelyVisible);
    });

    [Fact]
    public Task The_visible_fields_follow_the_order_that_Save_will_write() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        var token = detail.EditorOf("API_TOKEN");
        var region = detail.EditorOf("Region");
        token.MoveDownCommand.Press();
        shell.Settle();
        Assert.True(detail.EditedFields.IndexOf(token) > detail.EditedFields.IndexOf(region));
        double At(EditedFieldRow row) => shell.Window.GetVisualDescendants().OfType<TextBox>()
            .Single(box => box.Name == "EditedFieldName" && box.IsEffectivelyVisible && box.DataContext == row)
            .TranslatePoint(default, shell.Window)!.Value.Y;
        Assert.True(At(token) > At(region), "The editor still displays the old order.");
        detail.AddEditedFieldCommand.Press();
        var added = detail.EditedFields[^1];
        added.Name = "Another";
        added.Value.Type('z');
        added.MoveUpCommand.Press();
        shell.Settle();
        Assert.True(At(region) < At(added) && At(added) < At(token));
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.Equal(["Region", "Another", "API_TOKEN"], shell.Session.Unlocked!.Fields(_github)!.Select(field => field.Name));
    });

    [Fact]
    public Task Save_includes_a_tag_that_is_still_in_the_box() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        detail.DraftTag = "work";
        Assert.NotNull(detail.UnsavedDraft);
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.False(detail.IsEditing);
        Assert.Contains("work", shell.Session.Unlocked!.Tags(_github)!);
    });

    [Fact]
    public Task The_header_can_open_another_edit_after_cancel_and_save() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.OpenPane();

        foreach (var close in new[] { "CancelEdit", "SaveEdit", "CancelEdit" })
        {
            var detail = shell.Shell.EntriesInView!.Detail!;
            var edit = shell.Named<Button>("EditItem");
            Assert.True(edit.IsEffectivelyVisible);
            Assert.True(edit.IsEffectivelyEnabled);
            shell.Tap(edit);
            shell.Settle();
            Assert.True(detail.IsEditing);
            detail.DraftUsername += "x";
            shell.Tap(shell.Named<Button>(close));
            shell.Settle();
            Assert.False(detail.IsEditing);
        }
    });

    [Fact]
    public Task A_kind_that_hides_the_draft_waits_for_confirmation() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        var list = shell.Shell.EntriesInView!;
        detail.NewNotes.Type('x');
        list.ChooseKindCommand.Press(ItemPlace.Logins);
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.True(detail.IsEditing);
        list.ChooseKindCommand.Press(ItemPlace.Cards);
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        Assert.Equal(ItemPlace.Logins, list.Kind);
        Assert.Same(detail, list.Detail);
        Assert.True(detail.NewNotes.HasValue);
        list.ChooseKindCommand.Press(ItemPlace.Cards);
        shell.Shell.ConfirmDiscardCommand.Press();
        shell.Settle();
        Assert.True(detail.NewNotes.IsZeroed);
        Assert.Equal(ItemPlace.Cards, list.Kind);
        Assert.Null(list.Detail);
    });

    [Fact]
    public Task Choosing_a_folder_leaves_the_search_only_when_the_edit_is_discarded() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-draft-", vault => vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "box" }));
        var bar = shell.Shell.SearchBar;
        bar.Run("github");
        shell.Settle();
        var detail = shell.Shell.EntriesInView!.Detail!;
        detail.EditCommand.Press();
        detail.NewNotes.Type('x');
        var work = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        var nav = shell.Named<ListBox>("Nav");
        shell.Frame();

        shell.Tap(Assert.IsType<ListBoxItem>(nav.ContainerFromItem(work)));
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        shell.Settle();
        Assert.True(detail.NewNotes.HasValue);
        Assert.Equal("github", bar.Query);
        Assert.Equal("github", shell.Shell.Search);

        shell.Tap(Assert.IsType<ListBoxItem>(nav.ContainerFromItem(work)));
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.ConfirmDiscardCommand.Press();
        shell.Settle();
        Assert.True(detail.NewNotes.IsZeroed);
        Assert.False(bar.HasSearch);
        Assert.Equal(["box"], shell.Shell.EntriesInView!.Rows.Select(row => row.Title));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_search_that_rebuilds_the_list_waits_for_confirmation(bool clear) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(secondVault: "second");
        shell.OpenPane();
        var bar = shell.Shell.SearchBar;
        var original = clear ? SearchScope.AllVaults : SearchScope.ThisVault;
        bar.ChooseScopeCommand.Press(original);
        bar.Run("github");
        shell.Settle();
        var detail = shell.Shell.EntriesInView!.Detail!;
        detail.EditCommand.Press();
        detail.NewNotes.Type('x');
        void Change()
        {
            if (clear)
            {
                bar.Clear();
            }
            else
            {
                bar.ChooseScopeCommand.Press(SearchScope.AllVaults);
            }
        }

        Change();
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        Assert.Same(detail, shell.Shell.EntriesInView!.Detail);
        Assert.True(detail.NewNotes.HasValue);
        Assert.Equal(original, bar.Scope);
        Assert.Equal("github", bar.Query);
        Assert.Equal("github", shell.Shell.Search);

        Change();
        shell.Shell.ConfirmDiscardCommand.Press();
        shell.Settle();
        Assert.True(detail.NewNotes.IsZeroed);
        Assert.Equal(clear ? string.Empty : "github", shell.Shell.Search);
        Assert.Equal(!clear, shell.Shell.EntriesInView!.ListsSeveralVaults);
    });

    [Theory]
    [InlineData("Edit")]
    [InlineData("Generated")]
    [InlineData("Checks")]
    [InlineData("Browser")]
    public Task A_queued_change_cannot_land_after_the_same_file_is_unlocked_again(string choice) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault =>
        {
            if (choice == "Generated")
            {
                vault.AddTag(_github, ItemKinds.CardTag);
            }
        });
        var detail = OpenEdit(shell);
        var path = shell.Session.VaultPath!;
        var original = detail.Exclusions;
        if (choice == "Edit")
        {
            detail.NewPassword.Type('x');
        }
        else if (choice == "Generated")
        {
            var number = detail.EmptyTemplateRows.Single(field => field.Name == KindFieldNames.Number).Editor!;
            number.GenerateCommand.Press();
            detail.GeneratorPopover!.UseCommand.Press();
            shell.Settle();
            Assert.True(number.Value.IsGenerated);
            Assert.Null(detail.UnsavedDraft);
        }

        List<DroppedEdit> lost = [];
        shell.Session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        var holding = shell.Session.WritingAsync(() =>
        {
            held.Set();
            release.Wait(timeout, TestContext.Current.CancellationToken);
            return false;
        });
        Assert.True(held.Wait(timeout, TestContext.Current.CancellationToken));
        var saving = choice switch
        {
            "Checks" => detail.ToggleChecksCommand.ExecuteAsync(null),
            "Browser" => detail.ToggleBrowserFillCommand.ExecuteAsync(null),
            _ => detail.SaveCommand.ExecuteAsync(null),
        };
        try
        {
            Assert.True(detail.IsSaving);
            shell.Session.Lock(VaultLockReason.Manual);
            Assert.False(shell.Session.IsUnlocked);
            // Drain waits for writes. Keep the first writer blocked while the lock closes the pane.
            Dispatcher.UIThread.RunJobs();
            Assert.True(detail.NewPassword.IsZeroed);
            using var master = TempVault.Secret(RenderedShell.Master);
            Assert.Equal(UnlockOutcome.Opened, shell.Session.TryUnlock(path, master.Value));
            Assert.False(holding.IsCompleted);
        }
        finally
        {
            release.Set();
            holding.Finish();
            saving.Finish();
        }

        Assert.Equal(RenderedShell.Current, shell.Session.Unlocked!.Find(_github)!.Password);
        Assert.Equal(original, shell.Session.Unlocked.ReadExclusions(_github));
        Assert.True(detail.NewPassword.IsZeroed);
        Assert.Equal("github", Assert.Single(lost).Item);
        Assert.Null(shell.EditDroppedByLock);
        if (choice == "Generated")
        {
            Assert.Null(shell.Session.Unlocked.ReadField(_github, KindFieldNames.Number));
        }
    });

    [Fact]
    public Task A_kind_that_unpins_a_renamed_result_asks_before_losing_its_next_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var first = OpenEdit(shell);
        first.DraftTitle = "unique-first-title";
        first.SaveCommand.Press();
        shell.Settle();
        shell.Shell.SearchBar.Run("unique-first-title");
        shell.Settle();
        var list = shell.Shell.EntriesInView!;
        var detail = list.Detail!;
        detail.EditCommand.Press();
        detail.DraftTitle = "renamed";
        detail.SaveCommand.Press();
        shell.Settle();
        var pinned = list.Detail!;
        Assert.Equal("renamed", pinned.Title);
        pinned.EditCommand.Press();
        pinned.NewNotes.Type('x');
        list.ChooseKindCommand.Press(ItemPlace.Logins);
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        Assert.Same(pinned, list.Detail);
        Assert.True(pinned.NewNotes.HasValue);
        list.ChooseKindCommand.Press(ItemPlace.Logins);
        shell.Shell.ConfirmDiscardCommand.Press();
        shell.Settle();
        Assert.True(pinned.NewNotes.IsZeroed);
        Assert.Null(list.Detail);
    });

    [Fact]
    public Task Switching_back_to_secret_shows_the_replacement_that_will_be_saved() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        var row = detail.EditorOf("API_TOKEN");
        row.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        row.Text = "replacement";
        row.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        shell.Settle();
        Assert.True(row.TakesSecret);
        Assert.Equal("replacement", row.Value.Compose());
        Assert.Empty(row.Text);
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.Equal("replacement", shell.Session.Unlocked!.ReadField(_github, "API_TOKEN"));
    });

    [Fact]
    public Task Switching_back_to_text_never_saves_a_hidden_replacement_in_the_clear() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault => vault.AddField(_github, new FieldWrite("Zone", "east", Protect: false, Type: FieldType.Text)));
        var detail = OpenEdit(shell);
        var row = detail.EditorOf("Zone");
        var original = row.Text;
        Assert.Equal(FieldType.Text, row.Type);
        Assert.Equal("east", original);
        row.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        row.Value.Replace("hidden change");
        row.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        shell.Settle();
        Assert.DoesNotContain("hidden change", row.Text, StringComparison.Ordinal);
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.True(detail.IsEditing);
        Assert.Equal(row.ValueProblem(), shell.Shell.EntriesInView!.Error);
        Assert.Equal(original, shell.Session.Unlocked!.ReadField(_github, "Zone"));
        row.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        Assert.Equal("hidden change", row.Value.Compose());
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.Equal("hidden change", shell.Session.Unlocked!.ReadField(_github, "Zone"));
        Assert.True(row.Value.IsZeroed);
    });
}
