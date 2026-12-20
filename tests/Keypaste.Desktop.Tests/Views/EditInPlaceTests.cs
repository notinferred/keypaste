using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// A field edited in place, as a person drives it in the real shell: a click edits that one field, Return or clicking away keeps it and
/// saves at once, Esc restores what the item holds, and the rest of the item stays as it shows.
/// </summary>
[Trait("Level", "UI")]
public sealed class EditInPlaceTests
{
    private static readonly EntryName _github = new(string.Empty, "github");

    [Fact]
    public Task A_click_edits_that_field_alone_and_Return_saves_it_at_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-one-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);

        shell.Tap(shell.Named<SelectableValueText>("UsernameText"));

        Assert.True(entries.Detail!.IsEditingUsername, "a click on the username did not edit it");
        var box = shell.Named<UsernameBox>("DraftUsername");
        Assert.True(box.IsEffectivelyVisible);
        Assert.True(box.IsKeyboardFocusWithin, "the click that started the edit left the keyboard elsewhere");
        Assert.False(shell.Named<Control>("PasswordEditor").IsEffectivelyVisible, "another field turned into an input too");
        Assert.True(shell.Named<Control>("CurrentPassword").IsEffectivelyVisible, "the password stopped showing while the username was edited");

        WindowInput.Backspace(shell.Window, 2);
        WindowInput.Type(shell.Window, "maya");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.False(entries.Detail!.IsEditingPart, $"Return did not keep the edit: {entries.Error}");
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("maya", file.Find(_github)!.Username);
        Assert.Equal(RenderedShell.Current, file.Find(_github)!.Password);
        Assert.Equal(revisions + 1, file.ReadHistory(_github)!.Count);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Add_tag_keeps_the_editor_when_the_closing_menu_returns_focus_to_its_button(bool beforeClose) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tag-menu-focus-");
        var entries = OpenGithub(shell);
        var button = shell.Named<Button>("EntryMenu");
        var (menu, _) = shell.OpenMenu("EntryMenu");

        var item = Menus.Item(menu, "AddTagFromPane");
        if (beforeClose)
        {
            Assert.True(item.Focus());
            item.Command!.Execute(item.CommandParameter);
            Assert.True(item.IsFocused);
            Assert.True(menu.IsOpen);
        }
        else
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
        }

        // Return focus before the queued layout pass has given the tag box a chance to take it.
        Assert.True(entries.Detail!.IsEditingTags);
        Assert.True(button.Focus());
        Assert.True(button.IsFocused);
        Assert.True(shell.Window.IsActive);
        if (beforeClose)
        {
            menu.Hide();
        }

        shell.Settle();

        Assert.False(menu.IsOpen);
        Assert.True(entries.Detail.IsEditingTags, "Returning focus to the menu button ended the tag edit.");
        Assert.True(shell.Named<AutoCompleteBox>("EditTag").IsKeyboardFocusWithin);

        WindowInput.Type(shell.Window, "work");
        WindowInput.Enter(shell.Window);
        if (beforeClose)
        {
            shell.Window.FocusManager!.Focus(null);
            Assert.Null(shell.Window.FocusManager.GetFocusedElement());
        }

        Assert.True(button.Focus(NavigationMethod.Tab));
        shell.Settle();

        Assert.False(entries.Detail.IsEditingPart);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Contains("work", file.Tags(_github)!);
    });

    /// <summary>An item with no tags shows no Tags row, as drawn (A11); the item menu's Add tag opens the row to type the first.</summary>
    /// <summary>Add tag clicked in the item's menu leaves the tags open to type once the menu has faded and closed.</summary>
    [Fact]
    public Task Add_tag_clicked_in_the_item_menu_stays_open_to_type() => HeadlessSession.On(() =>
    {
        using var motion = new DrivenMenuMotion(reduced: false);
        using var shell = new RenderedShell("keypaste-edit-menu-tag-");
        var entries = OpenGithub(shell);

        var (menu, drawn) = shell.OpenMenu("EntryMenu");
        motion.Advance(MenuMotion.Entering);
        WindowInput.Tap(drawn, Menus.Rows(menu).Single(row => row.Name == "AddTagFromPane"));
        RenderedShell.Drain();
        motion.Advance(MenuMotion.Leaving);
        shell.Settle();

        Assert.False(menu.IsOpen);
        Assert.True(entries.Detail!.IsEditingTags, "the tags closed again once the menu had closed");
        var focused = shell.Window.FocusManager?.GetFocusedElement() as Control;
        Assert.True(shell.Named<AutoCompleteBox>("EditTag").IsKeyboardFocusWithin, $"the keyboard went to {focused?.Name ?? focused?.ToString()}, not the tag box");
    });

    [Fact]
    public Task An_item_with_no_tags_shows_no_Tags_row_and_Add_tag_starts_the_first() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-first-tag-");
        var entries = OpenGithub(shell);

        Assert.False(shell.Named<Control>("TagsRow").IsEffectivelyVisible, "an item with no tags showed a Tags row");
        // What the item menu's Add tag runs.
        entries.Detail!.EditPartCommand.Press(ItemParts.Tags);
        shell.Settle();
        Assert.True(entries.Detail!.IsEditingTags, "Add tag did not edit the tags");
        Assert.True(shell.Named<Control>("TagsRow").IsEffectivelyVisible, "Add tag did not show the Tags row");

        shell.Named<AutoCompleteBox>("EditTag").GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        WindowInput.Type(shell.Window, "work");
        WindowInput.Enter(shell.Window);
        shell.Tap(shell.Named<TextBlock>("EditHint"));
        shell.Settle();

        Assert.False(entries.Detail!.IsEditingPart, $"clicking away did not keep the tags: {entries.Error}");
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Contains("work", file.Tags(_github)!);
    });

    [Fact]
    public Task Esc_restores_what_the_item_holds_and_writes_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-esc-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);

        shell.Tap(shell.Named<RevealedValue>("CurrentPassword"));
        Assert.True(entries.Detail!.IsEditingPassword);
        WindowInput.Type(shell.Window, "-typed");
        WindowInput.Escape(shell.Window);

        Assert.False(entries.Detail!.IsEditingPart, "Esc left the edit open");
        Assert.True(entries.Detail!.NewPassword.IsZeroed, "the restored edit left its characters in the buffer");
        Assert.True(shell.Named<RevealedValue>("CurrentPassword").IsEffectivelyVisible);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(RenderedShell.Current, file.Find(_github)!.Password);
        Assert.Equal(revisions, file.ReadHistory(_github)!.Count);
    });

    /// <summary>A secret edited in place starts from the value it holds, so a key changes it where the caret stands rather than replacing it whole.</summary>
    [Fact]
    public Task A_secret_is_edited_from_its_value_with_a_caret() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-caret-");
        var entries = OpenGithub(shell);

        shell.Tap(shell.Named<RevealedValue>("CurrentPassword"));
        var editor = shell.Named<SecretEditor>("ReplacementPassword");
        Assert.True(editor.IsFocused, "the password's editor did not take the keyboard");
        Assert.Equal(RenderedShell.Current.Length, editor.Caret);

        Press(shell, PhysicalKey.Home);
        WindowInput.Type(shell.Window, "X");
        Press(shell, PhysicalKey.End);
        WindowInput.Backspace(shell.Window, 1);
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.False(entries.Detail!.IsEditingPart, $"Return did not keep: {entries.Error}");
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("X" + RenderedShell.Current[..^1], file.Find(_github)!.Password);
    });

    /// <summary>Clicking another field keeps the one being edited, then edits the other; nothing is lost and no Save is pressed.</summary>
    [Fact]
    public Task Clicking_away_keeps_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-away-");
        var entries = OpenGithub(shell);

        shell.Tap(shell.Named<SelectableValueText>("UsernameText"));
        WindowInput.Type(shell.Window, "-away");
        shell.Tap(shell.Named<SelectableValueText>("UrlText"));

        Assert.True(entries.Detail!.IsEditingUrl, "the second click did not edit the website");
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("me-away", file.Find(_github)!.Username);
    });

    /// <summary>Several keeps on one item make one backup at most, so an editing stretch never pushes the kept copies out.</summary>
    [Fact]
    public Task Each_keep_saves_and_the_stretch_takes_one_backup() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-backup-");
        var entries = OpenGithub(shell);
        var before = Backups(shell);

        foreach (var name in new[] { "one", "two", "three" })
        {
            shell.Tap(shell.Named<SelectableValueText>("UsernameText"));
            WindowInput.Type(shell.Window, name);
            WindowInput.Enter(shell.Window);
            shell.Settle();
            Assert.False(entries.Detail!.IsEditingPart, entries.Error);
        }

        Assert.InRange(Backups(shell) - before, 0, 1);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("meonetwothree", file.Find(_github)!.Username);
    });

    /// <summary>
    /// Another program's save landing while a field is edited leaves the edit open, and the keep writes only that field over the merged item.
    /// </summary>
    [Fact]
    public Task A_change_from_elsewhere_during_an_edit_keeps_both() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-elsewhere-");
        var entries = OpenGithub(shell);

        shell.Tap(shell.Named<SelectableValueText>("UrlText"));
        WindowInput.Type(shell.Window, "?mine");

        // A terminal's edit, which the app writes for it, lands while the website is edited.
        var write = shell.Session.WriteAsync(vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = "theirs" }), changed => changed);
        Eventually.Holds(() => { RenderedShell.Drain(); return write.IsCompleted; }, TimeSpan.FromSeconds(10), "the terminal's edit was not written");
        entries.ShowChangeFromElsewhere();
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsEditingUrl, "a change from elsewhere closed the edit");

        WindowInput.Enter(shell.Window);
        shell.Settle();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("https://github.com/login?mine", file.Find(_github)!.Url);
        Assert.Equal("theirs", file.Find(_github)!.Notes);
    });

    [Fact]
    public Task A_keep_after_another_program_saved_writes_nothing_over_it_and_keeps_the_edit_open() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-conflict-");
        var entries = OpenGithub(shell);

        shell.Tap(shell.Named<SelectableValueText>("UrlText"));
        WindowInput.Type(shell.Window, "?mine");

        using (var other = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.True(other.UpdateEntry(other.Find(_github)! with { Username = "theirs" }));
            other.Save();
        }

        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.Contains("changed this vault", entries.Error, StringComparison.Ordinal);
        Assert.True(entries.Detail!.IsEditingUrl, "the edit closed on a keep that was refused");
        Assert.True(entries.Detail!.HasEditProblem, "the refused keep said nothing under its row");
        Assert.True(shell.Named<FieldCell>("UrlEditor").Classes.Contains(":error"), "the refused keep drew no danger line");

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("theirs", file.Find(_github)!.Username);
        Assert.Equal("https://github.com/login", file.Find(_github)!.Url);
    });

    /// <summary>Notes take lines in a box of a fixed height, so Return adds a line and the rows under it never move while the notes are edited.</summary>
    [Fact]
    public Task Return_in_the_notes_adds_a_line_and_the_rows_under_them_stay_put() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-notes-");
        var entries = OpenGithub(shell);
        var under = shell.Named<StackPanel>("CustomFieldList");

        shell.Tap(shell.Named<Control>("NotesRow"));
        Assert.True(entries.Detail!.IsEditingNotes);
        var top = under.TranslatePoint(default, shell.Window)!.Value.Y;

        WindowInput.Type(shell.Window, "one");
        WindowInput.Enter(shell.Window);
        WindowInput.Type(shell.Window, "two\nthree\nfour\nfive\nsix");
        shell.Settle();

        Assert.True(entries.Detail!.IsEditingNotes, "Return in the notes kept the edit instead of adding a line");
        Assert.Equal(top, under.TranslatePoint(default, shell.Window)!.Value.Y);
    });

    /// <summary>The Delete key on a field asks, deletes it with Undo, and the field stays in the item's history.</summary>
    [Fact]
    public Task Delete_asks_then_offers_Undo_and_the_field_stays_in_history() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-delete-");
        var entries = OpenGithub(shell);
        var row = FieldRowOf(shell, "Region");

        row.Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Delete);

        Assert.True(entries.Detail!.IsRemovingField, "Delete did not ask first");
        Assert.Equal("Delete Region?", entries.Detail.RemoveFieldPrompt);
        entries.Detail.ConfirmRemoveFieldCommand.Press();
        shell.Settle();

        using (var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.Null(file.ReadField(_github, "Region"));
            Assert.Contains(file.ReadHistory(_github)!, revision => revision.CustomFields.Any(field => field.Name == "Region"));
        }

        Assert.True(entries.CanUndo, "the deletion offered no Undo");
        Assert.True(entries.OffersUndoLink, "the notice offers no Undo beside what it says");
        Assert.True(shell.Named<Button>("UndoFieldDelete").IsEffectivelyVisible, "the notice's Undo is not drawn");
        // Its word drawn, not an empty box: a notice's catch-all template once drew a button's words as nothing.
        Assert.True(shell.Named<Button>("UndoFieldDelete").Bounds.Width > 0, "the notice's Undo is drawn with no width");
        Assert.True(shell.Named<KeyHint>("UndoKeyHint").IsEffectivelyVisible, "the notice shows no Undo key");
        Assert.Contains("Region", entries.Notice, StringComparison.Ordinal);
        entries.UndoCommand.Press();
        shell.Settle();
        Assert.Null(entries.Error);

        using (var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.Equal(RenderedShell.PlainFieldValue, file.ReadField(_github, "Region"));
        }
    });

    /// <summary>A field being edited takes no Delete: the key edits its value.</summary>
    [Fact]
    public Task Delete_inside_an_edit_deletes_a_character_not_the_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-delete-in-edit-");
        var entries = OpenGithub(shell);

        shell.Tap(shell.Named<SelectableValueText>("UsernameText"));
        Press(shell, PhysicalKey.Backspace);

        Assert.False(entries.Detail!.IsRemovingField);
        Assert.Equal("m", entries.Detail.DraftUsername);
    });

    /// <summary>⌘E (Ctrl+E elsewhere) on a field that holds the keyboard edits it, and so does Return twice: the first Return copies.</summary>
    [Fact]
    public Task Command_E_and_Return_twice_edit_a_field_from_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-keys-");
        var entries = OpenGithub(shell);
        var command = Avalonia.Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

        var row = FieldRowOf(shell, "API_TOKEN");
        Assert.True(row.Focus(NavigationMethod.Tab), "a field's row does not take the keyboard");
        shell.Window.KeyPressQwerty(PhysicalKey.E, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.E, command);
        shell.Settle();
        Assert.Equal(ItemParts.Field("API_TOKEN"), entries.Detail!.EditingPart);
        WindowInput.Escape(shell.Window);

        row = FieldRowOf(shell, "Region");
        row.Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Enter);
        Assert.False(entries.Detail!.IsEditingPart, "one Return edited the field");
        Press(shell, PhysicalKey.Enter);
        Assert.Equal(ItemParts.Field("Region"), entries.Detail!.EditingPart);
    });

    /// <summary>
    /// A row the keyboard reaches shows its buttons with their keys: Reveal ⌘R, Copy Return and Edit ⌘E (Ctrl elsewhere); the first Return copies the
    /// value through the clipboard that clears itself, and ⌘R reveals it, neither starting an edit.
    /// </summary>
    [Fact]
    public Task A_row_reached_by_the_keyboard_shows_its_keys_and_Return_copies_and_Command_R_reveals() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-key-hints-");
        shell.Window.Width = 1400;
        var entries = OpenGithub(shell);
        var row = shell.Named<FieldRow>("PasswordRow");
        var value = shell.Named<CopyableValue>("CopyPasswordValue");
        var command = Avalonia.Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Assert.False(value.KeyHints, "a row nobody reached shows its keys");

        Assert.True(row.Focus(NavigationMethod.Tab), "the password's row does not take the keyboard");
        shell.Settle();

        Assert.True(value.KeyHints, "the row the keyboard reached does not show its keys");
        Assert.Contains(value.CopyButton.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "return" && icon.IsEffectivelyVisible);
        Assert.Equal(ShortcutText.Chord("R"), value.RevealToggle.KeyHint);
        Assert.Contains(value.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == ShortcutText.EditHint && text.IsEffectivelyVisible);

        Press(shell, PhysicalKey.Enter);
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > 0; }, TimeSpan.FromSeconds(10), "the first Return copied nothing");
        Assert.Equal(RenderedShell.Current, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.False(entries.Detail!.IsEditingPart, "the first Return started an edit");

        shell.Window.KeyPressQwerty(PhysicalKey.R, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.R, command);
        shell.Settle();
        Assert.True(shell.Named<RevealedValue>("CurrentPassword").IsRevealed, "⌘R did not reveal the row's value");
        Assert.False(entries.Detail!.IsEditingPart, "⌘R started an edit");

        shell.Window.FocusManager?.Focus(null);
        shell.Settle();
        Assert.False(value.KeyHints, "the keys stayed once the row lost the keyboard");
    });

    /// <summary>Add field starts an empty row in place, its name taking the keyboard; it starts hidden until it has a name (SECURITY, the desktop app).</summary>
    [Fact]
    public Task Add_field_starts_an_empty_hidden_row_and_Return_saves_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-add-");
        var entries = OpenGithub(shell);

        PressButton(shell, "AddEditedField");
        Assert.True(entries.Detail!.IsAddingField);
        var name = shell.Named<TextBox>("EditedFieldName");
        Assert.True(name.IsFocused, "the new row's name did not take the keyboard");
        Assert.Equal(FieldType.Secret, entries.Detail.EditingRow!.Type);

        WindowInput.Type(shell.Window, "DEPLOY_KEY");
        WindowInput.Click(shell.Window, shell.Named<SecretEditor>("EditedFieldValue"));
        WindowInput.Type(shell.Window, "deploy-secret");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.False(entries.Detail!.IsEditingPart, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("deploy-secret", file.ReadField(_github, "DEPLOY_KEY"));
        Assert.Contains(file.Fields(_github)!, field => field is { Name: "DEPLOY_KEY", IsProtected: true });
    });

    /// <summary>An added field left empty ends without a save.</summary>
    [Fact]
    public Task An_added_field_left_empty_saves_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-add-empty-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);

        PressButton(shell, "AddEditedField");
        WindowInput.Escape(shell.Window);
        Assert.False(entries.Detail!.IsEditingPart);

        PressButton(shell, "AddEditedField");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.False(entries.Detail!.IsEditingPart);

        Assert.Equal(revisions, Revisions(shell, _github));
    });

    /// <summary>A custom field edited in place shows its type chip; making a protected one plain says so in its row before it is kept.</summary>
    [Fact]
    public Task A_protected_field_made_plain_says_so_in_its_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-unprotect-");
        var entries = OpenGithub(shell);

        Assert.True(EditInPlace.Begin(FieldRowOf(shell, "API_TOKEN")));
        shell.Settle();
        var row = entries.Detail!.EditingRow!;
        var note = RowControl<TextBlock>(shell, "LosesProtection");
        Assert.False(note.IsEffectivelyVisible);

        var option = row.TypeChooser.Options.Single(choice => choice.Type == FieldType.Text);
        option.Command.Execute(option);
        RenderedShell.Drain();
        Assert.True(note.IsEffectivelyVisible, "a protected field made plain says nothing before it is kept");
    });

    /// <summary>Move down, from the field's menu while it is edited, writes the item's field order when kept.</summary>
    [Fact]
    public Task Move_down_reorders_the_fields_and_the_keep_writes_the_order() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-order-");
        var entries = OpenGithub(shell);
        Assert.Equal(["API_TOKEN", "Region"], entries.Detail!.ListedFields.Select(row => row.Name));

        Assert.True(EditInPlace.Begin(FieldRowOf(shell, "API_TOKEN")));
        shell.Settle();
        entries.Detail!.EditingRow!.MoveDownCommand.Execute(null);
        entries.Detail!.KeepCommand.Press();
        shell.Settle();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(["Region", "API_TOKEN"], file.Fields(_github)!.Select(field => field.Name));
    });

    /// <summary>The item's own reference names its fields, so renaming one first says what it breaks, and Return again keeps it.</summary>
    [Fact]
    public Task A_rename_that_breaks_a_reference_says_so_then_Return_keeps_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-rename-");
        var entries = OpenGithub(shell);

        Assert.True(EditInPlace.Begin(FieldRowOf(shell, "API_TOKEN")));
        shell.Settle();
        entries.Detail!.EditingRow!.Name = "GITHUB_TOKEN";
        entries.Detail.KeepCommand.Press();
        shell.Settle();

        Assert.True(entries.Detail.IsEditingPart, "a rename that breaks a reference was kept without saying so");
        Assert.Contains(entries.Detail.SaveLines, line => line.Contains("kp:///github#API_TOKEN", StringComparison.Ordinal));
        Assert.True(shell.Named<Border>("SaveLines").IsEffectivelyVisible);

        entries.Detail.KeepCommand.Press();
        shell.Settle();

        Assert.False(entries.Detail.IsEditingPart, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(RenderedShell.FieldValue, file.ReadField(_github, "GITHUB_TOKEN"));
    });

    /// <summary>The title is edited in place in the header, and History restores the revision before it.</summary>
    [Fact]
    public Task The_title_is_edited_in_the_header_and_history_restores_the_revision_before() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-title-");
        var entries = OpenGithub(shell);

        shell.Tap(shell.Named<TextBlock>("EntryTitle"));
        Assert.True(entries.Detail!.IsEditingTitle);
        Assert.True(shell.Named<TextBox>("DraftTitle").IsFocused);
        WindowInput.Type(shell.Window, "-work");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal("github-work", entries.Selected?.Title);

        shell.Tap(shell.Named<Control>("NotesRow"));
        WindowInput.Type(shell.Window, "edited");
        WindowInput.Escape(shell.Window);

        var history = entries.Detail!.History;
        history.ToggleCommand.Press();
        RenderedShell.Drain();
        history.Selected = history.Rows[0];
        history.RestoreCommand.Press();
        RenderedShell.Drain();

        Assert.Null(entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(string.Empty, file.Find(new EntryName(string.Empty, "github-work"))!.Notes);
    });

    /// <summary>No menu offers Rename…, Replace value… or Rename field…, since a click edits each in place.</summary>
    [Fact]
    public Task No_menu_offers_a_rename_or_a_replace() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-menus-");
        OpenGithub(shell);
        string[] gone = ["Rename…", "Replace value…", "Rename field…"];

        var (pane, _) = shell.OpenMenu("EntryMenu");
        Assert.DoesNotContain(pane.Items.OfType<MenuItem>().Select(item => item.Header as string), gone.Contains);
        pane.Hide();
        RenderedShell.Drain();

        var item = shell.Commands.Menus.Single(menu => menu.Header == "Item");
        Assert.DoesNotContain(item.Entries.OfType<AppCommand>().Select(command => command.Header), gone.Contains);
    });

    private static EntriesViewModel OpenGithub(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        return entries;
    }

    private static void PressButton(RenderedShell shell, string name)
    {
        var button = shell.Named<Button>(name);
        WindowInput.Reveal(shell.Window, button);
        shell.Tap(button);
    }

    /// <summary>The shown row of one of the item's own fields.</summary>
    internal static FieldRow FieldRowOf(RenderedShell shell, string field) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.IsEffectivelyVisible && row.DataContext is EntryFieldRow { IsShown: true } shown && shown.Name == field);

    private static T RowControl<T>(RenderedShell shell, string control)
        where T : Control =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Name == "EditedField" && row.IsEffectivelyVisible)
            .GetVisualDescendants().OfType<T>().Single(found => found.Name == control);

    private static int Revisions(RenderedShell shell, EntryName name)
    {
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        return file.ReadHistory(name)!.Count;
    }

    private static int Backups(RenderedShell shell) =>
        Directory.Exists(VaultBackups.DirectoryFor(shell.Session.VaultPath!)) ? Directory.GetFiles(VaultBackups.DirectoryFor(shell.Session.VaultPath!)).Length : 0;

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
