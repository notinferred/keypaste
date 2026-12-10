using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A toolbar's row of labelled buttons, as Outlook's: where the labels do not all fit, every button drops its label and shows its icon alone,
/// its name kept as its tooltip and accessible name, so nothing is cut off at a narrow width, a large zoom or in a long language.
/// </summary>
/// <remarks>A label is a <see cref="TextBlock"/> with the <c>label</c> class; the panel takes the <c>icons-only</c> class while they are hidden.</remarks>
internal sealed class ToolbarPanel : StackPanel
{
    private const string _iconsOnly = "icons-only";

    // Measured while the labels showed, so the panel knows when they fit again without showing them to find out.
    private double _labelledWidth;

    public ToolbarPanel()
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Classes.Contains(_iconsOnly) && _labelledWidth <= availableSize.Width)
        {
            Classes.Remove(_iconsOnly);
        }

        var labelled = !Classes.Contains(_iconsOnly);
        var wanted = base.MeasureOverride(new Size(double.PositiveInfinity, availableSize.Height));

        if (!labelled || wanted.Width <= availableSize.Width)
        {
            return wanted;
        }

        _labelledWidth = wanted.Width;
        Classes.Add(_iconsOnly);
        return base.MeasureOverride(new Size(double.PositiveInfinity, availableSize.Height));
    }
}
