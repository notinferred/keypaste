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

    [Theory]
    [InlineData(false, RawInputModifiers.Control)]
    [InlineData(true, RawInputModifiers.Meta)]
    public Task A_range_in_an_open_note_never_copies_or_survives_dismissal(bool locking, RawInputModifiers command) => HeadlessSession.On(() =>
    {
        var body = _first + "\n" + _second;
        using var shell = WithNote(body);
        var detail = shell.OpenPane();
        var cell = Assert.Single(ItemEditTests.FieldRowOf(shell, _label).GetVisualDescendants().OfType<CopyableValue>());
        Assert.True(cell.OpenButton.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        var note = Assert.IsType<OpenedNote>(detail.OpenedNote);
        var lines = shell.Named<SelectableReveal>("OpenedNoteText");
        Assert.True(shell.Named<Button>("CloseOpenedNote").IsFocused);
        Press(shell, PhysicalKey.A, command);
        Assert.True(lines.IsFocused);
        Assert.Equal(body.Length, lines.SelectionLength);
        Assert.Equal(0, lines.SelectionStart);
        Press(shell, PhysicalKey.ArrowLeft);
        Assert.Equal(0, lines.SelectionLength);
        Press(shell, PhysicalKey.End, RawInputModifiers.Shift);
        Assert.Equal(_first.Length, lines.SelectionLength);
        Press(shell, PhysicalKey.C, command);
        Press(shell, PhysicalKey.X, command);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.True(lines.IsRevealed && lines.Rendered == body);
        Assert.Equal(_first.Length, lines.SelectionLength);
        var peer = ControlAutomationPeer.CreatePeerForElement(lines);
        Assert.Null(peer.GetProvider<ISelectionProvider>());
        Assert.Null(peer.GetProvider<IValueProvider>());
        AutomationSurface.AssertNothingExposes(shell.Window, _first);
        AutomationSurface.AssertNothingExposes(shell.Window, _second);

        if (locking)
        {
            shell.PressLock();
        }
        else
        {
            WindowInput.Escape(shell.Window);
            shell.Settle();
            Assert.True(cell.OpenButton.IsFocused);
        }

        Assert.Equal(0, lines.SelectionLength);
        Assert.False(lines.IsRevealed);
        Assert.Null(note.Reveal());
        Assert.Null(detail.OpenedNote);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task A_long_open_note_scrolls_to_either_end_and_Tab_returns_to_Close() => HeadlessSession.On(() =>
    {
        var body = _first + "\n" + new string('x', 2600) + "\n" + _second;
        using var shell = WithNote(body);
        shell.OpenPane();
        var cell = Assert.Single(ItemEditTests.FieldRowOf(shell, _label).GetVisualDescendants().OfType<CopyableValue>());
        Assert.True(cell.OpenButton.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        var lines = shell.Named<SelectableReveal>("OpenedNoteText");
        var viewport = lines.GetVisualAncestors().OfType<ScrollViewer>().First();
        Assert.True(viewport.Extent.Height > viewport.Viewport.Height);
        using var layout = new TextLayout(body, new Typeface(lines.FontFamily), lines.RenderedFontSize, lines.Foreground, TextAlignment.Left,
            TextWrapping.Wrap, maxWidth: lines.Bounds.Width);
        Point At(int index) => lines.TranslatePoint(layout.HitTestTextPosition(index).TopLeft + new Point(1, 5), shell.Window)!.Value;
        shell.Window.MouseDown(At(1), MouseButton.Left);
        shell.Window.MouseMove(At(_first.Length + 6), RawInputModifiers.LeftMouseButton);
        shell.Window.MouseUp(At(_first.Length + 6), MouseButton.Left);
        shell.Settle();
        Assert.Equal(1, lines.SelectionStart);
        Assert.Equal(_first.Length + 5, lines.SelectionLength);
        Press(shell, PhysicalKey.End, RawInputModifiers.Shift | RawInputModifiers.Control);
        Assert.Equal(body.Length - 1, lines.SelectionLength);
        Assert.Equal(viewport.Extent.Height, viewport.Offset.Y + viewport.Viewport.Height, 1.0);
        Press(shell, PhysicalKey.Home, RawInputModifiers.Control);
        Assert.Equal(0, viewport.Offset.Y);
        Press(shell, PhysicalKey.Tab);
        Assert.True(shell.Named<Button>("CloseOpenedNote").IsFocused);
        Assert.Equal(0, lines.SelectionLength);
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

    private static RenderedShell WithNote(string body) => new("keypaste-note-selection-", vault =>
        Assert.True(vault.AddField(new EntryName(string.Empty, "github"), new FieldWrite(_label, body, Type: FieldType.Note))));

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
    }
}
