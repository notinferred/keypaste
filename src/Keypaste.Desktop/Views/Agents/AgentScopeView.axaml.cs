using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>What an agent, or all of them, can find.</summary>
internal sealed partial class AgentScopeView : UserControl
{
    public AgentScopeView() => AvaloniaXamlLoader.Load(this);
}
