using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class ItemFieldSpacingTests
{
    private static RenderedShell Open(string body = "Sample lines", bool hidden = false)
    {
        var shell = new RenderedShell("keypaste-field-spacing-", vault =>
        {
            vault.CreateEntry(
                new VaultEntry { Title = "Sample", Username = "user", Notes = body, Kind = ItemKind.Login },
                [new FieldWrite("Region", "West", Protect: false, Type: FieldType.Text),
                 new FieldWrite("Runbook", body, Type: FieldType.Note)], []);
            Assert.Equal(hidden, vault.SetNoteHidden(new EntryName(string.Empty, "Sample"), "Runbook", hidden));
        });
        shell.Window.Width = 1280;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(item => item.Title == "Sample");
        shell.Settle();
        return shell;
    }

    [Theory]
    [InlineData("Username")]
    [InlineData("Region")]
    [InlineData("Runbook")]
    public Task Hover_fills_twelve_past_each_edge_without_moving_the_field(string label) => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var row = label == "Username" ? shell.Named<FieldRow>("UsernameRow") : ItemEditTests.FieldRowOf(shell, label);
        var columns = row.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "Columns");
        var fields = shell.Named<Border>("ItemFields");
        var start = columns.TranslatePoint(default, shell.Window)!.Value;
        Assert.Equal(fields.TranslatePoint(default, shell.Window)!.Value.X, start.X);
        Assert.Equal(fields.Bounds.Width, columns.Bounds.Width);
        Assert.Equal(38, row.Bounds.Height);
        var left = (int)(start.X * shell.Window.RenderScaling);
        var right = (int)((start.X + columns.Bounds.Width) * shell.Window.RenderScaling);
        var y = (int)((start.Y + 2) * shell.Window.RenderScaling);
        var rest = Scan();
        shell.Hover(row);
        shell.Settle();
        var hover = Scan();
        Assert.Equal(start, columns.TranslatePoint(default, shell.Window)!.Value);
        Assert.Equal(fields.Bounds.Width, columns.Bounds.Width);
        Assert.Equal(38, row.Bounds.Height);
        var reach = (int)(12 * shell.Window.RenderScaling);
        var rule = row.GetVisualDescendants().OfType<Border>().First(part => part.Name == "Rule");
        if (rule.IsVisible)
        {
            Assert.Equal(start.X, rule.TranslatePoint(default, shell.Window)!.Value.X);
            Assert.Equal(columns.Bounds.Width, rule.Bounds.Width);
        }

        foreach (var x in new[] { left - reach, left - 1, right, right + reach - 1 })
        {
            Assert.True(hover[4 * x + 2] > rest[4 * x + 2], $"Hover missed {label} at x={x} beside the {left}–{right} field.");
        }

        Assert.Equal(rest[4 * (left - reach - 1) + 2], hover[4 * (left - reach - 1) + 2]);
        Assert.Equal(rest[4 * (right + reach) + 2], hover[4 * (right + reach) + 2]);

        byte[] Scan()
        {
            using var frame = shell.Window.CaptureRenderedFrame()!;
            return FramePixels.Read(frame, pixels => pixels.Row(y).ToArray());
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_one_line_note_centres_its_label_on_its_line(bool hidden) => HeadlessSession.On(() =>
    {
        using var shell = Open(hidden: hidden);
        var row = ItemEditTests.FieldRowOf(shell, "Runbook");
        var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");
        Control line = hidden ? row.GetVisualDescendants().OfType<RevealedValue>().Single() : row.GetVisualDescendants().OfType<SelectableValueText>().Single();
        Assert.True(line.IsEffectivelyVisible);
        Assert.Equal(Centre(line), Centre(label), 1.0);

        double Centre(Control part) => part.TranslatePoint(new Point(0, part.Bounds.Height / 2), row)!.Value.Y;
    });

    /// <summary>The item's own notes and a custom Note sit alike: the same type, colour and left edge as other values, their labels level with their first lines.</summary>
    [Fact]
    public Task Both_kinds_of_note_are_set_alike_in_the_values_column() => HeadlessSession.On(() =>
    {
        using var shell = Open("First line\nSecond line\nThird line");
        var region = Text(ItemEditTests.FieldRowOf(shell, "Region"));
        var own = Text(shell.Named<FieldRow>("NotesRow"));
        var custom = Text(ItemEditTests.FieldRowOf(shell, "Runbook"));

        foreach (var note in new[] { own, custom })
        {
            Assert.Equal((region.FontFamily, region.FontSize, region.Foreground), (note.FontFamily, note.FontSize, note.Foreground));
            Assert.Equal(Left(region), Left(note));
            Assert.True(note.Bounds.Height > 2 * region.Bounds.Height);
        }

        Assert.Equal(LabelGap(own), LabelGap(custom), 0.5);
        Assert.InRange(LabelGap(own), -1.5, 1.5);

        static SelectableValueText Text(FieldRow row) => row.GetVisualDescendants().OfType<SelectableValueText>().Single(text => text.IsEffectivelyVisible);

        double Left(Control part) => part.TranslatePoint(default, shell.Window)!.Value.X;

        // From the middle of the first of the note's three lines to the middle of its label.
        double LabelGap(SelectableValueText note)
        {
            var label = note.FindAncestorOfType<FieldRow>()!.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");
            return note.TranslatePoint(new Point(0, note.Bounds.Height / 6), shell.Window)!.Value.Y - label.TranslatePoint(new Point(0, label.Bounds.Height / 2), shell.Window)!.Value.Y;
        }
    });

    [Theory]
    [InlineData(1280, 100, false)]
    [InlineData(1440, 200, false)]
    [InlineData(720, 100, false)]
    [InlineData(720, 100, true)]
    public Task An_unbroken_line_in_a_long_note_wraps_inside_its_row_and_the_pane_scrolls_to_its_end(int width, int zoom, bool hidden) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        try
        {
            var body = "test-only-first-line\n" + new string('X', 2800) + "\nlast line";
            using var shell = Open(body, hidden);
            shell.Window.Width = width;
            shell.Window.Height = 520;
            shell.Settle();
            var row = ItemEditTests.FieldRowOf(shell, "Runbook");

            if (hidden)
            {
                WindowInput.Reveal(shell.Window, row);
                shell.Toggle(row.GetVisualDescendants().OfType<CopyableValue>().Single().RevealToggle);
                shell.Settle();
                Assert.True(row.GetVisualDescendants().OfType<RevealedValue>().Single().IsRevealed);
            }

            var link = row.GetVisualDescendants().OfType<ShowAllButton>().Single();
            WindowInput.Reveal(shell.Window, link);
            shell.Tap(link);
            Control note = hidden ? row.GetVisualDescendants().OfType<RevealedValue>().Single() : row.GetVisualDescendants().OfType<SelectableValueText>().Single();
            var scroll = row.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.InRange(scroll.Extent.Width, 1, scroll.Viewport.Width + 1);
            var left = note.TranslatePoint(default, row)!.Value.X;
            Assert.InRange(left + note.Bounds.Width, left, row.Bounds.Width);
            Assert.True(note.Bounds.Height > scroll.Viewport.Height, $"note {note.Bounds}, viewport {scroll.Viewport}");
            note.BringIntoView(new Rect(0, note.Bounds.Height - 1, 1, 1));
            shell.Settle();
            var end = note.TranslatePoint(new Point(0, note.Bounds.Height), scroll)!.Value.Y;
            Assert.InRange(end, 0, scroll.Viewport.Height + 1);
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });
}
