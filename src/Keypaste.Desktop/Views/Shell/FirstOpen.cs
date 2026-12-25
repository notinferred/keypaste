using System.Globalization;
using Avalonia.Data.Converters;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>The one generator open anywhere, from the places that can open one, for the window's single generator popover.</summary>
internal sealed class FirstOpen : IMultiValueConverter
{
    public static FirstOpen Generator { get; } = new();

    /// <inheritdoc/>
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values.OfType<GeneratorPopoverViewModel>().FirstOrDefault();
}
