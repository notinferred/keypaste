using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A variable's ⋯ menu, where its value comes from an item: which item answers, opening it, and taking it out of the stage.</summary>
internal sealed partial class VariableMenu : UserControl
{
    public VariableMenu()
    {
        AvaloniaXamlLoader.Load(this);

        // The open menu takes the keyboard from the row, whose actions stay shown under it.
        var menu = this.FindControl<Button>("VariableMore")!.Flyout!;
        FieldRow? row = null;
        menu.Opened += (_, _) => (row = this.FindAncestorOfType<FieldRow>())?.Classes.Set("menu-open", true);
        menu.Closed += (_, _) => row?.Classes.Set("menu-open", false);
    }
}
