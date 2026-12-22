using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Layout;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// What a list shows while it is read (DESIGN, Loading and saving; final 408): rows of quiet bars 10 high at the row's height, each a tile and a
/// name of its own length, so nothing reads as an item before one is there.
/// </summary>
internal sealed class SkeletonRows : StackPanel
{
    internal static readonly StyledProperty<int> RowsProperty =
        AvaloniaProperty.Register<SkeletonRows, int>(nameof(Rows), 12);

    public SkeletonRows()
    {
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
        var widths = Token.Of<AvaloniaList<double>>("KpSkeletonNameWidths");
        Children.Clear();

        for (var row = 0; row < Rows; row++)
        {
            Children.Add(new StackPanel
            {
                Classes = { "skeleton-row" },
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border { Classes = { "skeleton", "tile" } },
                    new Border { Classes = { "skeleton" }, Width = widths[row % widths.Count] },
                },
            });
        }
    }
}
