using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>A line that is no <see cref="FieldRow"/> but stands in the columns of the rows around it, such as what is said under a field's value.</summary>
internal sealed class NameColumns : Grid
{
    protected override Type StyleKeyOverride => typeof(Grid);

    public NameColumns()
    {
        ColumnDefinitions = [new ColumnDefinition(Token.Of<GridLength>("KpNameShare")), new ColumnDefinition(Token.Of<GridLength>("KpValueShare"))];
        ShowNames();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == FieldRow.FixedLabelWidthProperty)
        {
            ShowNames();
        }
    }

    private void ShowNames()
    {
        var width = FieldRow.GetFixedLabelWidth(this);
        ColumnDefinitions[0].MaxWidth = double.IsNaN(width) ? Token.Of<double>("KpNameColumnWidth") : width;
    }
}
