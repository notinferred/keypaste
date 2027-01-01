using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>A table of an agent's settings.</summary>
internal sealed partial class SettingRowsView : UserControl
{
    private readonly ItemsControl _rows;

    public SettingRowsView()
    {
        AvaloniaXamlLoader.Load(this);
        _rows = this.FindControl<ItemsControl>("Rows")!;
        _rows.Items.CollectionChanged += OnRowsChanged;
    }

    /// <summary>Scrolls a row into view, which makes it where it was out of sight.</summary>
    /// <param name="row">The row.</param>
    /// <returns>Its view, or null where this table doesn't have it.</returns>
    internal SettingRowView? BringIn(AgentSettingRow row)
    {
        if (!_rows.Items.Contains(row))
        {
            return null;
        }

        _rows.ScrollIntoView(row);
        UpdateLayout();
        return _rows.ContainerFromItem(row)?.GetVisualDescendants().OfType<SettingRowView>().FirstOrDefault();
    }

    // The panel can recycle the button of a moved row even though the row itself stays.
    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Button { DataContext: AgentSettingRow row, Name: { } name }
            || e.OldItems?.Contains(row) != true)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null && _rows.Items.Contains(row))
                {
                    _rows.ScrollIntoView(row);
                    _rows.ContainerFromItem(row)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == name)?.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Loaded);
    }
}
