using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// Edit turns the whole item into inputs behind one Save, as a person drives it in the real shell: the title, the standard
/// fields, every custom field and the tags, written as one revision that history can undo.
/// </summary>
[Trait("Level", "UI")]
public sealed class EditWholeItemTests
{
    private static readonly EntryName _github = new(string.Empty, "github");

    [Fact]
    public Task One_save_writes_the_title_password_notes_and_a_renamed_field_as_one_revision() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-whole-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);

        PressEdit(shell);
        shell.Named<TextBox>("DraftTitle").Text = "github-work";
        TypeInto(shell, shell.Named<MaskedInput>("ReplacementPassword"), "new-password");
        shell.Named<TextBox>("DraftNotes").Text = "two-factor on";
        FieldName(shell, "API_TOKEN").Text = "GITHUB_TOKEN";
        TypeInto(shell, FieldValue(shell, "Region"), "eu-west");
        PressButton(shell, "SaveEdit");

        // The item's own kp:// reference names the field, so Save first says it will find nothing, and Save again writes.
        Assert.True(shell.Named<Border>("SaveLines").IsEffectivelyVisible, "Save wrote a rename that breaks a reference without saying so");
        Assert.Contains(entries.Detail!.SaveLines, line => line.Contains("kp:///github#API_TOKEN", StringComparison.Ordinal));
        PressButton(shell, "SaveEdit");

        Assert.False(shell.Named<Button>("SaveEdit").IsEffectivelyVisible, $"the pane stayed in edit after Save: {entries.Error} {string.Join(" ", entries.Detail!.SaveLines)}");
        Assert.Null(entries.Error);
        Assert.Equal("github-work", entries.Selected?.Title);

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        var renamed = new EntryName(string.Empty, "github-work");
        var saved = file.Find(renamed)!;
        Assert.Equal("new-password", saved.Password);
        Assert.Equal("two-factor on", saved.Notes);
        Assert.Equal("me", saved.Username);
        Assert.Equal(RenderedShell.FieldValue, file.ReadField(renamed, "GITHUB_TOKEN"));
        Assert.Null(file.ReadField(renamed, "API_TOKEN"));
        Assert.Equal("eu-west", file.ReadField(renamed, "Region"));
        Assert.Contains(file.Fields(renamed)!, field => field is { Name: "GITHUB_TOKEN", IsProtected: true });
        Assert.Contains(file.Fields(renamed)!, field => field is { Name: "Region", IsProtected: false });
        Assert.Equal(revisions + 1, file.ReadHistory(renamed)!.Count);
    });

    [Fact]
    public Task A_field_and_a_tag_are_added_and_removed_and_a_type_changes_in_the_same_save() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-fields-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);

        PressEdit(shell);
        PressButton(shell, "AddEditedField");
        var added = FieldName(shell, string.Empty);
        added.Text = "DEPLOY_KEY";
        RenderedShell.Drain();
        TypeNew(shell, "DEPLOY_KEY", "deploy-secret");
        ChooseInRowMenu(shell, "Region", "EditedFieldRemove");
        ChooseType(shell, "API_TOKEN", FieldType.Text);
        RenderedShell.Drain();
        WindowInput.Click(shell.Window, shell.Named<AutoCompleteBox>("EditTag").GetVisualDescendants().OfType<TextBox>().First());
        WindowInput.Type(shell.Window, "work");
        Press(shell, PhysicalKey.Enter);
        Assert.True(shell.Named<Button>("SaveEdit").IsEffectivelyVisible, "Return in the tag box saved instead of adding the tag");
        PressButton(shell, "SaveEdit");

        // The token made Text gives agents its value without asking, which the rules' sheet confirms first.
        Assert.NotNull(entries.Detail!.Loosening);
        entries.Detail.Loosening!.Confirm.Execute(null);
        RenderedShell.Drain();

        // The token stops being protected, which Save says before Save again writes it.
        Assert.Contains("API_TOKEN will no longer be protected.", shell.Named<Border>("SaveLines").GetVisualDescendants().OfType<TextBlock>().Select(line => line.Text));
        PressButton(shell, "SaveEdit");

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("deploy-secret", file.ReadField(_github, "DEPLOY_KEY"));
        Assert.Contains(file.Fields(_github)!, field => field is { Name: "DEPLOY_KEY", IsProtected: true, Type: FieldType.Secret });
        Assert.Null(file.ReadField(_github, "Region"));

        // Made plain by its type, the token keeps its value, unread while the item was edited.
        Assert.Contains(file.Fields(_github)!, field => field is { Name: "API_TOKEN", IsProtected: false, Type: FieldType.Text });
        Assert.Equal(RenderedShell.FieldValue, file.ReadField(_github, "API_TOKEN"));
        Assert.Contains("work", file.Tags(_github)!);
        Assert.Equal(revisions + 1, file.ReadHistory(_github)!.Count);
    });

    /// <summary>Add field… in the item's ⋯ is Edit with a new empty field whose name has the keyboard, so a field is added one way, behind Save.</summary>
    [Fact]
    public Task Add_field_in_the_items_menu_opens_Edit_with_the_keyboard_in_a_new_empty_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-add-field-");
        OpenGithub(shell);
        var revisions = Revisions(shell, _github);

        var (menu, _) = shell.OpenMenu("EntryMenu");
        Menus.Choose(menu, Menus.Item(menu, "AddField"));

        Assert.True(shell.Named<Button>("SaveEdit").IsEffectivelyVisible, "Add field… did not open Edit");
        var focused = Assert.IsType<TextBox>(shell.Window.FocusManager?.GetFocusedElement());
        Assert.Equal("EditedFieldName", focused.Name);
        Assert.Same(FieldName(shell, string.Empty), focused);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), control => control.Name is "NewFieldName" or "NewFieldValue");

        WindowInput.Type(shell.Window, "DEPLOY_KEY");
        RenderedShell.Drain();
        TypeNew(shell, "DEPLOY_KEY", "deploy-secret");
        PressButton(shell, "SaveEdit");

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("deploy-secret", file.ReadField(_github, "DEPLOY_KEY"));
        Assert.Contains(file.Fields(_github)!, field => field is { Name: "DEPLOY_KEY", IsProtected: true });
        Assert.Equal(revisions + 1, file.ReadHistory(_github)!.Count);
    });

    /// <summary>Item › Add field… in the menu bar reaches the same Edit, and Add field inside Edit hands the keyboard to the row it adds.</summary>
    [Fact]
    public Task The_menu_bars_Add_field_and_Edits_own_both_give_the_keyboard_to_the_new_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-add-field-bar-");
        OpenGithub(shell);

        var item = shell.Commands.Menus.Single(menu => menu.Header == "Item");
        var addField = item.Entries.OfType<AppCommand>().Single(command => command.Header == "Add field…");
        Assert.True(addField.CanRun());
        addField.Run();
        RenderedShell.Drain();

        Assert.True(shell.Named<Button>("SaveEdit").IsEffectivelyVisible, "Item › Add field… did not open Edit");
        Assert.Same(FieldName(shell, string.Empty), shell.Window.FocusManager?.GetFocusedElement());

        FieldName(shell, string.Empty).Text = "FIRST";
        RenderedShell.Drain();
        PressButton(shell, "AddEditedField");
        Assert.Same(FieldName(shell, string.Empty), shell.Window.FocusManager?.GetFocusedElement());
    });

    [Fact]
    public Task Cancel_and_Escape_ask_before_dropping_changes_and_drop_an_untouched_edit_at_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-cancel-");
        OpenGithub(shell);
        var before = File.ReadAllBytes(shell.Session.VaultPath!);

        PressEdit(shell);
        PressButton(shell, "CancelEdit");
        Assert.False(shell.Shell.HasDiscardPrompt, "an untouched edit asked before closing");
        Assert.False(shell.Named<Button>("CancelEdit").IsEffectivelyVisible);

        PressEdit(shell);
        FieldName(shell, "Region").Text = "Area";
        RenderedShell.Drain();
        PressButton(shell, "CancelEdit");
        Assert.True(shell.Shell.HasDiscardPrompt, "Cancel dropped a renamed field without asking");
        shell.Shell.KeepDraftCommand.Press();
        RenderedShell.Drain();
        Assert.Equal("Area", FieldName(shell, "Area").Text);

        WindowInput.Click(shell.Window, FieldName(shell, "Area"));
        Press(shell, PhysicalKey.Escape);
        Assert.True(shell.Shell.HasDiscardPrompt, "Escape dropped a renamed field without asking");
        shell.Shell.ConfirmDiscardCommand.Press();
        RenderedShell.Drain();

        Assert.False(shell.Named<Button>("CancelEdit").IsEffectivelyVisible);
        Assert.Equal(before, File.ReadAllBytes(shell.Session.VaultPath!));
    });

    [Fact]
    public Task Return_in_the_notes_adds_a_line_and_saves_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-notes-");
        OpenGithub(shell);
        var before = File.ReadAllBytes(shell.Session.VaultPath!);

        PressEdit(shell);
        var notes = shell.Named<TextBox>("DraftNotes");
        WindowInput.Click(shell.Window, notes);
        WindowInput.Type(shell.Window, "first");
        Press(shell, PhysicalKey.Enter);

        Assert.True(shell.Named<Button>("SaveEdit").IsEffectivelyVisible, "Return in the notes saved the edit");
        Assert.Equal(before, File.ReadAllBytes(shell.Session.VaultPath!));
    });

    /// <summary>A protected value is never drawn or named while the item is edited: its box starts empty, keeping the value, and what is typed shows as dots.</summary>
    [Fact]
    public Task Protected_values_stay_masked_while_editing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-masked-");
        OpenGithub(shell);

        PressEdit(shell);
        var token = FieldValue(shell, "API_TOKEN");
        Assert.Equal(0, token.MaskedLength);
        Assert.Null(token.PlaceholderText);
        Assert.Equal(new string('•', RevealedValue.MaskDots), token.Display);
        TypeInto(shell, token, "typed-secret");
        Assert.Equal("typed-secret".Length, token.MaskedLength);

        _ = shell.Frame();
        foreach (var secret in RenderedShell.Secrets.Append("typed-secret"))
        {
            Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), control => (AutomationProperties.GetName(control) ?? string.Empty).Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => (text.Text ?? string.Empty).Contains(secret, StringComparison.Ordinal));
        }
    });

    /// <summary>
    /// Another program's save while the edit is open is caught at Save: nothing is written over it, the person is told,
    /// and the edit stays open with what was typed. Where the session can merge that save, ShellStatusTests holds that Save
    /// writes only what the person changed over it.
    /// </summary>
    [Fact]
    public Task A_save_after_another_program_saved_writes_nothing_over_it_and_keeps_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-conflict-");
        var entries = OpenGithub(shell);

        PressEdit(shell);
        FieldName(shell, "Region").Text = "Area";
        shell.Named<TextBox>("DraftNotes").Text = "mine";

        using (var other = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.True(other.UpdateEntry(other.Find(_github)! with { Username = "theirs" }));
            other.Save();
        }

        PressButton(shell, "SaveEdit");

        Assert.Contains("changed this vault", entries.Error, StringComparison.Ordinal);
        Assert.True(shell.Named<Button>("SaveEdit").IsEffectivelyVisible, "the edit closed on a save that was refused");
        Assert.Equal("Area", FieldName(shell, "Area").Text);
        Assert.Equal("mine", shell.Named<TextBox>("DraftNotes").Text);

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("theirs", file.Find(_github)!.Username);
        Assert.Equal(string.Empty, file.Find(_github)!.Notes);
        Assert.Equal(RenderedShell.PlainFieldValue, file.ReadField(_github, "Region"));
    });

    /// <summary>Restoring the revision before the edit puts its values back, fields included; the title stays, since a revision is values and never identity.</summary>
    [Fact]
    public Task History_undoes_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-undo-");
        var entries = OpenGithub(shell);

        PressEdit(shell);
        shell.Named<TextBox>("DraftTitle").Text = "github-work";
        FieldName(shell, "API_TOKEN").Text = "GITHUB_TOKEN";
        shell.Named<TextBox>("DraftNotes").Text = "edited";
        PressButton(shell, "SaveEdit");
        PressButton(shell, "SaveEdit");
        Assert.Equal("github-work", entries.Selected?.Title);

        var history = entries.Detail!.History;
        history.ToggleCommand.Press();
        RenderedShell.Drain();
        history.Selected = history.Rows[0];
        history.RestoreCommand.Press();
        RenderedShell.Drain();

        Assert.Null(entries.Error);
        Assert.Equal("github-work", entries.Selected?.Title);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        var renamed = new EntryName(string.Empty, "github-work");
        Assert.Equal(RenderedShell.FieldValue, file.ReadField(renamed, "API_TOKEN"));
        Assert.Null(file.ReadField(renamed, "GITHUB_TOKEN"));
        Assert.Equal(string.Empty, file.Find(renamed)!.Notes);
    });

    /// <summary>Edit covers what Rename…, Replace value… and Rename field… did, so no menu offers them.</summary>
    [Fact]
    public Task No_menu_offers_a_rename_or_a_replace_beside_Edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-menus-");
        OpenGithub(shell);
        string[] gone = ["Rename…", "Replace value…", "Rename field…"];

        var (pane, _) = shell.OpenMenu("EntryMenu");
        Assert.DoesNotContain(Headers(pane), gone.Contains);
        pane.Hide();
        RenderedShell.Drain();

        var field = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(row => row.DataContext is EntryFieldRow { Name: "API_TOKEN" });
        field.RaiseEvent(new ContextRequestedEventArgs());
        RenderedShell.Drain();
        var row = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(field));
        Assert.DoesNotContain(Headers(row), gone.Contains);
        row.Hide();

        var item = shell.Commands.Menus.Single(menu => menu.Header == "Item");
        Assert.DoesNotContain(item.Entries.OfType<AppCommand>().Select(command => command.Header), gone.Contains);
    });

    /// <summary>Edit turns the pane's rows into inputs in place: Save and Cancel take the pane toolbar's place, and each field changed is marked before Save.</summary>
    [Fact]
    public Task Edit_in_place_holds_Save_and_Cancel_in_the_pane_toolbar_and_marks_each_changed_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-in-place-");
        OpenGithub(shell);

        PressEdit(shell);
        var bar = shell.Named<Border>("ItemToolbarBar");
        Assert.True(bar.IsVisualAncestorOf(shell.Named<Button>("SaveEdit")), "Save is not in the pane's toolbar");
        Assert.True(bar.IsVisualAncestorOf(shell.Named<Button>("CancelEdit")), "Cancel is not in the pane's toolbar");
        Assert.False(shell.Named<StackPanel>("ItemToolbar").IsEffectivelyVisible, "the item's own actions stayed beside Save");
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<FieldRow>(), row => row.IsEffectivelyVisible && row.Classes.Contains("changed"));

        shell.Named<TextBox>("DraftNotes").Text = "two-factor on";
        FieldName(shell, "Region").Text = "Area";
        RenderedShell.Drain();

        var changed = shell.Window.GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible && row.Classes.Contains("changed")).ToList();
        Assert.Contains(changed, row => row.Label == Resources.Strings.Notes);
        Assert.Contains(changed, row => row.DataContext is EditedFieldRow { OpenedName: "Region" });
        Assert.Equal(2, changed.Count);
        Assert.All(changed, row => Assert.True(row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(dot => dot.Name == "ChangedDot").IsEffectivelyVisible, $"{row.Label}'s mark is not drawn"));
    });

    /// <summary>
    /// A new field named like a secret starts hidden and any other starts as text; a type the person chooses stays whatever the name
    /// becomes; Save writes each type, and a plain one then shows in the clear.
    /// </summary>
    [Fact]
    public Task A_new_fields_type_follows_its_name_until_chosen_and_Save_writes_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-types-");
        var entries = OpenGithub(shell);

        PressEdit(shell);
        PressButton(shell, "AddEditedField");
        FieldName(shell, string.Empty).Text = "GITHUB_TOKEN";
        RenderedShell.Drain();
        Assert.Equal(FieldType.Secret, entries.Detail!.EditedFields.Single(row => row.Name == "GITHUB_TOKEN").Type);
        TypeNew(shell, "GITHUB_TOKEN", "ghp-secret");

        PressButton(shell, "AddEditedField");
        FieldName(shell, string.Empty).Text = "Host";
        RenderedShell.Drain();
        Assert.True(RowControl<TextBox>(shell, "Host", "EditedFieldText").IsEffectivelyVisible, "a field named Host did not start as text");

        ChooseType(shell, "Host", FieldType.Url);
        FieldName(shell, "Host").Text = "Console key";
        RenderedShell.Drain();
        Assert.Equal(FieldType.Url, entries.Detail!.EditedFields.Single(row => row.Name == "Console key").Type);
        RowControl<TextBox>(shell, "Console key", "EditedFieldText").Text = "https://console.example.test";
        PressButton(shell, "SaveEdit");
        Assert.False(entries.Detail!.IsEditing, $"the pane stayed in edit after Save: {entries.Error}");

        using (var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.Contains(file.Fields(_github)!, field => field is { Name: "GITHUB_TOKEN", IsProtected: true, Type: FieldType.Secret });
            Assert.Contains(file.Fields(_github)!, field => field is { Name: "Console key", IsProtected: false, Type: FieldType.Url });
            Assert.Equal("ghp-secret", file.ReadField(_github, "GITHUB_TOKEN"));
        }

        var console = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(value => value.DataContext is EntryFieldRow { Name: "Console key" });
        Assert.Contains(console.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.IsEffectivelyVisible && text.Text == "https://console.example.test");
        var token = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(value => value.DataContext is EntryFieldRow { Name: "GITHUB_TOKEN" });
        Assert.DoesNotContain(token.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.IsEffectivelyVisible);
    });

    /// <summary>A protected field given a plain type says in its row, before Save, that it will no longer be protected.</summary>
    [Fact]
    public Task A_protected_field_made_plain_says_so_in_its_row_before_Save() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-unprotect-");
        OpenGithub(shell);

        PressEdit(shell);
        var note = RowControl<TextBlock>(shell, "API_TOKEN", "LosesProtection");
        Assert.False(note.IsEffectivelyVisible, "the note shows before the type changed");

        ChooseType(shell, "API_TOKEN", FieldType.Text);
        RenderedShell.Drain();

        Assert.True(note.IsEffectivelyVisible, "a protected field made plain says nothing before Save");
        Assert.Equal(Resources.Strings.FieldNoLongerProtected, note.Text);

        ChooseType(shell, "API_TOKEN", FieldType.Secret);
        RenderedShell.Drain();
        Assert.False(note.IsEffectivelyVisible, "the note stays once the field is hidden again");
    });

    /// <summary>Move down puts a field after the next one and Save writes the item's field order, which the pane then reads in.</summary>
    [Fact]
    public Task Move_down_reorders_the_fields_and_Save_writes_the_order() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-order-");
        var entries = OpenGithub(shell);
        Assert.Equal(["API_TOKEN", "Region"], entries.Detail!.ListedFields.Select(row => row.Name));

        PressEdit(shell);
        ChooseInRowMenu(shell, "API_TOKEN", "EditedFieldDown");
        Assert.Equal(["Region", "API_TOKEN"], entries.Detail!.EditedFields.Select(row => row.Name));
        Assert.True(RowControl<Button>(shell, "API_TOKEN", "EditedFieldMenu").IsFocused, "the keyboard did not follow the moved row");
        PressButton(shell, "SaveEdit");

        Assert.False(entries.Detail!.IsEditing, $"the pane stayed in edit after Save: {entries.Error}");
        using (var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.Equal(["Region", "API_TOKEN"], file.Fields(_github)!.Select(field => field.Name));
        }

        Assert.Equal(["Region", "API_TOKEN"], entries.Detail!.ListedFields.Select(row => row.Name));
    });

    private static List<string> Headers(MenuFlyout menu) =>
        [.. menu.Items.OfType<MenuItem>().Select(item => item.Header as string ?? string.Empty)];

    private static EntriesViewModel OpenGithub(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        return entries;
    }

    /// <summary>Clicks a button as a person does, scrolling it into the window first.</summary>
    private static void PressButton(RenderedShell shell, string name) => PressButton(shell, shell.Named<Button>(name));

    private static void PressButton(RenderedShell shell, Control button)
    {
        WindowInput.Reveal(shell.Window, button);
        shell.Tap(button);
    }

    /// <summary>Chooses <paramref name="item"/> in the ⋯ menu in the slot of <paramref name="field"/>'s row.</summary>
    private static void ChooseInRowMenu(RenderedShell shell, string field, string item)
    {
        var (menu, _) = Menus.Open(RowControl<Button>(shell, field, "EditedFieldMenu"));
        Menus.Choose(menu, Menus.Item(menu, item));
        RenderedShell.Drain();
    }

    /// <summary>Gives <paramref name="field"/> a type from the grouped menu its type chip opens.</summary>
    private static void ChooseType(RenderedShell shell, string field, FieldType type)
    {
        var chip = RowControl<Button>(shell, field, "EditedFieldType");
        Assert.True(chip.IsEffectivelyVisible, $"{field} shows no type chip while edited");
        var row = Assert.IsType<EditedFieldRow>(chip.DataContext);
        var option = row.TypeChooser.Options.Single(choice => choice.Type == type);
        option.Command.Execute(option);
        RenderedShell.Drain();
    }

    /// <summary>Types a new field's value, which shows in the clear while it is added, whatever its type.</summary>
    private static void TypeNew(RenderedShell shell, string field, string value)
    {
        var box = RowControl<TextBox>(shell, field, "EditedFieldText");
        Assert.True(box.IsEffectivelyVisible, $"{field}'s value box is not drawn");
        WindowInput.Click(shell.Window, box);
        WindowInput.Type(shell.Window, value);
        RenderedShell.Drain();
    }

    private static void PressEdit(RenderedShell shell)
    {
        PressButton(shell, "EditItem");
        Assert.True(shell.Named<Button>("SaveEdit").IsEffectivelyVisible, "Edit did not open the item's inputs");
    }

    private static int Revisions(RenderedShell shell, EntryName name)
    {
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        return file.ReadHistory(name)!.Count;
    }

    private static TextBox FieldName(RenderedShell shell, string name) =>
        shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldName" && box.IsEffectivelyVisible && (box.Text ?? string.Empty) == name);

    private static MaskedInput FieldValue(RenderedShell shell, string name) => RowControl<MaskedInput>(shell, name, "EditedFieldValue");

    private static T RowControl<T>(RenderedShell shell, string field, string control)
        where T : Control =>
        FieldName(shell, field).GetVisualAncestors().OfType<Control>().First(row => row.Name == "EditedField").GetVisualDescendants().OfType<T>().Single(found => found.Name == control);

    private static void TypeInto(RenderedShell shell, MaskedInput input, string text)
    {
        WindowInput.Click(shell.Window, input);
        WindowInput.Type(shell.Window, text);
    }

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
