using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The sheet that disconnects an agent.</summary>
internal sealed partial class DisconnectSheetView : UserControl
{
    public DisconnectSheetView() => AvaloniaXamlLoader.Load(this);
}
