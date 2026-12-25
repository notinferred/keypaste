using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class SecretSelectionTests
{
    [Fact]
    public Task The_unlock_eye_keeps_the_caret_and_selection_but_never_allows_copy() => HeadlessSession.On(async () =>
    {
        using var screen = new RenderedUnlock();
        var field = await screen.OpenField("Password");
        var editor = field.Editor!;
        WindowInput.HoldCaret(editor);
        WindowInput.Click(screen.Window, field);
        WindowInput.Type(screen.Window, "eye9F2d9");
        WindowInput.Tap(screen.Window, field.Eye!);
        Assert.True(field.RevealCell!.IsRevealed);
        Assert.True(editor.Focus());
        WindowInput.Drain();
        Assert.True(editor.ShowsValue && editor.DrawsCaret);
        Assert.Equal(1, editor.Opacity);
        Press(screen.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(1, editor.SelectionLength);
        Assert.False(editor.CanCopy);
        Press(screen.Window, PhysicalKey.C, RawInputModifiers.Meta);
        Press(screen.Window, PhysicalKey.X, RawInputModifiers.Control);
        AssertPrivate(editor, "eye9F2d9");
        WindowInput.Type(screen.Window, "x");
        Assert.True(field.RevealCell.Rendered == "eye9F2dx");
        WindowInput.Deactivate(screen.Window);
        Assert.False(field.RevealCell.IsRevealed);
        Assert.False(editor.ShowsValue);
        Assert.False(editor.DrawsCaret);
    });

    [Fact]
    public Task A_drag_across_the_mask_selects_just_those_dots() => HeadlessSession.On(async () =>
    {
        using var screen = new RenderedUnlock();
        var field = await screen.OpenField("Password");
        var editor = field.Editor!;
        WindowInput.Click(screen.Window, field);
        WindowInput.Type(screen.Window, "abcdefgh");
        WindowInput.Reveal(screen.Window, editor);
        var dot = new FormattedText("•", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(editor.FontFamily), editor.FontSize, editor.Foreground);
        Point At(int position) => editor.TranslatePoint(
            new Point((dot.WidthIncludingTrailingWhitespace + editor.MaskSpacing) * position - editor.MaskSpacing, editor.Bounds.Height / 2), screen.Window)!.Value;

        byte Background()
        {
            using var frame = screen.Window.CaptureRenderedFrame()!;
            var point = At(4) - new Vector(0, dot.Height / 2 - 1);
            var scale = screen.Window.RenderScaling;
            return FramePixels.Read(frame, pixels => pixels.Row((int)(point.Y * scale))[4 * (int)(point.X * scale)]);
        }

        var background = Background();
        screen.Window.MouseDown(At(6), MouseButton.Left);
        screen.Window.MouseMove(At(2), RawInputModifiers.LeftMouseButton);
        screen.Window.MouseUp(At(2), MouseButton.Left);
        WindowInput.Drain();
        Assert.Equal(2, editor.SelectionStart);
        Assert.Equal(4, editor.SelectionLength);
        Assert.NotEqual(background, Background());
        AssertPrivate(editor, "abcdefgh");
        AssertPrivate(editor, "cdef");
        WindowInput.Type(screen.Window, "!");
        Assert.Equal("•••••", editor.Drawn);
        Assert.Equal(3, editor.Caret);
    });

    [Theory]
    [InlineData(RawInputModifiers.Meta)]
    [InlineData(RawInputModifiers.Control)]
    public Task A_selected_unlock_password_is_replaced_inside_its_mask(RawInputModifiers command) => HeadlessSession.On(async () =>
    {
        using var screen = new RenderedUnlock();
        var field = await screen.OpenField("Password");
        WindowInput.Click(screen.Window, field);
        WindowInput.Type(screen.Window, "protected");
        Press(screen.Window, PhysicalKey.A, command);
        Assert.Equal(9, field.Editor!.SelectionLength);
        AssertPrivate(field.Editor, "protected");
        Press(screen.Window, PhysicalKey.C, command);
        Press(screen.Window, PhysicalKey.X, command);
        Assert.Equal("•••••••••", field.Editor.Drawn);
        WindowInput.Type(screen.Window, "ok");
        Assert.Equal("••", field.Editor.Drawn);
        Assert.Equal(2, field.Editor.Caret);
        AutomationSurface.AssertNothingExposes(screen.Window, "protected");
    });

    [Theory]
    [InlineData("ReplacementPassword", "{PASSWORD}")]
    [InlineData("ReplacementPassword", "{S:OLD_PASSWORD}")]
    [InlineData("EditedFieldValue", "{S:API_TOKEN}")]
    [InlineData("EditedFieldValue", "{S:INDIRECT}")]
    [InlineData("EditedFieldValue", "{S:OLD_TOKEN}")]
    public Task Copy_refuses_a_draft_that_refers_back_to_its_own_saved_value(string name, string reference) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-editor-loop-", vault =>
        {
            var item = new EntryName(string.Empty, "github");
            var target = item with { Uuid = vault.EntryUuid(item) };
            Assert.True(vault.SetFields(item,
            [
                new FieldWrite("INDIRECT", "{S:API_TOKEN}", Type: FieldType.Secret),
                new FieldWrite("OLD_PASSWORD", FieldReferences.To(target, "password"), Type: FieldType.Reference),
                new FieldWrite("OLD_TOKEN", FieldReferences.To(target, "API_TOKEN"), Type: FieldType.Reference),
            ]));
        });
        var editor = shell.OpenEditor(name);
        var draft = Assert.IsType<SecretField>(editor.Sink);
        draft.Replace("before" + reference + "after");
        shell.Settle();
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(1, editor.SelectionLength);
        shell.Clipboard.Plant("unchanged");
        Press(shell.Window, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == "unchanged");
        Assert.True(draft.Holds("before" + reference + "after"));
        Assert.Equal(1, editor.SelectionLength);
    });

    [Theory]
    [InlineData("ReplacementPassword", RawInputModifiers.Meta)]
    [InlineData("EditedFieldValue", RawInputModifiers.Control)]
    public Task Copy_fills_the_whole_password_draft_from_the_saved_item_or_leaves_the_clipboard_alone(string name, RawInputModifiers command) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor(name);
        var detail = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        detail.DraftUsername = "not saved";
        var draft = Assert.IsType<SecretField>(editor.Sink);
        draft.Replace("prefix-{USERNAME}-suffix");
        shell.Settle();
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(1, editor.SelectionLength);
        Press(shell.Window, PhysicalKey.C, command);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Clipboard.Content == "prefix-me-suffix");
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.True(draft.Holds("prefix-{USERNAME}-suffix"));
        draft.Replace("{S:MISSING}");
        shell.Settle();
        Press(shell.Window, PhysicalKey.C, command);
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == "prefix-me-suffix");
        Assert.True(detail.IsEditing);
        var saved = shell.Session.Unlocked!.Find(new EntryName(string.Empty, "github"));
        Assert.True(saved?.Username == "me" && saved.Password == RenderedShell.Current);
    });

    [Theory]
    [InlineData("ReplacementPassword", RawInputModifiers.Control)]
    [InlineData("ReplacementPassword", RawInputModifiers.Meta)]
    [InlineData("EditedFieldValue", RawInputModifiers.Control)]
    [InlineData("EditedFieldValue", RawInputModifiers.Meta)]
    public Task Copy_in_a_visible_password_editor_takes_the_whole_current_value(string name, RawInputModifiers command) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor(name);
        var original = name == "ReplacementPassword" ? RenderedShell.Current : RenderedShell.FieldValue;
        Assert.True(editor.ShowsValue);
        WindowInput.Type(shell.Window, "!");
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(1, editor.SelectionLength);
        AssertPrivate(editor, original + "!");
        Press(shell.Window, PhysicalKey.X, command);
        Press(shell.Window, PhysicalKey.Insert, RawInputModifiers.Control);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.Equal(original.Length + 1, editor.Sink!.Length);
        Press(shell.Window, PhysicalKey.C, command);
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == original + "!");
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting);
        Assert.Equal(1, editor.SelectionLength);
        WindowInput.Type(shell.Window, "xy");
        Assert.Equal(original.Length + 2, editor.Sink.Length);
        Assert.Equal(0, editor.SelectionLength);
        Press(shell.Window, PhysicalKey.C, command);
        Assert.True(shell.Clipboard.Content == original + "xy");
        Press(shell.Window, PhysicalKey.A, command);
        Assert.Equal(original.Length + 2, editor.SelectionLength);
        Press(shell.Window, PhysicalKey.C, command);
        Assert.Equal(3, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == original + "xy");
        shell.Clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Null(shell.Clipboard.Content);
    });

    [Fact]
    public Task A_new_password_stays_off_the_clipboard_even_with_the_eye_on() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var field = shell.OpenField("NewEntryPassword");
        WindowInput.Click(shell.Window, field);
        WindowInput.Type(shell.Window, "new8f319");
        WindowInput.Tap(shell.Window, field.Eye!);
        var editor = field.Editor!;
        Assert.True(editor.Focus());
        Press(shell.Window, PhysicalKey.A, RawInputModifiers.Meta);
        Assert.True(editor.ShowsValue);
        Assert.Equal(8, editor.SelectionLength);
        Assert.False(editor.CanCopy);
        Press(shell.Window, PhysicalKey.C, RawInputModifiers.Meta);
        Press(shell.Window, PhysicalKey.X, RawInputModifiers.Control);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.Equal(8, editor.SelectionLength);
        AssertPrivate(editor, "new8f319");
    });

    [Theory]
    [InlineData(FieldType.PrivateKey)]
    [InlineData(FieldType.OneTimeCode)]
    [InlineData(FieldType.Note)]
    public Task Changing_a_protected_field_to_a_password_does_not_grant_Copy_during_an_edit(FieldType type) => HeadlessSession.On(() =>
    {
        const string name = "Configured value";
        const string value = "setup7f4189";
        using var shell = new RenderedShell("keypaste-edit-type-", vault =>
        {
            var item = new EntryName(string.Empty, "github");
            Assert.True(vault.AddField(item, new FieldWrite(name, value, Type: type)));
            Assert.Equal(type == FieldType.Note, vault.SetNoteHidden(item, name, hidden: type == FieldType.Note));
        });
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        shell.Settle();
        var editor = shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(control =>
            control.IsEffectivelyVisible && control.DataContext is EditedFieldRow { OpenedName: name });
        var row = Assert.IsType<EditedFieldRow>(editor.DataContext);
        Assert.True(editor.Focus());
        CheckCopy();
        row.Type = FieldType.Secret;
        shell.Settle();
        Assert.True(editor.Focus());
        CheckCopy();

        void CheckCopy()
        {
            Press(shell.Window, PhysicalKey.A, RawInputModifiers.Control);
            Assert.True(editor.ShowsValue);
            Assert.Equal(value.Length, editor.SelectionLength);
            Assert.False(editor.CanCopy);
            Press(shell.Window, PhysicalKey.C, RawInputModifiers.Control);
            Press(shell.Window, PhysicalKey.X, RawInputModifiers.Meta);
            Assert.True(row.Value.Holds(value));
            Assert.Equal(0, shell.Clipboard.SetCount);
            AssertPrivate(editor, value);
        }
    });

    [Fact]
    public Task A_generated_replacement_clears_a_stale_selection_and_accepts_a_new_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        var value = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.NewPassword;
        Press(shell.Window, PhysicalKey.A, RawInputModifiers.Meta);
        using var generated = new SecretBuffer();
        var text = new string('q', RenderedShell.Current.Length);
        generated.Append(text);
        value.TakeGenerated(generated);
        shell.Settle();
        Assert.Equal(0, editor.SelectionLength);
        Assert.True(value.IsGenerated);
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        WindowInput.Type(shell.Window, "!");
        Assert.True(value.Holds(text[..^1] + "!"));
        Assert.False(value.IsGenerated);
        Assert.Equal(0, editor.SelectionLength);
    });

    [Fact]
    public Task A_failed_paste_keeps_a_selection_and_a_successful_paste_replaces_it_once() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        var detail = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        shell.Clipboard.Plant("refused\0input");
        Press(shell.Window, PhysicalKey.V, RawInputModifiers.Control);
        await editor.PasteCompleted;
        Assert.True(detail.NewPassword.Holds(RenderedShell.Current));
        Assert.Equal(2, editor.SelectionLength);
        shell.Clipboard.Plant("!");
        Press(shell.Window, PhysicalKey.V, RawInputModifiers.Control);
        await editor.PasteCompleted;
        Assert.True(detail.NewPassword.Holds(RenderedShell.Current[..^2] + "!"));
        Assert.Equal(RenderedShell.Current.Length - 1, editor.Caret);
        Assert.Equal(0, editor.SelectionLength);
    });

    [Fact]
    public Task A_multiline_selection_is_deleted_without_putting_notes_on_the_clipboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.OpenEditor("ReplacementPassword");
        var detail = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        detail.AddNoteCommand.Press();
        shell.Settle();
        var editor = shell.Named<SecretEditor>("DraftNotes");
        detail.NewNotes.Replace("before\nafter");
        shell.Settle();
        Assert.True(editor.Focus());
        Press(shell.Window, PhysicalKey.Home);
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Press(shell.Window, PhysicalKey.C, RawInputModifiers.Control);
        Press(shell.Window, PhysicalKey.X, RawInputModifiers.Control);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.True(detail.NewNotes.Holds("before\nafter"));
        Press(shell.Window, PhysicalKey.Delete);
        Assert.True(detail.NewNotes.Holds("beforafter"));
    });

    [Theory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public Task A_masked_selection_cannot_wake_or_copy_the_password(RawInputModifiers command) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        var detail = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.True(editor.CanCopy);
        detail.EditSecrets.MaskFor(EditMasks.Timer);
        shell.Settle();
        Assert.False(editor.CanCopy);
        var menu = shell.Commands.Menus.Single(group => group.Header == Resources.Strings.EditMenu).Entries.OfType<AppCommand>();
        var copy = menu.Single(item => item.Header == Resources.Strings.Copy);
        Assert.False(copy.CanRun());
        copy.Run();
        Assert.False(menu.Single(item => item.Header == Resources.Strings.Cut).CanRun());
        var modifier = command == RawInputModifiers.Meta ? PhysicalKey.MetaLeft : PhysicalKey.ControlLeft;
        shell.Window.KeyPressQwerty(modifier, command);
        Press(shell.Window, PhysicalKey.C, command);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.False(editor.ShowsValue);
        Press(shell.Window, PhysicalKey.X, command);
        Press(shell.Window, PhysicalKey.Insert, RawInputModifiers.Control);
        Press(shell.Window, PhysicalKey.Delete, RawInputModifiers.Shift);
        Assert.Equal(1, editor.SelectionLength);
        Assert.True(detail.NewPassword.Holds(RenderedShell.Current));
        Press(shell.Window, PhysicalKey.A, command);
        Assert.Equal(RenderedShell.Current.Length, editor.SelectionLength);
        Assert.False(editor.ShowsValue);
        shell.Window.KeyPressQwerty(PhysicalKey.C, command);
        shell.Window.KeyPressQwerty(PhysicalKey.C, command);
        WindowInput.Drain();
        Assert.False(editor.ShowsValue);
        detail.EditSecrets.Touched();
        Assert.True(editor.ShowsValue);
        shell.Window.KeyPressQwerty(PhysicalKey.C, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.C, command);
        shell.Window.KeyReleaseQwerty(modifier, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.False(copy.CanRun());
        copy.Run();
        Assert.Equal(0, shell.Clipboard.SetCount);
        Press(shell.Window, PhysicalKey.C, command);
        Assert.True(shell.Clipboard.Content == RenderedShell.Current);
        shell.PressLock();
        Assert.Null(shell.Clipboard.Content);
        Assert.False(editor.CanCopy);
    });

    [Theory]
    [InlineData("ReplacementPassword", "SaveEdit")]
    [InlineData("ReplacementPassword", "CancelEdit")]
    [InlineData("ReplacementPassword", "ReplacementPasswordGenerate")]
    [InlineData("EditedFieldValue", "EditedFieldType")]
    [InlineData("EditedFieldValue", "EditedFieldMenu")]
    public Task An_edits_actions_cannot_copy_or_reveal_a_masked_password(string field, string action) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor(field);
        var detail = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        var row = editor.FindAncestorOfType<FieldRow>()!;
        WindowInput.Reveal(shell.Window, row);
        if (action == "EditedFieldType")
        {
            // A saved field shows its type chip once its menu asked for it.
            Assert.IsType<EditedFieldRow>(editor.DataContext).ChangeTypeCommand.Press();
            shell.Settle();
            Assert.Single(row.GetVisualDescendants().OfType<Button>(), item => item.Name == action).Flyout!.Hide();
            shell.Settle();
        }

        var button = action is "SaveEdit" or "CancelEdit" ? shell.Named<Button>(action)
            : Assert.Single(row.GetVisualDescendants().OfType<Button>(), item => item.Name == action);
        Assert.True(button.Focus(NavigationMethod.Tab));
        detail.EditSecrets.MaskFor(EditMasks.Timer);
        shell.Settle();
        Assert.True(button.IsFocused);
        Assert.False(editor.ShowsValue);

        var copy = shell.Commands.Menus.Single(group => group.Header == Resources.Strings.EditMenu)
            .Entries.OfType<AppCommand>().Single(item => item.Header == Resources.Strings.Copy);
        Press(shell.Window, PhysicalKey.C, RawInputModifiers.Meta);
        Press(shell.Window, PhysicalKey.C, RawInputModifiers.Control);
        Press(shell.Window, PhysicalKey.X, RawInputModifiers.Control);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.False(copy.CanRun());
        copy.Run();
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.True(detail.IsEditMasked);
        Assert.False(editor.ShowsValue);
    });

    [Fact]
    public Task The_Edit_menu_selects_and_pastes_under_the_mask_after_it_hides_the_password() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        var edit = shell.Commands.Menus.Single(group => group.Header == Resources.Strings.EditMenu);
        var select = edit.Entries.OfType<AppCommand>().Single(item => item.Header == Resources.Strings.SelectAll);
        RevealedValue.HideShown();
        shell.Settle();
        Assert.True(editor.IsFocused);
        Assert.False(editor.ShowsValue);
        Assert.True(select.CanRun());
        select.Run();
        shell.Settle();
        Assert.Equal(RenderedShell.Current.Length, editor.SelectionLength);
        Assert.True(editor.HasCaret);
        Assert.False(editor.ShowsValue);
        Assert.False(editor.CanCopy);
        Press(shell.Window, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal(0, shell.Clipboard.SetCount);

        var paste = edit.Entries.OfType<AppCommand>().Single(item => item.Header == Resources.Strings.Paste);
        var draft = Assert.IsType<SecretField>(editor.Sink);
        await Paste("refused\0input");
        Assert.Equal(RenderedShell.Current.Length, editor.SelectionLength);
        Assert.True(draft.Holds(RenderedShell.Current));
        await Paste("replacement");
        Assert.Equal(0, editor.SelectionLength);
        Assert.Equal("replacement".Length, editor.Caret);
        Assert.True(draft.Holds("replacement"));

        async Task Paste(string text)
        {
            shell.Clipboard.Plant(text);
            RevealedValue.HideShown();
            Assert.True(paste.CanRun());
            paste.Run();
            await editor.PasteCompleted;
            shell.Settle();
            Assert.True(editor.HasCaret);
            Assert.False(editor.ShowsValue);
            Assert.False(editor.CanCopy);
        }
    });

    [Fact]
    public Task A_backwards_drag_over_an_edited_password_replaces_only_the_selection() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        var detail = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!;
        detail.NewPassword.Replace("abcdefghij");
        shell.Settle();
        WindowInput.Reveal(shell.Window, editor);
        using var line = new TextLayout("abcdefghij", new Typeface(editor.FontFamily), editor.FontSize, editor.Foreground);
        Point At(int position) => editor.TranslatePoint(new Point(line.HitTestTextPosition(position).Left + 1, editor.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(At(8), MouseButton.Left);
        shell.Window.MouseMove(At(3), RawInputModifiers.LeftMouseButton);
        shell.Window.MouseUp(At(3), MouseButton.Left);
        WindowInput.Drain();
        Assert.Equal(3, editor.SelectionStart);
        Assert.Equal(5, editor.SelectionLength);
        AssertPrivate(editor, "defgh");
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(6, editor.SelectionLength);
        Press(shell.Window, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.True(shell.Clipboard.Content == "abcdefghij");
        WindowInput.Type(shell.Window, "!");
        Assert.True(detail.NewPassword.Holds("ab!ij"));
        Assert.Equal(3, editor.Caret);
        Assert.Equal(0, editor.SelectionLength);
    });

    [Fact]
    public Task Selection_deletes_whole_text_elements_after_crossing_the_anchor() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        var value = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.NewPassword;
        const string accent = "e\u0301";
        const string joined = "\U0001f469\u200d\U0001f4bb";
        value.Replace("A" + accent + joined + "B");
        shell.Settle();
        Press(shell.Window, PhysicalKey.ArrowLeft);
        Press(shell.Window, PhysicalKey.ArrowLeft);
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(accent.Length, editor.SelectionLength);
        Press(shell.Window, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Assert.Equal(0, editor.SelectionLength);
        Press(shell.Window, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Assert.Equal(joined.Length, editor.SelectionLength);
        Press(shell.Window, PhysicalKey.Backspace);
        Assert.True(value.Holds("A" + accent + "B"));
        Assert.Equal(1 + accent.Length, editor.Caret);
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Press(shell.Window, PhysicalKey.Delete);
        Assert.True(value.Holds("AB"));
    });

    [Fact]
    public Task Blinking_does_not_ask_for_another_copy_of_the_password() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        using var buffer = new SecretBuffer();
        buffer.Append(RenderedShell.Current);
        var source = new CountingReveal(buffer);
        editor.Sink = new FormSecret(() => buffer, edit => edit(), _ => Task.CompletedTask, () => source);
        editor.CaretBlinkInterval = TimeSpan.FromMilliseconds(300);
        shell.Frame();
        var before = source.Reads;
        Assert.True(before > 0);
        await Eventually.HoldsAsync(() => !editor.DrawsCaret, TimeSpan.FromSeconds(3), "The caret never blinked.");
        shell.Frame();
        Assert.Equal(before, source.Reads);
    });

    [Fact]
    public Task Only_the_caret_blinks_and_an_edit_makes_it_visible_again() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor("ReplacementPassword");
        Assert.Equal(new TextBox().CaretBlinkInterval, editor.CaretBlinkInterval);
        Assert.True(editor.CaretBlinkInterval > TimeSpan.Zero);
        var value = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.NewPassword;
        value.Replace("abcdef");
        WindowInput.HoldCaret(editor);
        WindowInput.Drain();
        Assert.True(editor.DrawsCaret);
        var lit = shell.Frame();
        var box = lit.Of(editor, shell.Window);
        editor.ClearValue(SecretEditor.CaretBlinkIntervalProperty);
        await Eventually.HoldsAsync(() => !editor.DrawsCaret, TimeSpan.FromSeconds(3), "The caret never blinked.");
        Assert.True(editor.HasCaret && editor.ShowsValue);
        var dim = shell.Frame();
        Assert.True(lit.Shape(box).Count(pixel => pixel) > dim.Shape(box).Count(pixel => pixel));
        Assert.True(dim.Shows("abcdef", TextStyle.Of(editor), box));
        WindowInput.Type(shell.Window, "g");
        Assert.True(editor.DrawsCaret);
        Press(shell.Window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.False(editor.DrawsCaret);
        WindowInput.Deactivate(shell.Window);
        Assert.False(editor.HasCaret);
        Assert.False(editor.ShowsValue);
        editor.Copy();
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    private static void AssertPrivate(SecretEditor editor, string sentinel)
    {
        var peer = ControlAutomationPeer.CreatePeerForElement(editor);
        Assert.Null(peer.GetProvider<IValueProvider>());
        Assert.Null(peer.GetProvider<ISelectionProvider>());
        AutomationSurface.AssertNothingExposes(Assert.IsAssignableFrom<Window>(TopLevel.GetTopLevel(editor)), sentinel);
    }

    private sealed class CountingReveal(SecretBuffer buffer) : IRevealSource
    {
        internal int Reads { get; private set; }

        public int MaskedLength => buffer.Length;

        public string Reveal()
        {
            Reads++;
            return new string(buffer.Value);
        }

        public void Conceal()
        {
        }
    }

    private static void Press(TopLevel window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        WindowInput.Drain();
    }
}
