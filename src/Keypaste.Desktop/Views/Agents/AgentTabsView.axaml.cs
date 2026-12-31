using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The two pages of an agent as tabs, which the arrow keys move between.</summary>
internal sealed partial class AgentTabsView : UserControl
{
    public AgentTabsView() => AvaloniaXamlLoader.Load(this);
}
