using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>Agents › Every agent: the rules every agent follows; everything it reads and does is <see cref="ViewModels.Agents.AgentRulesViewModel"/>'s.</summary>
internal sealed partial class EveryAgentView : UserControl
{
    public EveryAgentView() => AvaloniaXamlLoader.Load(this);
}
