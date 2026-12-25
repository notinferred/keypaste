using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The sheet that chooses when agents ask.</summary>
internal sealed partial class WhenSheetView : UserControl
{
    public WhenSheetView() => AvaloniaXamlLoader.Load(this);
}
