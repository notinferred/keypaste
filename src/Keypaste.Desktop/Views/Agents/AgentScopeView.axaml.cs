using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>What an agent, or all of them, can find.</summary>
internal sealed partial class AgentScopeView : UserControl
{
    public AgentScopeView()
    {
        AvaloniaXamlLoader.Load(this);
        ReachedRows.Follow(this, BringInReached);
    }

    // The last first, so the first is in view whatever the page has no room for.
    private void BringInReached()
    {
        if (DataContext is not AgentScopeViewModel scope || scope.TakeReached() is not { Count: > 0 } rows)
        {
            return;
        }

        Control? first = null;

        foreach (var row in rows.Reverse())
        {
            first = (row is SeenRow project ? ProjectRow(project) : SwitchOf(row)) ?? first;
        }

        first?.Focus(NavigationMethod.Tab);
    }

    private HeldSwitch? SwitchOf(ObservableObject row)
    {
        var view = this.GetVisualDescendants().OfType<ScopeRowView>().FirstOrDefault(view => view.DataContext == row);
        view?.BringIntoView();
        return view?.GetVisualDescendants().OfType<HeldSwitch>().FirstOrDefault();
    }

    private Control? ProjectRow(SeenRow project)
    {
        if (this.GetVisualDescendants().OfType<TickList>().FirstOrDefault(list => list.Items.Contains(project)) is not { } list)
        {
            return null;
        }

        list.ScrollIntoView(project);
        UpdateLayout();
        var view = list.ContainerFromItem(project);
        view?.BringIntoView();
        return view;
    }
}
