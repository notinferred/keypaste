using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A cell's earlier values, in a popover at it.</summary>
internal sealed partial class ValueChoicesView : UserControl
{
    public ValueChoicesView() => AvaloniaXamlLoader.Load(this);
}
