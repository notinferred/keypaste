using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The Agents screen; everything it reads and does is <see cref="AgentsViewModel"/>'s.</summary>
internal sealed partial class AgentsView : UserControl
{
    public AgentsView()
    {
        AvaloniaXamlLoader.Load(this);

        var rows = this.FindControl<ListBox>("AgentRows")!;
        rows.AddHandler(TappedEvent, OnRowTapped, RoutingStrategies.Bubble);
        rows.AddHandler(KeyDownEvent, OnRowKeyDown, RoutingStrategies.Bubble);
        this.FindControl<ListDetail>("Split")!.CarryKeyboardTo(this.FindControl<Button>("BackToList")!, rows);
    }

    // A row already chosen doesn't change the selection, so pressing it opens its page here.
    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is AgentListRow row)
        {
            (DataContext as AgentsViewModel)?.Open(row);
        }
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && (e.Source as Control)?.DataContext is AgentListRow row)
        {
            (DataContext as AgentsViewModel)?.Open(row);
            e.Handled = true;
        }
    }
}
