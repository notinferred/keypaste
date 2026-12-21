using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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

namespace Keypaste.Desktop.Tests.Views;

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

    [Fact]
    public Task A_queued_edit_cannot_land_after_the_same_file_is_unlocked_again() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenEdit(shell);
        var path = shell.Session.VaultPath!;
        detail.NewPassword.Type('x');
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
        var saving = detail.SaveCommand.ExecuteAsync(null);
        try
        {
            Assert.True(detail.IsSaving);
            shell.Session.Lock(VaultLockReason.Manual);
            Assert.False(shell.Session.IsUnlocked);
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
        Assert.True(detail.NewPassword.IsZeroed);
    });
}
