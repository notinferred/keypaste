using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>A table of what an agent can find.</summary>
internal sealed partial class ScopeRowsView : UserControl
{
    /// <summary>What gets the keyboard once the last row is removed by its own button.</summary>
    internal static readonly StyledProperty<Control?> AfterLastProperty = AvaloniaProperty.Register<ScopeRowsView, Control?>(nameof(AfterLast));

    private readonly ItemsControl _rows;
    private (object Row, int At)? _leaving;

    public ScopeRowsView()
    {
        AvaloniaXamlLoader.Load(this);
        _rows = this.FindControl<ItemsControl>("Rows")!;
        _rows.ContainerClearing += OnRowGoing;
        AddHandler(Button.ClickEvent, OnPressed);
    }

    internal Control? AfterLast
    {
        get => GetValue(AfterLastProperty);
        set => SetValue(AfterLastProperty, value);
    }

    private void OnPressed(object? sender, RoutedEventArgs e) =>
        _leaving = e.Source is Button { DataContext: ScopeRow { CanRemove: true } row } ? (row, _rows.Items.IndexOf(row)) : null;

    // A row removed by its own button takes the keyboard with it, so the row in its place gets it. A row scrolled away is still in the list.
    private void OnRowGoing(object? sender, ContainerClearingEventArgs e)
    {
        if (_leaving is not { } leaving || _rows.Items.Contains(leaving.Row))
        {
            return;
        }

        _leaving = null;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true })
                {
                    var next = _rows.ItemCount == 0 ? AfterLast : _rows.ContainerFromIndex(Math.Min(leaving.At, _rows.ItemCount - 1))?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.IsEffectivelyVisible);
                    next?.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Loaded);
    }
}
