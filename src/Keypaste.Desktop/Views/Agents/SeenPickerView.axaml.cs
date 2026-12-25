using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>What an agent can see: its three tiles, and the projects or the places and items under them.</summary>
internal sealed partial class SeenPickerView : UserControl
{
    public SeenPickerView() => AvaloniaXamlLoader.Load(this);
}
