using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// Every text field edits as text does everywhere (DESIGN Interaction 25): a click places the insertion point, a double-click takes a word and a
/// triple-click the value, the editing chords work and the menu offers Cut, Copy, Paste and Select all; a hidden field offers no Cut or Copy while
/// masked, and its chords copy nothing.
/// </summary>
[Trait("Level", "UI")]
public sealed class EditingStandardsTests
{
    private static RawInputModifiers Command =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

    /// <summary>Opens github and edits in place the one field whose input is <paramref name="name"/>, since one field is edited at a time.</summary>
    private static (RenderedShell Shell, EntryDetailViewModel Item) Editing(string name)
    {
        var shell = new RenderedShell("keypaste-editing-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        var part = name switch
        {
            "DraftTitle" => ItemParts.Title,
            "DraftUsername" => ItemParts.Username,
            "DraftUrl" => ItemParts.Url,
            "DraftNotes" => ItemParts.Notes,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "no such text field on an item"),
        };
        entries.Detail!.EditPartCommand.Press(part);
        RenderedShell.Drain();
        return (shell, entries.Detail);
    }

    /// <summary>The text box a field is typed in: the box itself, or the one inside a username's suggesting box.</summary>
    private static TextBox BoxOf(RenderedShell shell, string name) =>
        shell.Named<Control>(name) as TextBox ?? shell.Named<Control>(name).GetVisualDescendants().OfType<TextBox>().First();

    private static void Chord(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    private static void Clicks(RenderedShell shell, Point at, int count)
    {
        for (var click = 0; click < count; click++)
        {
            shell.Window.MouseDown(at, MouseButton.Left);
            shell.Window.MouseUp(at, MouseButton.Left);
        }

        RenderedShell.Drain();
    }

    public static TheoryData<string> TextFields => new() { "DraftTitle", "DraftUsername", "DraftUrl", "DraftNotes" };

    [Theory]
    [MemberData(nameof(TextFields))]
    public Task A_click_places_the_caret_a_double_click_takes_a_word_and_a_triple_click_the_value(string name) => HeadlessSession.On(() =>
    {
        var (shell, _) = Editing(name);
        using var _ = shell;
        var box = BoxOf(shell, name);
        box.Text = "alpha beta";
        RenderedShell.Drain();
        shell.Frame();

        var start = box.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().First();
        var first = start.TranslatePoint(new Point(start.Bounds.Width > 0 ? Math.Min(3, start.Bounds.Width / 4) : 3, start.Bounds.Height / 2), shell.Window)!.Value;

        Clicks(shell, first, 1);
        Assert.True(box.IsFocused, $"a click left {name} without the keyboard");
        Assert.Equal(box.SelectionStart, box.SelectionEnd);
        Assert.True(box.CaretIndex <= 1, $"a click at {name}'s start put the caret at {box.CaretIndex}");

        // Apart from the click before, so the platform does not count these as its third and fourth.
        Thread.Sleep(600);
        Clicks(shell, first, 2);
        Assert.Equal("alpha", box.SelectedText);

        Thread.Sleep(600);
        Clicks(shell, first, 3);
        Assert.Equal("alpha beta", box.SelectedText);
    });

    [Theory]
    [MemberData(nameof(TextFields))]
    public Task The_editing_chords_select_all_cut_paste_undo_and_redo(string name) => HeadlessSession.On(() =>
    {
        var (shell, _) = Editing(name);
        using var _ = shell;
        var box = BoxOf(shell, name);
        box.Focus();
        box.Text = string.Empty;
        RenderedShell.Drain();
        WindowInput.Type(shell.Window, "word");
        RenderedShell.Drain();
        Assert.Equal("word", box.Text);

        Chord(shell, PhysicalKey.A, Command);
        Assert.Equal("word", box.SelectedText);

        Chord(shell, PhysicalKey.Z, Command);
        Assert.NotEqual("word", box.Text);

        Chord(shell, PhysicalKey.Z, Command | RawInputModifiers.Shift);
        Assert.Equal("word", box.Text);
    });

    [Theory]
    [MemberData(nameof(TextFields))]
    public Task A_text_fields_menu_offers_cut_copy_paste_and_select_all(string name) => HeadlessSession.On(() =>
    {
        var (shell, _) = Editing(name);
        using var _ = shell;
        var box = BoxOf(shell, name);
        var menu = Assert.IsType<MenuFlyout>(box.ContextFlyout);
        var headers = menu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToList();

        Assert.Equal([Resources.Strings.Cut, Resources.Strings.Copy, Resources.Strings.Paste, Resources.Strings.SelectAll], headers);
    });

    /// <summary>A stored secret is edited in its drawn editor, which has no selection to take: its menu offers Cut and Copy turned off, and their chords copy nothing.</summary>
    [Fact]
    public Task A_hidden_fields_menu_offers_no_cut_or_copy_and_its_copy_chord_copies_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-editing-");
        var editor = shell.OpenEditor("ReplacementPassword");
        editor.Sink!.Clear();
        WindowInput.Type(shell.Window, "typed");
        RenderedShell.Drain();

        var items = Assert.IsType<ContextMenu>(editor.ContextMenu).Items.OfType<MenuItem>().ToList();
        Assert.False(items.Single(item => (string?)item.Header == Resources.Strings.Cut).IsEnabled);
        Assert.False(items.Single(item => (string?)item.Header == Resources.Strings.Copy).IsEnabled);
        Assert.Contains(items, item => (string?)item.Header == Resources.Strings.Paste);

        var before = shell.Clipboard.SetCount;
        Chord(shell, PhysicalKey.A, Command);
        Chord(shell, PhysicalKey.C, Command);
        Chord(shell, PhysicalKey.X, Command);
        Assert.Equal(before, shell.Clipboard.SetCount);
        Assert.Equal(5, editor.Sink.Length);
    });
}
