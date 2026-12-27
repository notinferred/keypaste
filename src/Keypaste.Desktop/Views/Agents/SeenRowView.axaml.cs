using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>A row that is ticked, or the heading over some.</summary>
internal sealed partial class SeenRowView : UserControl
{
    public SeenRowView() => AvaloniaXamlLoader.Load(this);
}
