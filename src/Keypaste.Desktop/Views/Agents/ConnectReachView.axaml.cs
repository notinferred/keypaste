using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The vaults the tools being connected will reach, one row in the Connect sheet however many are ticked.</summary>
internal sealed partial class ConnectReachView : UserControl
{
    public ConnectReachView() => AvaloniaXamlLoader.Load(this);
}
