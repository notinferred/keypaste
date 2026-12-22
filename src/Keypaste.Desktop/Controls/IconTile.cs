using Avalonia;
using Avalonia.Controls.Primitives;

namespace Keypaste.Desktop.Controls;

/// <summary>A header tile or list icon, which draws the item's kind. A warning keeps its tint behind it.</summary>
/// <remarks>An icon a vault stores for an item is never opened or drawn; the file keeps it.</remarks>
internal sealed class IconTile : TemplatedControl
{
    /// <summary>The kind's icon, a library ID as <see cref="KpIcon.Icon"/> takes.</summary>
    internal static readonly StyledProperty<string?> IconProperty =
        AvaloniaProperty.Register<IconTile, string?>(nameof(Icon));

    /// <summary>The drawn edge length of the icon, in pixels.</summary>
    internal static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<IconTile, double>(nameof(Size));

    internal string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    internal double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }
}
