using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Rows that do one job share a height and a start: a boxed table's is 38 with its words 14 in and its divider inside that height, a menu's 28.
/// </summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class SameRowsTests
{
    /// <summary>What each of these frames draws, checked as the walk reaches it.</summary>
    private static readonly Dictionary<string, Action<TopLevel>> _frames = new(StringComparer.Ordinal)
    {
        ["12-items-share"] = window => Assert.All(BoxedRows(window, 2, "Expires", "Views"), ChoiceEnds),
        ["12-items-share-made"] = window =>
        {
            Assert.All(BoxedRows(window, 1, "SharedPassphrase"), row => ValueStarts(row, 132));
            var link = Holding(window, "SharedLink").Single();
            LabelStarts(link);
            ValueStarts(link, 132);
        },
        ["41g-env-move-review"] = window =>
        {
            Assert.All(BoxedRows(window, 1, "ReviewStage"), ChoiceEnds);
            var chips = Shown<Button>(window).Where(button => button.Classes.Contains("type-chip")).ToList();
            Assert.NotEmpty(chips);
            Assert.All(chips, chip => Assert.NotNull(chip.FindAncestorOfType<FieldTypeChip>()));
            MenuLeavesInView(window, chips[^1], "ConfirmMove");
        },
        ["9a-export-preview"] = window => Assert.All(Shown<ItemsControl>(window).Single(list => list.Name == "ExportKinds").GetVisualDescendants().OfType<FieldRow>().Concat(BoxedRows(window, 1, "ExportHeld")), BoxedRow),
        ["95-import-blocked"] = window =>
        {
            var rows = Shown<FieldRow>(window).Where(row => row.Classes.Contains("map-row")).ToList();
            Assert.Equal([38, 38, 38], rows.Select(row => row.Bounds.Height).Where(height => height < 50));
            Assert.Equal(4, rows.Count);
            Assert.All(rows, row => Assert.All(row.GetVisualDescendants().OfType<Control>().Where(part => part is CheckBox or TextBox { TemplatedParent: null }), part => Assert.Equal(19, In(row, part).Center.Y, 0.5)));
        },
        ["14a-secrets-history-list"] = window =>
        {
            var rows = Shown<ListBox>(window).Single(list => list.Name == "Revisions").GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.True(rows.Count > 1);
            Assert.All(rows, row => Assert.Equal(44, row.Bounds.Height));
            Assert.All(rows.Zip(rows.Skip(1)), pair => Assert.Equal(pair.First.Bounds.Bottom, pair.Second.Bounds.Top));
            Assert.Equal([false, .. rows.Skip(1).Select(_ => true)], rows.Select(row => row.GetVisualDescendants().OfType<Separator>().Single().IsVisible));
            Assert.All(rows, row => Assert.Equal((14d, 13d), (In(row, When(row)).Left, When(row).FontSize)));
        },
        ["13-secrets-new"] = window =>
        {
            Assert.All(Holding(window, "NewEntryUsername", "NewEntryPassword"), row => Assert.Equal(38, row.Bounds.Height));
            Assert.Equal(new Size(24, 24), Shown<RevealButton>(window).Single(eye => eye.Name == "PART_Eye").Bounds.Size);
        },
        ["13h-secrets-new-username-suggestions"] = window =>
        {
            var list = Shown<UsernameBox>(window).Single(box => box.Name == "NewEntryUsername").GetVisualDescendants().OfType<Popup>().Single().Child!;
            var rows = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.True(rows.Count > 1);
            Assert.All(rows, row => Assert.Equal(28, row.Bounds.Height));
            Assert.Equal(list.FindResource(list.ActualThemeVariant, "ComboBoxDropDownBackground"), list.GetSelfAndVisualDescendants().OfType<Border>().First(border => border.Name == "PART_SuggestionsContainer").Background, SameColor);
            Assert.All(rows.Zip(rows.Skip(1)), pair => Assert.Equal(pair.First.Bounds.Bottom, pair.Second.Bounds.Top));
        },
        ["03-security-shared-links"] = window =>
        {
            var rows = Shown<Border>(window).Where(row => row.Classes.Contains("share-row")).ToList();
            Assert.Equal(4, rows.Count);
            // 54 at least, and where its words take more, those with 8 above and below; a row's divider is inside that height.
            Assert.All(rows, row => Assert.Equal(Math.Max(54, row.BorderThickness.Top + 8 + WordsOf(row).Max(words => words.Bounds.Height) + 8), row.Bounds.Height, 0.5));
            Assert.All(rows, row => Assert.Equal((14d, 12d), (In(row, WordsOf(row)[0]).Left, row.Bounds.Width - In(row, Shown<Grid>(row).Single(cells => cells.Classes.Contains("share-cells"))).Right)));
            Assert.Equal(54, Assert.Single(rows, row => WordsOf(row).All(words => Lines(words) == 2)).Bounds.Height);
            Assert.Contains(rows, row => WordsOf(row).Any(words => Lines(words) > 2));
            Assert.Equal([0, 1, 1, 1], rows.Select(row => row.BorderThickness.Top));
            Assert.All(rows, row => Assert.Equal(0, row.BorderThickness.Bottom));
            Assert.All(rows, row => Assert.Equal(12.5, Shown<TextBlock>(row).First(text => text.Classes.Contains("mono")).FontSize));
        },
        ["18d-search-typing"] = window =>
        {
            var rows = PoppedUp(window).SelectMany(Shown<Button>).Where(row => row.Classes.Contains("two")).ToList();
            Assert.Contains(rows, row => Shown<TextBlock>(row).Any(text => text.Classes.Contains("mono")));
            Assert.Contains(rows, row => !Shown<TextBlock>(row).Any(text => text.Classes.Contains("mono")));
            // Lines of 18.2 and 16.8, each drawn on whole pixels, 1 apart with 5 above and below.
            Assert.All(rows, row => Assert.Equal(5 + 19 + 1 + 17 + 5, row.Bounds.Height));
        },
        ["94-trash-confirm"] = window =>
        {
            var row = Assert.Single(Shown<Border>(window), border => border.Classes.Contains("boxed-row"));
            Assert.Equal((38d, 14d), (row.Bounds.Height, In(row, Shown<KpIcon>(row).Single()).Left));
        },
    };

    [Theory]
    [InlineData("shell", "12-items-share", "12-items-share-made", "03-security-shared-links")]
    [InlineData("env", "41g-env-move-review")]
    [InlineData("secrets", "14a-secrets-history-list", "13-secrets-new", "13h-secrets-new-username-suggestions", "18d-search-typing")]
    [InlineData("lock-and-import", "9a-export-preview", "95-import-blocked")]
    [InlineData("trash", "94-trash-confirm")]
    public Task Rows_that_do_one_job_are_drawn_the_same(string screen, params string[] frames) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(100);
        List<string> reached = [];
        ScreenDrawing.CutOff = [];
        ScreenDrawing.EachFrame = (window, frame) =>
        {
            if (_frames.TryGetValue(frame, out var check))
            {
                reached.Add(frame);
                check(window);
            }
        };

        try
        {
            ScreenDrawing.DrawScreen(screen, "same-rows");
        }
        finally
        {
            ScreenDrawing.CutOff = null;
            ScreenDrawing.EachFrame = null;
        }

        Assert.Equal(frames.Order(StringComparer.Ordinal), reached.Order(StringComparer.Ordinal));
    });

    private static List<FieldRow> BoxedRows(TopLevel window, int count, params string[] names)
    {
        var rows = Holding(window, names);
        Assert.Equal(count, rows.Count);
        Assert.All(rows, BoxedRow);
        return rows;
    }

    private static void BoxedRow(FieldRow row)
    {
        Assert.Equal(38, row.Bounds.Height);
        LabelStarts(row);
    }

    private static void LabelStarts(FieldRow row) =>
        Assert.Equal(14, In(row, row.GetVisualDescendants().OfType<TextBlock>().First(text => text.Name == "Label")).Left, 0.5);

    private static void ValueStarts(FieldRow row, double left) =>
        Assert.Equal(left, In(row, row.GetVisualDescendants().OfType<Control>().First(part => part is SelectableTextBlock or RevealedValue || (part is TextBlock && part.Name != "Label"))).Left, 0.5);

    // A choice sits beside its arrow, which ends 12 from the row's end.
    private static void ChoiceEnds(FieldRow row) =>
        Assert.Equal(row.Bounds.Width - 12, In(row, row.GetVisualDescendants().OfType<ComboBox>().Single()).Right, 0.5);

    private static List<FieldRow> Holding(TopLevel window, params string[] names) =>
        [.. Shown<FieldRow>(window).Where(row => row.GetVisualDescendants().OfType<Control>().Any(part => names.Contains(part.Name)))];

    // What a link's row says in each of its two columns.
    private static List<StackPanel> WordsOf(Border row) => [.. Shown<StackPanel>(row).Where(words => words.Classes.Contains("share-lines"))];

    private static int Lines(StackPanel words) => Shown<TextBlock>(words).Sum(text => text.TextLayout.TextLines.Count);

    private static TextBlock When(ListBoxItem row) => row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("revision-when"));

    private static void MenuLeavesInView(TopLevel window, Button chip, string name)
    {
        var button = Shown<Button>(window).Single(button => button.Name == name);
        var menu = Assert.IsType<Popover>(chip.Flyout);
        menu.ShowAt(chip);
        WindowInput.Drain();
        var presenter = Menus.Presenter(menu);
        var drawn = TopLevel.GetTopLevel(presenter)!;
        var over = In(drawn, presenter).Translate(ScreenDrawing.OffsetIn(window, drawn));
        menu.Hide();
        WindowInput.Drain();
        Assert.False(over.Intersects(In(window, button)), $"the type menu at {over} covers {name} at {In(window, button)}");
    }

    private static bool SameColor(object? expected, object? actual) => expected is ISolidColorBrush a && actual is ISolidColorBrush b && a.Color == b.Color;

    private static IEnumerable<Control> PoppedUp(TopLevel window) =>
        window.GetVisualDescendants().OfType<Popup>().Where(popup => popup.IsOpen).Select(popup => popup.Child).OfType<Control>();

    private static IEnumerable<T> Shown<T>(Visual within)
        where T : Control => within.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);

    private static Rect In(Visual row, Control part) => new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(row)!.Value);
}
