namespace Keypaste.Desktop.ViewModels;

/// <summary>The item pane's label column, as wide as it was last dragged, kept while the app runs.</summary>
internal sealed partial class LabelColumn : ObservableObject
{
    /// <summary>The design's 220 name column, less the 8 before a value's cell and the cell's 9 inset, so a value's text starts 220 after its row's.</summary>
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
