using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class EmptyFieldPromptTests
{
    private const string _sentinel = "sentinel-password-1546";

    [Fact]
    public Task An_item_with_no_note_offers_Add_a_note_beside_Add_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-action-", Seed);
        var detail = Open(shell).Detail!;
        Assert.False(detail.ShowsNotesRow);
        var add = shell.Named<Button>("AddItemNote");
        var field = shell.Named<Button>("AddEditedField");
        Assert.True(add.IsEffectivelyVisible);
        Assert.Same(add.GetVisualParent(), field.GetVisualParent());
        Assert.Equal(Strings.AddANote, ControlAutomationPeer.CreatePeerForElement(add).GetName());
        Assert.True(add.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.Space);
        Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.True(add.IsFocused);
        shell.Tap(add);
        Assert.Equal(Strings.AddANoteQuestion, shell.Named<TextBlock>("EmptyEditQuestion").Text);
        Assert.True(shell.Named<TextBlock>("EmptyEditNotice").IsEffectivelyVisible);
        Confirm(shell, detail);
        Assert.True(shell.Named<SecretEditor>("DraftNotes").IsFocused);
        Assert.False(add.IsEffectivelyVisible);
        WindowInput.Escape(shell.Window);
        Assert.False(detail.ShowsNotesRow);
        Assert.True(add.IsEffectivelyVisible);
    });

    [Fact]
    public Task An_empty_Note_keeps_its_body_and_the_prompt_does_not_warn_about_absent_values() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-body-", vault =>
            vault.CreateEntry(new VaultEntry { Title = "Blank", Kind = ItemKind.SecureNote }, [], []));
        var detail = Open(shell, "Blank").Detail!;
        Assert.True(detail.ShowsNotesRow);
        Assert.False(detail.ShowsAddNote);
        shell.Tap(shell.Named<TextBlock>("NoNotes"));
        Assert.Equal(Strings.AddANoteQuestion, shell.Named<TextBlock>("EmptyEditQuestion").Text);
        Assert.False(shell.Named<TextBlock>("EmptyEditNotice").IsEffectivelyVisible);
        Confirm(shell, detail);
        Assert.True(shell.Named<SecretEditor>("DraftNotes").IsFocused);
    });

    [Theory]
    [InlineData("Username", "DraftUsername")]
    [InlineData("Password", "ReplacementPassword")]
    [InlineData("Url", "DraftUrl")]
    public Task A_placeholder_asks_before_opening_the_item_and_focusing_its_value(string part, string input) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-standard-", Seed);
        var detail = Open(shell).Detail!;
        var target = shell.Named<TextBlock>($"No{part}");
        WindowInput.Reveal(shell.Window, target);
        shell.Tap(target);
        Confirm(shell, detail);

        Assert.True(shell.Named<Control>(input).IsKeyboardFocusWithin);
        Assert.True(shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(editor =>
            editor.IsEffectivelyVisible && editor.DataContext is EditedFieldRow { OpenedName: "Held" }).ShowsValue);
        AutomationSurface.AssertNothingExposes(shell.Window, _sentinel);
        WindowInput.Escape(shell.Window);
        Assert.False(detail.IsEditing);
    });

    [Theory]
    [InlineData("Alias", "EditedFieldText")]
    [InlineData("Instructions", "EditedFieldValue")]
    [InlineData("Token", "EditedFieldValue")]
    [InlineData("Protected", "EditedFieldValue")]
    [InlineData("Due", "EditedFieldDate")]
    public Task A_stored_empty_field_prompts_and_finds_its_own_value_editor(string field, string input) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-custom-", Seed);
        var detail = Open(shell).Detail!;
        var row = ItemEditTests.FieldRowOf(shell, field);
        var value = Assert.Single(row.GetVisualDescendants().OfType<CopyableValue>());
        WindowInput.Reveal(shell.Window, value);
        shell.Tap(Assert.IsAssignableFrom<Control>(value.Content));
        Confirm(shell, detail);
        var focused = Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.Contains(focused.GetSelfAndVisualAncestors().OfType<Control>(), editor => editor.Name == input
            && editor.DataContext is EditedFieldRow draft && draft.OpenedName == field);
    });

    [Fact]
    public Task A_missing_template_value_begins_in_its_own_editor() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-template-", Seed);
        var detail = Open(shell, "Card").Detail!;
        var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(found =>
            found.IsEffectivelyVisible && found.DataContext is EmptyTemplateRow { Name: "Number" });
        WindowInput.Reveal(shell.Window, row);
        shell.Tap(row);
        Confirm(shell, detail);
        var editor = Assert.IsType<SecretEditor>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.Equal("Number", Assert.IsType<EditedFieldRow>(editor.DataContext).Preset!.Name);
    });

    [Fact]
    public Task A_field_differing_only_in_case_keeps_its_own_editor_without_a_duplicate_template_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-card-case-", vault =>
            vault.CreateEntry(new VaultEntry { Title = "Card", Kind = ItemKind.Card },
                [new FieldWrite("number", _sentinel, Protect: true)], []));
        var detail = Open(shell, "Card").Detail!;
        var row = ItemEditTests.FieldRowOf(shell, "number");
        Assert.DoesNotContain(detail.EmptyTemplateRows, field => field.Name == "Number");
        WindowInput.Reveal(shell.Window, row);
        shell.Tap(row);
        AssertNoPrompt(shell, detail);
        Assert.True(row.Focus(NavigationMethod.Tab));
        Assert.True(RowKeys.Begin(row));
        shell.Settle();

        Assert.DoesNotContain(detail.AllEditedFields, field => field.Preset?.Name == "Number");
        var editor = Assert.IsType<SecretEditor>(shell.Window.FocusManager!.GetFocusedElement());
        var custom = Assert.IsType<EditedFieldRow>(editor.DataContext);
        Assert.True(custom.IsNamed && custom.IsWritable && custom.IsProtected);
        Assert.Equal("number", custom.OpenedName);
        WindowInput.Type(shell.Window, "x");
        Assert.True(custom.IsChanged);
        detail.CancelCommand.Execute(null);
        using var read = shell.Session.Read();
        Assert.True(read.Vault!.ReadField(detail.Name, "number") == _sentinel);
        Assert.Null(read.Vault.ReadField(detail.Name, "Number"));
    });

    [Fact]
    public Task A_case_variant_added_after_the_prompt_blocks_the_missing_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-card-late-case-", Seed);
        var detail = Open(shell, "Card").Detail!;
        var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(found =>
            found.IsEffectivelyVisible && found.DataContext is EmptyTemplateRow { Name: "Number" });
        WindowInput.Reveal(shell.Window, row);
        shell.Tap(row);
        var confirm = shell.Named<Button>("ConfirmEmptyEdit");
        using (var read = shell.Session.Read())
        {
            Assert.True(read.Vault!.AddField(detail.Name, new FieldWrite("nUmBer", _sentinel, Protect: true)));
        }

        shell.Tap(confirm);
        AssertNoPrompt(shell, detail);
        Assert.Null(RevealedValue.Shown);
    });

    [Fact]
    public Task Tab_and_Escape_stay_in_the_prompt_and_return_to_the_empty_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-keys-", Seed);
        var detail = Open(shell).Detail!;
        var row = shell.Named<FieldRow>("UrlRow");
        Assert.True(row.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        shell.Settle();
        Press(shell, PhysicalKey.Space);
        var cancel = shell.Named<Button>("CancelEmptyEdit");
        var edit = shell.Named<Button>("ConfirmEmptyEdit");
        Assert.True(cancel.IsFocused);
        Assert.Contains(":focus-visible", cancel.Classes);
        Assert.Equal(Strings.Cancel, ControlAutomationPeer.CreatePeerForElement(cancel).GetName());
        var help = ControlAutomationPeer.CreatePeerForElement(edit).GetHelpText();
        Assert.StartsWith(UseText.EditFieldQuestion(detail.UrlField.DisplayName), help, StringComparison.Ordinal);
        Assert.EndsWith(Strings.EditRevealsValues, help, StringComparison.Ordinal);
        Press(shell, PhysicalKey.Tab);
        Assert.True(edit.IsFocused);
        Press(shell, PhysicalKey.Tab);
        Assert.True(cancel.IsFocused);
        Press(shell, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(edit.IsFocused);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.True(row.IsFocused);
        Assert.False(detail.IsEditing);

        shell.Tap(row);
        shell.Tap(shell.Named<Button>("CancelEmptyEdit"));
        Assert.True(row.IsFocused);
        Assert.False(detail.IsEditing);
        shell.Tap(row);
        Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
        shell.TapOutside();
        Assert.True(row.IsFocused);
        Assert.False(detail.IsEditing);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Holding_Return_cannot_start_or_save_another_edit(bool confirm) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-return-", Seed);
        var detail = Open(shell).Detail!;
        shell.Tap(shell.Named<FieldRow>("UrlRow"));
        Assert.True(shell.Named<Button>(confirm ? "ConfirmEmptyEdit" : "CancelEmptyEdit").Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(confirm, detail.IsEditing);
        Assert.True(confirm ? shell.Named<TextBox>("DraftUrl").IsFocused : shell.Named<FieldRow>("UrlRow").IsFocused);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal(confirm, detail.IsEditing);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_prompt_cannot_follow_a_switch_to_another_item_history_or_lock(bool byKey) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-switch-", Seed);
        var entries = Open(shell);
        var first = entries.Detail!;
        var row = shell.Named<Button>("AddItemNote");
        if (byKey)
        {
            Assert.True(row.Focus(NavigationMethod.Tab));
            shell.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            shell.Settle();
        }
        else
        {
            shell.Press(row);
        }

        entries.Selected = entries.Rows.Single(item => item.Title == "github");
        shell.Settle();
        var next = entries.Detail!;
        if (byKey)
        {
            shell.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            shell.Settle();
        }
        else
        {
            shell.Release(shell.Named<Button>("AddItemNote"));
        }

        AssertNoPrompt(shell, next);
        shell.Tap(shell.Named<Button>("AddItemNote"));
        Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
        next.History.ToggleCommand.Execute(null);
        shell.Settle();
        Assert.True(next.History.IsOpen);
        AssertNoPrompt(shell, next);
        next.History.ToggleCommand.Execute(null);
        shell.Settle();
        shell.Tap(shell.Named<Button>("AddItemNote"));
        Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
        entries.Selected = entries.Rows.Single(item => item.Title == "Sample");
        shell.Settle();
        AssertNoPrompt(shell, entries.Detail!);
        Assert.False(first.IsEditing || next.IsEditing);
        shell.Tap(shell.Named<Button>("AddItemNote"));
        Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
        var current = entries.Detail!;
        shell.PressLock();
        AssertNoPrompt(shell, current);
    });

    [Fact]
    public Task Filled_masked_whitespace_and_noneditable_values_keep_their_own_clicks() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-populated-", Seed);
        using (var read = shell.Session.Read())
        {
            var vault = read.Vault!;
            var item = new EntryName(string.Empty, "Sample");
            vault.SetFields(item, [new FieldWrite("Whitespace", " ", Type: FieldType.Note),
                new FieldWrite("Export", "", Type: FieldType.File),
                new FieldWrite("Instructions", _sentinel),
                new FieldWrite("Alias", " ", Protect: false)]);
            vault.SetFieldsUnchecked(item, [new FieldWrite("otp", "", Protect: true)]);
        }
        var detail = Open(shell).Detail!;
        foreach (var name in new[] { "Whitespace", "Export", "Instructions", "Alias", "Held", "otp" })
        {
            var row = ItemEditTests.FieldRowOf(shell, name);
            WindowInput.Reveal(shell.Window, row);
            shell.Tap(row);
            AssertNoPrompt(shell, detail);
        }

        Assert.Null(RevealedValue.Shown);
        Assert.Equal(0, shell.Clipboard.SetCount);
        AutomationSurface.AssertNothingExposes(shell.Window, _sentinel);
    });

    [Fact]
    public Task A_note_keeps_Open_and_saves_only_the_confirmed_edit_in_history() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-note-history-", Seed);
        var detail = Open(shell).Detail!;
        var row = ItemEditTests.FieldRowOf(shell, "Instructions");
        var cell = Assert.Single(row.GetVisualDescendants().OfType<CopyableValue>());
        WindowInput.Reveal(shell.Window, cell);
        shell.Hover(cell);
        shell.Tap(cell.OpenButton);
        Assert.True(detail.ShowsOpenedNote);
        AssertNoPrompt(shell, detail);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(detail.ShowsOpenedNote);
        shell.Tap(row);
        Confirm(shell, detail);
        var editor = Assert.IsType<SecretEditor>(shell.Window.FocusManager!.GetFocusedElement());
        WindowInput.Type(shell.Window, _sentinel);
        AutomationSurface.AssertNothingExposes(shell.Window, _sentinel);
        using (var before = shell.Session.Read())
        {
            Assert.True(before.Vault!.IsFieldEmpty(detail.Name, "Instructions"));
            Assert.Empty(before.Vault.ReadHistory(detail.Name)!);
        }

        shell.Tap(shell.Named<Button>("SaveEdit"));
        Assert.False(detail.IsEditing);
        Assert.False(editor.ShowsValue);
        using var after = shell.Session.Read();
        Assert.Single(after.Vault!.ReadHistory(detail.Name)!);
        Assert.True(after.Vault.ReadField(detail.Name, "Instructions") == _sentinel);
        Assert.True(after.Vault.Fields(detail.Name)!.Single(field => field.Name == "Instructions").IsProtected);
        row = ItemEditTests.FieldRowOf(shell, "Instructions");
        WindowInput.Reveal(shell.Window, row);
        shell.Tap(row);
        AssertNoPrompt(shell, detail);
        Assert.Null(RevealedValue.Shown);
    });

    [Fact]
    public Task A_draft_still_needs_permission_before_the_empty_field_takes_focus() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-draft-", Seed);
        var detail = Open(shell).Detail!;
        detail.BeginSetTotpCommand.Execute(null);
        detail.NewTotp.Type('A');
        shell.Settle();

        void Ask()
        {
            var row = shell.Named<Button>("AddItemNote");
            WindowInput.Reveal(shell.Window, row);
            shell.Tap(row);
            shell.Tap(shell.Named<Button>("ConfirmEmptyEdit"));
            AssertNoPrompt(shell, detail);
            Assert.True(shell.Shell.HasDiscardPrompt);
            Assert.True(detail.NewTotp.HasValue);
        }

        Ask();
        shell.Shell.KeepDraftCommand.Execute(null);
        shell.Settle();
        Assert.True(detail.IsSettingTotp && detail.NewTotp.HasValue);
        Ask();
        shell.Shell.ConfirmDiscardCommand.Execute(null);
        shell.Settle();
        Assert.True(detail.IsEditing);
        Assert.False(detail.NewTotp.HasValue);
        Assert.True(shell.Named<SecretEditor>("DraftNotes").IsFocused);
    });

    [Fact]
    public Task Read_only_before_or_after_the_click_leaves_secrets_masked() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-read-only-", Seed);
        var detail = Open(shell).Detail!;
        var row = shell.Named<Button>("AddItemNote");
        shell.Tap(row);
        var confirm = shell.Named<Button>("ConfirmEmptyEdit");
        var path = shell.Session.VaultPath!;
        var attributes = File.GetAttributes(path);
        try
        {
            File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
            shell.Tap(confirm);
            AssertNoPrompt(shell, detail);
            shell.Tap(row);
            AssertNoPrompt(shell, detail);
            Assert.Null(RevealedValue.Shown);
        }
        finally
        {
            File.SetAttributes(path, attributes);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_newly_filled_secret_needs_its_own_confirmation_before_Edit_opens(bool password) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-late-value-", vault =>
            vault.CreateEntry(new VaultEntry { Title = "Blank", Kind = ItemKind.Login },
                [new FieldWrite("Token", "", Type: FieldType.Secret)], []));
        var detail = Open(shell, "Blank").Detail!;
        shell.Tap(shell.Named<FieldRow>("UrlRow"));
        Assert.False(shell.Named<TextBlock>("EmptyEditNotice").IsEffectivelyVisible);
        using (var read = shell.Session.Read())
        {
            var vault = read.Vault!;
            Assert.True(password
                ? vault.UpdateEntry(vault.Find(detail.Name)! with { Password = _sentinel })
                : vault.SetFields(detail.Name, [new FieldWrite("Token", _sentinel, Type: FieldType.Secret)]));
        }

        shell.Tap(shell.Named<Button>("ConfirmEmptyEdit"));
        Assert.False(detail.IsEditing);
        Assert.False(detail.NewPassword.HasValue);
        Assert.True(shell.Named<TextBlock>("EmptyEditNotice").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
        Confirm(shell, detail);
        Assert.True(shell.Named<TextBox>("DraftUrl").IsFocused);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_late_confirmation_cannot_edit_a_changed_or_removed_field(bool remove) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-changed-", Seed);
        var detail = Open(shell).Detail!;
        var row = ItemEditTests.FieldRowOf(shell, "Instructions");
        WindowInput.Reveal(shell.Window, row);
        shell.Tap(row);
        var confirm = shell.Named<Button>("ConfirmEmptyEdit");
        using (var read = shell.Session.Read())
        {
            Assert.True(remove ? read.Vault!.RemoveField(detail.Name, "Instructions")
                : read.Vault!.SetFields(detail.Name, [new FieldWrite("Instructions", _sentinel)]));
        }

        shell.Tap(confirm);
        AssertNoPrompt(shell, detail);
        Assert.Null(RevealedValue.Shown);
        AutomationSurface.AssertNothingExposes(shell.Window, _sentinel);
    });

    [Fact]
    public Task Zoom_and_a_narrow_right_to_left_window_keep_both_actions_reachable() => HeadlessSession.On(() =>
    {
        using var direction = PseudoLocale.RightToLeft();
        using var shell = new RenderedShell("keypaste-empty-zoom-", Seed);
        var detail = Open(shell).Detail!;
        var previous = InterfaceZoom.Percent;
        try
        {
            var target = shell.Named<Button>("AddItemNote");
            shell.Tap(target);
            Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
            shell.Window.Width = 860;
            InterfaceZoom.Set(200);
            shell.Settle();
            AssertPromptFits(shell);
            shell.Tap(shell.Named<Button>("CancelEmptyEdit"));
            AssertNoPrompt(shell, detail);
            WindowInput.Reveal(shell.Window, target);
            shell.Tap(target);
            AssertPromptFits(shell);
            Confirm(shell, detail);
            Assert.True(shell.Named<SecretEditor>("DraftNotes").IsFocused);
        }
        finally
        {
            InterfaceZoom.Set(previous);
        }
    });

    private static void AssertPromptFits(RenderedShell shell)
    {
        var frame = shell.Named<Border>("EmptyEditBox");
        Assert.Equal(shell.Window.FindResource("KpFormPad"), frame.Padding);
        var page = new Rect(shell.Window.Bounds.Size);
        Assert.True(page.Contains(frame.TranslatePoint(default, shell.Window)!.Value));
        Assert.True(page.Contains(frame.TranslatePoint(new Point(frame.Bounds.Width, frame.Bounds.Height), shell.Window)!.Value));
    }

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
    }

    private static void AssertNoPrompt(RenderedShell shell, EntryDetailViewModel detail)
    {
        Assert.False(detail.IsEditing);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button =>
            button.Name == "ConfirmEmptyEdit" && button.IsEffectivelyVisible);
    }

    private static void Confirm(RenderedShell shell, EntryDetailViewModel detail)
    {
        Assert.False(detail.IsEditing);
        Assert.Null(RevealedValue.Shown);
        Assert.Equal(0, shell.Clipboard.SetCount);
        AutomationSurface.AssertNothingExposes(shell.Window, _sentinel);
        var edit = shell.Named<Button>("ConfirmEmptyEdit");
        Assert.True(edit.IsEffectivelyVisible);
        Assert.Equal(Strings.Edit, ControlAutomationPeer.CreatePeerForElement(edit).GetName());
        Assert.True(shell.Named<Button>("CancelEmptyEdit").IsFocused);
        shell.Tap(edit);
        Assert.True(detail.IsEditing);
        Assert.False(shell.Window.IsVisualAncestorOf(edit));
        Assert.Equal(0, shell.Clipboard.SetCount);
    }

    private static void Seed(Core.Vault vault)
    {
        vault.CreateEntry(new VaultEntry { Title = "Sample", Kind = ItemKind.Login },
            [new FieldWrite("Alias", "", Protect: false, Type: FieldType.Text),
             new FieldWrite("Instructions", "", Type: FieldType.Note),
             new FieldWrite("Token", "", Type: FieldType.Secret),
             new FieldWrite("Protected", "", Protect: true, Type: FieldType.Text),
             new FieldWrite("Due", "", Protect: false, Type: FieldType.Date),
             new FieldWrite("Held", _sentinel, Type: FieldType.Secret)], []);
        vault.CreateEntry(new VaultEntry { Title = "Card", Kind = ItemKind.Card }, [], []);
    }

    private static EntriesViewModel Open(RenderedShell shell, string title = "Sample")
    {
        shell.Window.Width = 1400;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(item => item.Title == title);
        shell.Settle();
        return entries;
    }
}
