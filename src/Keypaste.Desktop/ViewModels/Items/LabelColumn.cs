namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>The item pane's label column, as wide as it was last dragged, kept while the app runs.</summary>
internal sealed partial class LabelColumn : ObservableObject
{
    // DESIGN's 220 name column, less the 17 a value's cell sets its words in by (the row's 8, the cell's edge and its 8), so a value starts 220 after its name.
    internal const double Default = 203;

    [ObservableProperty]
    internal partial double Width { get; set; } = Default;

    partial void OnWidthChanged(double value)
    {
        var held = Math.Clamp(value, Controls.FieldRow.LeastLabelWidth, Controls.FieldRow.MostLabelWidth);

        if (held != value)
        {
            Width = held;
        }
    }
}
