using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>What happens when an agent, or any of them, uses something.</summary>
internal sealed partial class AgentAccessView : UserControl
{
    public AgentAccessView()
    {
        AvaloniaXamlLoader.Load(this);
        ReachedRows.Follow(this, BringInReached);
    }

    // The last first, so the first is in view whatever the page has no room for.
    private void BringInReached()
    {
        if (DataContext is not AgentAccessViewModel access || access.TakeReached() is not { Count: > 0 } rows)
        {
            return;
        }

        var tables = this.GetVisualDescendants().OfType<SettingRowsView>().ToList();
        SettingRowView? first = null;

        foreach (var row in rows.Reverse())
        {
            first = tables.Select(table => table.BringIn(row)).OfType<SettingRowView>().FirstOrDefault() ?? first;
        }

        if (first is null)
        {
            return;
        }

        if (rows.Count > 1 || TopLevel.GetTopLevel(this) is not Window { IsActive: false } window)
        {
            first.TakeKeyboard(opensMenu: rows.Count == 1);
            return;
        }

        first.TakeKeyboard(opensMenu: false);
        OpenOnceInFront(window, first);
    }

    // A menu opened behind another program closes again as its window comes forward.
    private void OpenOnceInFront(Window window, SettingRowView row)
    {
        var asked = row.DataContext;
        window.Activated += OnActivated;

        void OnActivated(object? sender, EventArgs e)
        {
            window.Activated -= OnActivated;
            Dispatcher.UIThread.Post(
                () =>
                {
                    // Wherever the person went meanwhile, the keyboard stays there.
                    if (row.IsKeyboardFocusWithin && ReferenceEquals(row.DataContext, asked))
                    {
                        row.TakeKeyboard(opensMenu: true);
                    }
                },
                DispatcherPriority.Input);
        }
    }
}
