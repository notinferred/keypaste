using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Over a drawn frame: a field someone types in or chooses from has a visible label above it, or before it in its row, or in its own row,
/// a field row's or a grid's, as the field's linked name, or is linked to the question of the card it answers.
/// </summary>
internal static class LabelledFields
{
    private const double _labelReach = 56;
    private const double _besideReach = 16;

    /// <summary>A sentence for each field on show with no label above it.</summary>
    internal static IEnumerable<string> Problems(TopLevel window)
    {
        var shown = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).ToList();
        // A form's label, or a field row's own, which takes the row's body size rather than the label class's.
        var labels = shown.OfType<TextBlock>().Where(text => (text.Classes.Contains("label") || IsCardsQuestion(text) || text is { Name: "Label", TemplatedParent: FieldRow }) && !string.IsNullOrEmpty(text.Text)).ToList();

        foreach (var field in shown.Where(AsksForAValue))
        {
            if (field.TransformToVisual(window) is not { } placed)
            {
                continue;
            }

            // A bare input in a field's cell, typed in or edited in place, is edged by the cell, which is what the label stands beside.
            var edged = field.FindAncestorOfType<FieldCell>() is { } cell && cell.Classes.Contains("in-place")
                ? cell.GetVisualDescendants().OfType<Border>().First(border => border.Name == "Cell")
                : field;

            if (edged.TransformToVisual(window) is not { } edge)
            {
                continue;
            }

            var bounds = new Rect(edged.Bounds.Size).TransformToAABB(edge);

            if (!labels.Exists(label => IsLinked(label, field) || (!IsCardsQuestion(label) && (IsAbove(label, field, bounds, window) || IsBeside(label, field, bounds, window)))))
            {
                yield return $"the field {Automation(field)} has no label above it or beside it";
            }
        }
    }

    // The search field names itself by its icon and its one word, a title's picker and an item's title are their headings; a mapping row's field takes its column's head; the box inside an AutoCompleteBox is that box's own.
    // A custom field's row in Edit is named by the name typed where its label reads, so its name and value are the row's own label.
    private static bool AsksForAValue(Control control) =>
        control is TextBox or MaskedInput or AutoCompleteBox or ComboBox or NumericUpDown or CalendarDatePicker
        && control is not Keypaste.Desktop.Controls.SearchField
        && !control.Classes.Contains("title")
        && !control.Classes.Contains("item-title")
        && !IsNameInPlace(control)
        && control.TemplatedParent is not (AutoCompleteBox or NumericUpDown or CalendarDatePicker or ComboBox)
        && !control.GetVisualAncestors().OfType<FieldRow>().Any(row => row.Classes.Contains("map-row"))
        && control.FindAncestorOfType<FieldRow>()?.LabelContent is not Control { IsVisible: true };

    // A project's or a stage's name typed where it reads is its own row's heading, as an item's title is, once a screen reader is told what it is.
    private static bool IsNameInPlace(Control control) =>
        control.GetVisualAncestors().OfType<Border>().Any(row => row.Classes.Contains("name-line"))
        && !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(control));

    // A grouped row's label over its content labels all of it, as a narrow tag row's does its box under its chips.
    private static bool IsAbove(TextBlock label, Control control, Rect field, TopLevel window)
    {
        if (label.TransformToVisual(window) is not { } placed)
        {
            return false;
        }

        var bounds = Extent(label, placed, window);
        var zoom = Math.Abs(placed.M11);
        var row = label.FindAncestorOfType<FieldRow>();
        var sameRow = row is not null && ReferenceEquals(row, control.FindAncestorOfType<FieldRow>());

        return bounds.Bottom <= field.Top + (2 * zoom)
            && (sameRow || bounds.Bottom >= field.Top - (_labelReach * zoom))
            && bounds.Left < field.Right
            && field.Left < bounds.Right;
    }

    // A label in the field's own row, a field row's or a grid's, that is the field's name, as a boxed table's row names the choice at its end past a description: the
    // field is labelled by it (LabeledBy) or takes its words as its accessible name, so what is read for the field is what is shown beside it.
    // A card's question says what its field asks for, as "Add STRIPE_KEY", and only a field labelled by it is.
    private static bool IsLinked(TextBlock label, Control field) =>
        (SharesARow(label, field) || IsCardsQuestion(label))
        && (ReferenceEquals(Avalonia.Automation.AutomationProperties.GetLabeledBy(field), label)
            || (label.Text is { Length: > 0 } words && string.Equals(Avalonia.Automation.AutomationProperties.GetName(field), words, StringComparison.Ordinal)));

    private static bool IsCardsQuestion(TextBlock text) => text.Classes.Contains("agent-card-question");

    // One field row, or one row of a grid that holds both, as a slider's label, the slider and its number.
    private static bool SharesARow(TextBlock label, Control field) =>
        label.FindAncestorOfType<FieldRow>() is { } row
            ? ReferenceEquals(row, field.FindAncestorOfType<FieldRow>())
            : label.GetVisualParent() is Grid grid
                && ReferenceEquals(grid, field.GetVisualParent())
                && Grid.GetRow(label) == Grid.GetRow(field);

    // A row of grouped rows puts its label before its field on the same line: left of it, or right of it under right to left.
    // An item's row may put the field's own buttons between them, as it reads label, actions, field, and an Edit row the room it keeps for them.
    private static bool IsBeside(TextBlock label, Control field, Rect fieldBounds, TopLevel window)
    {
        if (label.TransformToVisual(window) is not { } placed)
        {
            return false;
        }

        var bounds = Extent(label, placed, window);
        var zoom = Math.Abs(placed.M11);
        var row = label.FindAncestorOfType<FieldRow>();
        var sameRow = row is not null && ReferenceEquals(row, field.FindAncestorOfType<FieldRow>());
        var sameLine = bounds.Top < fieldBounds.Bottom && fieldBounds.Top < bounds.Bottom;
        var buttons = sameRow
            ? row!.GetVisualDescendants().OfType<Control>()
                .Where(control => control is Button || control.Classes.Contains("edit-actions"))
                .Where(control => control.IsEffectivelyVisible && control.TransformToVisual(window) is not null)
                .Select(control => (Control: control, Bounds: new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value)))
                // A button counts on the field's line; an Edit row's action room is a column of the whole row, so it counts on any line of it.
                .Where(step => step.Control is not Button || (step.Bounds.Top < fieldBounds.Bottom && fieldBounds.Top < step.Bounds.Bottom))
                .Select(step => step.Bounds).ToList()
            : [];

        return (Reaches(bounds.Right, fieldBounds.Left, buttons, zoom, leftToRight: true) || Reaches(bounds.Left, fieldBounds.Right, buttons, zoom, leftToRight: false))
            && (sameRow || sameLine);
    }

    // Where a label stands: its own box, or for a field row's label, which hugs its words so its agent mark can follow them, the columns its
    // line spans at its line, as the label filled them before the mark came: the name column, or with no value also the value's.
    private static Rect Extent(TextBlock label, Matrix placed, TopLevel window)
    {
        var bounds = new Rect(label.Bounds.Size).TransformToAABB(placed);

        if (label is { Name: "Label", TemplatedParent: FieldRow row }
            && label.GetVisualParent() is Control line
            && row.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid => grid.Name == "Columns") is { ColumnDefinitions.Count: > 0 } columns
            && columns.TransformToVisual(window) is { } grid)
        {
            var first = Grid.GetColumn(line);
            var spanned = columns.ColumnDefinitions.Skip(first).Take(Grid.GetColumnSpan(line)).ToList();
            var left = columns.ColumnDefinitions.Take(first).Sum(column => column.ActualWidth);
            var cell = new Rect(left, 0, spanned.Sum(column => column.ActualWidth), columns.Bounds.Height).TransformToAABB(grid);
            return new Rect(cell.Left, bounds.Top, cell.Width, bounds.Height);
        }

        return bounds;
    }

    /// <summary>Whether the field starts within reach of <paramref name="edge"/>, stepping over any of <paramref name="buttons"/> that each start within reach of the last.</summary>
    private static bool Reaches(double edge, double field, List<Rect> buttons, double zoom, bool leftToRight)
    {
        bool Near(double from, double to) => leftToRight
            ? to >= from - (2 * zoom) && to <= from + (_besideReach * zoom)
            : to <= from + (2 * zoom) && to >= from - (_besideReach * zoom);

        for (var steps = 0; steps <= buttons.Count; steps++)
        {
            if (Near(edge, field))
            {
                return true;
            }

            var next = buttons.FirstOrDefault(button => Near(edge, leftToRight ? button.Left : button.Right));

            if (next == default)
            {
                return false;
            }

            edge = leftToRight ? next.Right : next.Left;
        }

        return false;
    }

    private static string Automation(Control field) =>
        Avalonia.Automation.AutomationProperties.GetName(field) ?? field.Name ?? field.GetType().Name;
}
