using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>An item's page, whose rows share one name column: as the page narrows, the names give their width to the values first, down to a floor.</summary>
internal sealed class ItemColumn : StackPanel
{
    protected override Type StyleKeyOverride => typeof(StackPanel);

    /// <summary>The name column of a page this wide: what the value's own room leaves, between the floor and the column's usual width.</summary>
    internal static double NamesIn(double width) =>
        Math.Clamp(width - Token.Of<double>("KpValueLineRoom"), Token.Of<double>("KpNameColumnFloor"), Token.Of<double>("KpNameColumnWidth"));

    protected override Size MeasureOverride(Size availableSize)
    {
        // Set before the rows are measured, so a page being resized never shows a width behind.
        FieldRow.SetFixedLabelWidth(this, NamesIn(availableSize.Width));
        return base.MeasureOverride(availableSize);
    }
}
