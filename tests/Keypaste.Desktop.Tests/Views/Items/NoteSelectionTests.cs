using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class NoteSelectionTests
{
    private const string _label = "Runbook";
    private const string _first = "tokenf2dd4 on the first line";
    private const string _second = "sentinel9c31 on the next";

    /// <summary>A readable note of either kind is text: a part of it can be selected and copied, through the clipboard that clears itself.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_part_of_a_readable_note_is_selected_and_copied(bool own) => HeadlessSession.On(async () =>
    {
        using var shell = WithNote(_first + "\n" + _second);
        shell.OpenPane();
        var note = Row(shell, own).GetVisualDescendants().OfType<SelectableValueText>().Single(text => text.IsEffectivelyVisible);
        Assert.Equal(_first + "\n" + _second, note.Text);
        Assert.True(note.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.Home);
        Press(shell, PhysicalKey.End, RawInputModifiers.Shift);
        Assert.Equal(_first, note.SelectedText);

        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        await Session.JourneyDriver.Until(() => shell.Clipboard.Content is not null);
        Assert.Equal(_first, shell.Clipboard.Content);
        Assert.True(shell.Shell.Clipboard.IsCounting);
    });

    /// <summary>However long a note is, its row, a selection of all of it, Copy and Edit each hold the whole of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_long_note_is_whole_in_its_row_a_selection_a_copy_and_Edit(bool own) => HeadlessSession.On(async () =>
    {
        var body = string.Join('\n', Enumerable.Range(1, 300).Select(line => $"{line} " + new string('w', 70))) + "\nthe last line";
        Assert.True(body.Length > 20_000);
        using var shell = WithNote(body);
        var detail = shell.OpenPane();
        var row = Row(shell, own);
        var note = row.GetVisualDescendants().OfType<SelectableValueText>().Single(text => text.IsEffectivelyVisible);
        Assert.Equal(body, note.Text);
        Assert.True(note.Focus(NavigationMethod.Tab));
        note.SelectAll();
        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        await Session.JourneyDriver.Until(() => shell.Clipboard.Content is not null);
        Assert.Equal(body, shell.Clipboard.Content);

        shell.Clipboard.Plant("other");
        row.GetVisualDescendants().OfType<CopyableValue>().Single().Copy();
        await Session.JourneyDriver.Until(() => shell.Clipboard.Content != "other");
        Assert.Equal(body, shell.Clipboard.Content);

        detail.EditCommand.Press();
        shell.Settle();
        Assert.True((own ? detail.NewNotes : detail.AllEditedFields.Single(field => field.OpenedName == _label).Value).Holds(body));
    });

    /// <summary>A hidden note is dots with Reveal: shown, its lines are drawn and never text to select, and Copy takes the whole of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_hidden_note_is_never_text_and_copy_takes_it_whole(bool own) => HeadlessSession.On(async () =>
    {
        const string body = _first + "\n" + _second;
        using var shell = WithNote(body, hidden: true);
        shell.OpenPane();
        var row = Row(shell, own);
        var cell = Assert.Single(row.GetVisualDescendants().OfType<CopyableValue>());
        AssertHidden();
        shell.Toggle(cell.RevealToggle);
        Assert.Equal(body, cell.GetVisualDescendants().OfType<RevealedValue>().Single().Rendered);
        AssertHidden();

        Assert.True(row.Focus(NavigationMethod.Tab));
        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        await Session.JourneyDriver.Until(() => shell.Clipboard.Content is not null);
        Assert.Equal(body, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);

        void AssertHidden()
        {
            Assert.DoesNotContain(cell.GetVisualDescendants().OfType<SelectableTextBlock>(), text => !string.IsNullOrEmpty(text.Text));
            AutomationSurface.AssertNothingExposes(shell.Window, _first);
            AutomationSurface.AssertNothingExposes(shell.Window, _second);
        }
    });

    [Fact]
    public Task A_custom_note_takes_a_multiline_replacement_but_cannot_copy_its_contents() => HeadlessSession.On(() =>
    {
        using var shell = WithNote(_first + "\n" + _second);
        var detail = shell.OpenPane();
        detail.EditCommand.Press();
        shell.Settle();
        var editor = shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(control =>
            control.IsEffectivelyVisible && control.DataContext is EditedFieldRow { OpenedName: _label });
        var row = Assert.IsType<EditedFieldRow>(editor.DataContext);
        Assert.True(editor.Focus());
        Press(shell, PhysicalKey.Home, RawInputModifiers.Control);
        Press(shell, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        Assert.Equal(_first.Length + 1, editor.SelectionLength);
        Press(shell, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.False(editor.CanCopy);
        shell.Clipboard.Plant("alpha\nbeta\nend");
        Press(shell, PhysicalKey.V, RawInputModifiers.Meta);
        Assert.True(row.Value.Holds("alpha\nbeta\nend" + _second));
        Assert.Equal(0, editor.SelectionLength);
        Assert.Equal("alpha\nbeta\nend".Length, editor.Caret);
        Press(shell, PhysicalKey.Home, RawInputModifiers.Shift);
        WindowInput.Enter(shell.Window);
        Assert.True(row.Value.Holds("alpha\nbeta\n\n" + _second));
        Assert.True(detail.IsEditing);
    });

    private static FieldRow Row(RenderedShell shell, bool own) => own ? shell.Named<FieldRow>("NotesRow") : ItemEditTests.FieldRowOf(shell, _label);

    private static RenderedShell WithNote(string body, bool hidden = false) => new("keypaste-note-selection-", vault =>
    {
        var item = new EntryName(string.Empty, "github");
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(item, new ItemEdit { Notes = body }).Outcome);
        Assert.True(vault.AddField(item, new FieldWrite(_label, body, Type: FieldType.Note)));
        Assert.Equal(hidden, vault.SetNoteHidden(item, "Notes", hidden));
        Assert.Equal(hidden, vault.SetNoteHidden(item, _label, hidden));
    });

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
    }
}
