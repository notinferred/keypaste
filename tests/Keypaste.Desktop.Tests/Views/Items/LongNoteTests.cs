using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A long note shows its first lines and Show all, which opens every line in place, wherever a note is read.</summary>
[Trait("Level", "UI")]
public sealed class LongNoteTests
{
    private const string _custom = "Runbook";
    private static readonly EntryName _item = new(string.Empty, "github");

    [Theory]
    [InlineData(false, 7, false)]
    [InlineData(true, 7, false)]
    [InlineData(false, 8, true)]
    [InlineData(true, 8, true)]
    [InlineData(true, 300, true)]
    public Task A_note_folds_to_six_lines_unless_that_hides_only_one(bool own, int lines, bool folds) => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(lines));
        shell.OpenPane();
        var note = Fold(shell, own);
        Assert.Equal(folds, Link(note).IsEffectivelyVisible);
        Assert.Equal((folds ? 6 : lines) * 18, Shown(note), 1);

        if (folds)
        {
            Assert.Equal(Strings.ShowAll, Link(note).Content);
            shell.Tap(Link(note));
            Assert.Equal(lines * 18, Shown(note), 1);
            Assert.Equal(Strings.ShowLess, Link(note).Content);
            WindowInput.Reveal(shell.Window, Link(note));
            shell.Tap(Link(note));
            Assert.Equal(6 * 18, Shown(note), 1);
            Assert.InRange(Link(note).TranslatePoint(default, shell.Window)!.Value.Y, 0, shell.Window.Bounds.Height);
        }
    });

    /// <summary>Lines are counted as they wrap, so one long line folds too, and opened it ends where its text does.</summary>
    [Fact]
    public Task One_unbroken_line_folds_by_the_lines_it_wraps_to() => HeadlessSession.On(() =>
    {
        using var shell = WithNote(new string('a', 5_000));
        shell.OpenPane();
        var note = Fold(shell, own: true);
        Assert.Equal(6 * 18, Shown(note), 1);
        shell.Tap(Link(note));
        var text = note.GetVisualDescendants().OfType<SelectableValueText>().Single();
        Assert.Equal(5_000, text.TextLayout.TextLines.Sum(line => line.Length));
        Assert.Equal(text.TextLayout.Height, Shown(note), 1);
    });

    /// <summary>One press opens a note past any length ever drawn, to its last character, and folded it is still selected and copied whole.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_folded_note_is_selected_whole_and_one_press_opens_all_of_it(bool own) => HeadlessSession.On(() =>
    {
        var body = Lines(3_000);
        Assert.True(body.Length > 60_000);
        using var shell = WithNote(body);
        shell.OpenPane();
        var note = Fold(shell, own);
        var text = note.GetVisualDescendants().OfType<SelectableValueText>().Single(part => part.IsEffectivelyVisible);
        Assert.True(text.TextLayout.TextLines.Count <= 8);
        text.SelectAll();
        Assert.Equal(body, text.SelectedText);
        Assert.Equal(body, text.Text);
        text.ClearSelection();

        shell.Tap(Link(note));
        Assert.Equal(3_000, text.TextLayout.TextLines.Count);
        Assert.Equal(3_000 * 18, Shown(note), 1);

        // Only the lines in view are drawn, so the last ones must be drawn once they are.
        Link(note).BringIntoView();
        shell.Settle();
        var frame = shell.Frame();
        Assert.True(frame.Shows("3000 check the light", TextStyle.Of(text), frame.Everywhere), "the end of an open note is not drawn");
    });

    [Theory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.Space)]
    public Task The_link_is_a_tab_stop_that_keeps_the_keyboard_and_says_whether_it_is_open(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(300));
        shell.OpenPane();
        var note = Fold(shell, own: true);
        var text = note.GetVisualDescendants().OfType<SelectableValueText>().Single(part => part.IsEffectivelyVisible);
        Assert.True(text.Focus(NavigationMethod.Tab));
        var link = Link(note);
        for (var i = 0; i < 4 && !link.IsFocused; i++)
        {
            Press(shell, PhysicalKey.Tab);
        }

        Assert.True(link.IsFocused);
        var peer = Assert.IsAssignableFrom<IExpandCollapseProvider>(ControlAutomationPeer.CreatePeerForElement(link));
        Assert.Equal(ExpandCollapseState.Collapsed, peer.ExpandCollapseState);
        Press(shell, key);
        Assert.True(link.IsFocused);
        Assert.Equal(ExpandCollapseState.Expanded, peer.ExpandCollapseState);
        Assert.Equal(300 * 18, Shown(note), 1);
        Press(shell, key);
        Assert.True(link.IsFocused);
        Assert.Equal(ExpandCollapseState.Collapsed, peer.ExpandCollapseState);
        peer.Expand();
        shell.Settle();
        Assert.Equal(300 * 18, Shown(note), 1);
        Assert.Equal(Strings.ShowLess, ControlAutomationPeer.CreatePeerForElement(link).GetName());
    });

    /// <summary>Its dots have no link; Reveal shows it folded, hiding it hides everything, and revealed again in an open item it shows whole.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_hidden_note_is_revealed_folded_and_hides_whole(bool own) => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(300), hidden: true);
        shell.OpenPane();
        var note = Fold(shell, own);
        var cell = note.FindAncestorOfType<CopyableValue>()!;
        var drawn = note.GetVisualDescendants().OfType<RevealedValue>().Single();
        Assert.False(Link(note).IsEffectivelyVisible);
        Reveal();
        Assert.Equal(6 * 18, Shown(note), 1);
        shell.Tap(Link(note));
        Assert.True(drawn.IsRevealed);
        Assert.InRange(cell.RevealToggle.TranslatePoint(default, note)!.Value.Y, -8, 18);
        Assert.Equal(300 * 18, Shown(note), 1);
        Link(note).BringIntoView();
        shell.Settle();
        var frame = shell.Frame();
        Assert.True(frame.Shows("0300 check the light", TextStyle.Of(drawn) with { Size = drawn.RenderedFontSize }, frame.Everywhere), "the end of an open hidden note is not drawn");
        AutomationSurface.AssertNothingExposes(shell.Window, "check the light");
        drawn.EndReveal();
        shell.Settle();
        Assert.False(Link(note).IsEffectivelyVisible);
        Assert.Equal(18, Shown(note), 1);
        Reveal();
        Assert.Equal(300 * 18, Shown(note), 1);

        void Reveal()
        {
            WindowInput.Reveal(shell.Window, cell);
            shell.Toggle(cell.RevealToggle);
        }
    });

    /// <summary>It stays open while its item is, a row made anew included, and is folded when the item is opened again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task An_open_note_folds_when_another_item_opens(bool own) => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(300));
        var detail = shell.OpenPane();
        shell.Tap(Link(Fold(shell, own)));
        detail.ReadAgain();
        shell.Settle();
        Assert.Equal(300 * 18, Shown(Fold(shell, own)), 1);

        var entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        var opened = entries.Selected;
        entries.Selected = entries.Rows.First(row => row != opened);
        shell.Settle();
        entries.Selected = opened;
        shell.Settle();
        Assert.Equal(6 * 18, Shown(Fold(shell, own)), 1);
    });

    /// <summary>One press opens every long field of the item, reveals none, and leaves the one pressed where it was.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task One_press_opens_and_folds_every_long_note_of_the_item(bool own) => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(40));
        shell.OpenPane();
        var (pressed, other) = (Fold(shell, own), Fold(shell, !own));
        WindowInput.Reveal(shell.Window, Link(pressed));
        var top = Top();
        shell.Tap(Link(pressed));
        Assert.Equal(40 * 18, Shown(pressed), 1);
        Assert.Equal(40 * 18, Shown(other), 1);
        Assert.Equal(top, Top(), 1);
        WindowInput.Reveal(shell.Window, Link(pressed));
        shell.Tap(Link(pressed));
        Assert.Equal(6 * 18, Shown(pressed), 1);
        Assert.Equal(6 * 18, Shown(other), 1);
        Assert.InRange(Link(pressed).TranslatePoint(default, shell.Window)!.Value.Y, 0, shell.Window.Bounds.Height);

        double Top() => pressed.TranslatePoint(default, shell.Window)!.Value.Y;
    });

    [Fact]
    public Task Opening_the_item_reveals_no_hidden_note() => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(40), hidden: true);
        shell.OpenPane();
        var hidden = Fold(shell, own: true).GetVisualDescendants().OfType<RevealedValue>().Single();
        var cell = Fold(shell, own: false).FindAncestorOfType<CopyableValue>()!;
        WindowInput.Reveal(shell.Window, cell);
        shell.Toggle(cell.RevealToggle);
        WindowInput.Reveal(shell.Window, Link(Fold(shell, own: false)));
        shell.Tap(Link(Fold(shell, own: false)));
        Assert.False(hidden.IsRevealed);
        Assert.Equal(18, Shown(Fold(shell, own: true)), 1);
    });

    /// <summary>Edit keeps a note of six lines or fewer where it reads, at the height it reads, and a longer one takes six and scrolls.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(40)]
    public Task Edit_shows_a_note_at_the_size_it_reads_up_to_six_lines(int lines) => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(lines));
        var detail = shell.OpenPane();
        var row = shell.Named<FieldRow>("NotesRow");
        var (height, text) = (row.Bounds.Height, LineTop(Fold(shell, own: true)));
        detail.EditCommand.Press();
        shell.Settle();
        var editor = Editor(shell);
        Assert.Equal(Math.Min(lines, 6) * 18, editor.Bounds.Height, 1);
        Assert.Equal(text, LineTop(editor), 1);
        Assert.Equal(lines > 6, Bar(editor).IsVisible);
        Assert.DoesNotContain(row.GetVisualDescendants().OfType<ShowAllButton>(), link => link.IsEffectivelyVisible);

        if (lines <= 6)
        {
            Assert.Equal(height, row.Bounds.Height, 1);
        }

        double LineTop(Control part) => part.TranslatePoint(default, row)!.Value.Y;
    });

    /// <summary>The wheel moves whole lines with no keyboard in the box, hands the page its turn at the end, and leaving the box moves nothing.</summary>
    [Fact]
    public Task A_long_note_scrolls_inside_its_editor_by_whole_lines() => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(40));
        shell.OpenPane().EditCommand.Press();
        shell.Settle();
        var editor = Editor(shell);
        WindowInput.Reveal(shell.Window, editor);
        var end = (40 - 6) * 18;
        Assert.Equal(0, editor.LinesAbove);
        Wheel(-1);
        Assert.Equal(3 * 18, editor.LinesAbove, 1);

        foreach (var _ in Enumerable.Range(0, 7))
        {
            Wheel(-0.1);
            Assert.Equal(0, editor.LinesAbove % 18, 1);
        }

        Assert.Equal(5 * 18, editor.LinesAbove, 1);
        Wheel(-100);
        Assert.Equal(end, editor.LinesAbove, 1);

        // The caret comes into view when the keyboard moves it, and stays put when another field takes the keyboard.
        Wheel(100);
        editor.Focus(NavigationMethod.Tab);
        shell.Settle();
        Assert.Equal((0, 0d), (editor.Caret, editor.LinesAbove));
        editor.Select(Lines(40).Length, Lines(40).Length);
        shell.Settle();
        Assert.Equal(end, editor.LinesAbove, 1);
        Press(shell, PhysicalKey.ArrowUp);
        Assert.Equal(end, editor.LinesAbove, 1);
        shell.Named<TextBox>("DraftTitle").Focus();
        shell.Settle();
        Assert.Equal(end, editor.LinesAbove, 1);

        // Its thumb, at the row's end, moves it too and never stops between two lines.
        Wheel(100);
        var thumb = Bar(editor).GetVisualDescendants().OfType<Thumb>().Single();
        var row = shell.Named<FieldRow>("NotesRow");
        Assert.Equal(row.TranslatePoint(new Point(row.Bounds.Width, 0), shell.Window)!.Value.X, Bar(editor).TranslatePoint(new Point(Bar(editor).Bounds.Width, 0), shell.Window)!.Value.X, 1);
        var grip = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseMove(grip);
        shell.Settle();
        shell.Window.MouseDown(grip, MouseButton.Left);
        shell.Window.MouseMove(grip + new Point(0, 31));
        shell.Window.MouseUp(grip + new Point(0, 31), MouseButton.Left);
        shell.Settle();
        Assert.InRange(editor.LinesAbove, 18, end);
        Assert.Equal(0, editor.LinesAbove % 18, 1);

        void Wheel(double notches)
        {
            shell.Window.MouseWheel(editor.TranslatePoint(new Point(20, 20), shell.Window)!.Value, new Vector(0, notches));
            shell.Settle();
        }
    });

    [Fact]
    public Task A_new_items_note_takes_six_lines_and_scrolls_by_whole_lines() => HeadlessSession.On(() =>
    {
        using var shell = WithNote("short");
        shell.OpenPane();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.BeginAddCommand.Execute(null);
        shell.Settle();
        items.NewItem!.AddFieldCommand.Press();
        var added = items.NewItem.CustomFields[^1];
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        added.Value = Lines(40);
        shell.Settle();
        var box = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(part => part.IsEffectivelyVisible && part.Text == added.Value);
        WindowInput.Reveal(shell.Window, box);
        var scroller = box.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.Equal(6 * 18, scroller.Viewport.Height, 1);
        var from = scroller.Offset.Y;

        foreach (var _ in Enumerable.Range(0, 7))
        {
            shell.Window.MouseWheel(box.TranslatePoint(new Point(20, 20), shell.Window)!.Value, new Vector(0, -0.1));
            shell.Settle();
            Assert.Equal(0, scroller.Offset.Y % 18, 1);
        }

        Assert.Equal(from + (2 * 18), scroller.Offset.Y, 1);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Trash_and_history_fold_a_long_note_the_same_way(bool hidden) => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(300), hidden);
        var detail = shell.OpenPane();
        using (var read = shell.Session.Read())
        {
            Assert.Equal(ItemEditOutcome.Edited, read.Vault!.EditItem(_item, new ItemEdit { Notes = "short" }).Outcome);
        }

        detail.ReadAgain();
        detail.History.ToggleCommand.Press();
        detail.History.Selected = detail.History.Rows[0];
        shell.Settle();
        Check(shell.Window.GetVisualDescendants().OfType<FoldedLines>()
            .Single(note => note.IsEffectivelyVisible && note.DataContext is EntryRevisionRow));

        Assert.IsType<EntriesViewModel>(shell.Shell.Content).DeleteCommand.Press();
        shell.Settle();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows[0];
        shell.Settle();
        Check(shell.Window.GetVisualDescendants().OfType<FoldedLines>()
            .Single(note => note.IsEffectivelyVisible && note.DataContext is RecycledFieldRow { DisplayName: _custom }));

        void Check(FoldedLines note)
        {
            if (hidden)
            {
                Assert.False(Link(note).IsEffectivelyVisible);
                note.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.IsEffectivelyVisible).BeginReveal();
                shell.Settle();
            }

            Assert.Equal(6 * 18, Shown(note), 1);
            WindowInput.Reveal(shell.Window, Link(note));
            shell.Tap(Link(note));
            Assert.Equal(300 * 18, Shown(note), 1);
        }
    });

    /// <summary>In an old version, hidden notes take a row as high as its hidden password; shown, they get the room the item's own page gives them.</summary>
    [Fact]
    public Task Hidden_notes_in_history_take_a_row_as_high_as_the_password() => HeadlessSession.On(() =>
    {
        using var shell = WithNote(Lines(3), hidden: true);
        var detail = shell.OpenPane();
        using (var read = shell.Session.Read())
        {
            Assert.Equal(ItemEditOutcome.Edited, read.Vault!.EditItem(_item, new ItemEdit { Notes = "short", Password = "another" }).Outcome);
        }

        detail.ReadAgain();
        detail.History.ToggleCommand.Press();
        detail.History.Selected = detail.History.Rows[0];
        shell.Settle();
        var rows = shell.Named<BoxedTable>("RevisionCard").GetVisualDescendants().OfType<FieldRow>().Where(row => row.IsEffectivelyVisible).ToDictionary(row => row.Label!);

        Assert.Equal(rows["Password"].Bounds.Height, rows["Notes"].Bounds.Height, 1);

        rows["Notes"].GetVisualDescendants().OfType<RevealedValue>().Single(value => value.IsEffectivelyVisible).BeginReveal();
        shell.Settle();
        Assert.Equal(rows["Password"].Bounds.Height + (2 * 18), rows["Notes"].Bounds.Height, 1);
    });

    private static string Lines(int count) => string.Join('\n', Enumerable.Range(1, count).Select(line => $"{line:0000} check the light"));

    private static SecretEditor Editor(RenderedShell shell) =>
        shell.Named<FieldRow>("NotesRow").GetVisualDescendants().OfType<SecretEditor>().Single(part => part.IsEffectivelyVisible);

    private static ScrollBar Bar(SecretEditor editor) => editor.GetVisualChildren().OfType<ScrollBar>().Single();

    private static double Shown(FoldedLines note) => note.GetVisualDescendants().OfType<FoldedLinesArea>().Single().Bounds.Height;

    private static ShowAllButton Link(FoldedLines note) => note.GetVisualDescendants().OfType<ShowAllButton>().Single();

    private static FoldedLines Fold(RenderedShell shell, bool own) =>
        (own ? shell.Named<FieldRow>("NotesRow") : ItemEditTests.FieldRowOf(shell, _custom)).GetVisualDescendants().OfType<FoldedLines>().Single();

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }

    private static RenderedShell WithNote(string text, bool hidden = false) => new("keypaste-long-note-", vault =>
    {
        Assert.True(vault.AddField(_item, new FieldWrite(_custom, text, Type: FieldType.Note)));
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Notes = text }).Outcome);
        Assert.Equal(hidden, vault.SetNoteHidden(_item, _custom, hidden));
        Assert.Equal(hidden, vault.SetNoteHidden(_item, "Notes", hidden));
    });
}
