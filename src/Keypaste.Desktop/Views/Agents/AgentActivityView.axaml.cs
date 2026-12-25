using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The Agents screen; everything it reads and does is <see cref="ViewModels.Agents.AgentActivityViewModel"/>'s.</summary>
internal sealed partial class AgentActivityView : UserControl
{
    private readonly ListBox _rows;

    public AgentActivityView()
    {
        AvaloniaXamlLoader.Load(this);

        _rows = this.FindControl<ListBox>("AgentRows")!;
        _rows.AddHandler(TappedEvent, OnRowTapped, RoutingStrategies.Bubble);
        _rows.AddHandler(KeyDownEvent, OnRowKeyDown, RoutingStrategies.Bubble);

        this.FindControl<ListDetail>("Split")!.CarryKeyboardTo(this.FindControl<Button>("BackToList")!, _rows);
    }

    /// <summary>A row already chosen does not change the selection, so pressing it opens its detail here.</summary>
    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is AgentRow row)
        {
            Model?.Open(row);
        }
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && (e.Source as Control)?.DataContext is AgentRow row)
        {
            Model?.Open(row);
            e.Handled = true;
        }
    }

    private AgentActivityViewModel? Model => DataContext as AgentActivityViewModel;
}
