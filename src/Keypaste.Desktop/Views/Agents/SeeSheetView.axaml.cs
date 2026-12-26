using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The sheet that changes what an agent can see.</summary>
internal sealed partial class SeeSheetView : UserControl
{
    public SeeSheetView() => AvaloniaXamlLoader.Load(this);
}
