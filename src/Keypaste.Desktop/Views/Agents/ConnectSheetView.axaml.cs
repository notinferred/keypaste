using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The sheet that connects an AI tool.</summary>
internal sealed partial class ConnectSheetView : UserControl
{
    public ConnectSheetView() => AvaloniaXamlLoader.Load(this);
}
