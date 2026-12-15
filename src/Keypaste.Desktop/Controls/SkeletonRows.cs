using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// What a list shows while it is read (DESIGN, Loading and saving; final 408): rows of quiet bars 10 high at the row's height, each a tile and a
/// name of its own length, so nothing reads as an item before one is there.
/// </summary>
internal sealed class SkeletonRows : StackPanel
{
    internal static readonly StyledProperty<int> RowsProperty =
        AvaloniaProperty.Register<SkeletonRows, int>(nameof(Rows), 12);

    private static readonly double[] _widths = [110, 140, 175, 125, 80, 50, 155, 100, 130, 85, 105, 60];

    public SkeletonRows()
    {
        Margin = new Thickness(18, 0, 12, 0);
        IsHitTestVisible = false;
        Fill();
    }

    /// <summary>How many rows it draws.</summary>
    internal int Rows
    {
        get => GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == RowsProperty)
        {
            Fill();
        }
    }

    private void Fill()
    {
        Children.Clear();

        for (var row = 0; row < Rows; row++)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Height = 30 };
            line.Children.Add(Bar(14, 14));
            line.Children.Add(Bar(_widths[row % _widths.Length], 10));
            Children.Add(line);
        }
    }

    private static Border Bar(double width, double height)
    {
        var bar = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
        bar.Classes.Add("skeleton");
        return bar;
    }
}
