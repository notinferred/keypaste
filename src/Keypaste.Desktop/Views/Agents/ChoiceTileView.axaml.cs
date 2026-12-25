using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>One of a few large choices shown side by side.</summary>
internal sealed partial class ChoiceTileView : UserControl
{
    public ChoiceTileView() => AvaloniaXamlLoader.Load(this);
}
