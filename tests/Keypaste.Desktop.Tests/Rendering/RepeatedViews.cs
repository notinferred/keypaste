using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>Over a drawn frame: a view shows what it is given once, so a window never holds two of one view on the same data.</summary>
internal static class RepeatedViews
{
    /// <summary>A sentence for each view on show more than once with the same data.</summary>
    internal static IEnumerable<string> Problems(TopLevel window) =>
        window.GetVisualDescendants()
            .OfType<UserControl>()
            .Where(view => view.DataContext is not null && view.IsEffectivelyVisible)
            .GroupBy(view => (Type: view.GetType(), view.DataContext))
            .Where(views => views.Count() > 1)
            .Select(views => $"{views.Key.Type.Name} is drawn {views.Count()} times with the same data");
}
