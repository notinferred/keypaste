using Avalonia.Controls;
using Avalonia.Markup.Xaml;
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

        first?.TakeKeyboard(opensMenu: rows.Count == 1);
    }
}
