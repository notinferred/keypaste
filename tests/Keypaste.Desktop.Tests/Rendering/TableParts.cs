using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>Finds the parts of a project's table in a window, with a key opened first where every environment is in view.</summary>
internal static class TableParts
{
    internal static TableCellView TableCell(this Window window, string key, string environment)
    {
        var table = (ProjectTableViewModel)window.GetVisualDescendants().OfType<TableGrid>().Single().DataContext!;

        if (table.IsAll)
        {
            table.OpenInAll(key);
        }
        else if (table.InView != environment)
        {
            table.Open(environment);
        }

        RenderedShell.Drain();
        return window.GetVisualDescendants().OfType<TableCellView>().Single(view => view.Cell is { } cell && cell.Row.Name == key && cell.Environment == environment);
    }
}
