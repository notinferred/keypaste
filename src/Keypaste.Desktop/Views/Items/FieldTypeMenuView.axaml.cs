using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views.Items;

/// <summary>The grouped type menu, drawn from a <see cref="ViewModels.FieldTypeMenu"/>; a choice closes the flyout or popup it opened in.</summary>
internal sealed partial class FieldTypeMenuView : UserControl
{
    public FieldTypeMenuView()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(Button.ClickEvent, OnChosen, RoutingStrategies.Bubble);
    }

    private void OnChosen(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Command: { } choose, CommandParameter: FieldTypeOption option } && this.FindLogicalAncestorOfType<Popup>() is { } popup)
        {
            // Closing clears the button's bindings before Avalonia reads them after Click. Keep that choice and run it once.
            e.Handled = true;
            popup.IsOpen = false;
            choose.Press(option);
        }
    }
}
