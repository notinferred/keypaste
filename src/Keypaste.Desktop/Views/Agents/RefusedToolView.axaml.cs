using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The page of what is set to Never and nothing is connected by.</summary>
internal sealed partial class RefusedToolView : UserControl
{
    public RefusedToolView() => AvaloniaXamlLoader.Load(this);
}
