using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>What happens when an agent, or any of them, uses something.</summary>
internal sealed partial class AgentAccessView : UserControl
{
    public AgentAccessView() => AvaloniaXamlLoader.Load(this);
}
