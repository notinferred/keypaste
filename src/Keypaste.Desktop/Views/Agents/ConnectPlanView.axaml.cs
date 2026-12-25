using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>What connecting one tool adds or runs, in the Connect sheet, once for each tool ticked.</summary>
internal sealed partial class ConnectPlanView : UserControl
{
    public ConnectPlanView() => AvaloniaXamlLoader.Load(this);
}
