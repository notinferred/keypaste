using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>An agent's page, or that of all agents.</summary>
internal sealed partial class AgentPageView : UserControl
{
    public AgentPageView() => AvaloniaXamlLoader.Load(this);
}
