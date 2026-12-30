using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Which values an environment takes from another.</summary>
internal sealed partial class CopyValuesView : UserControl
{
    public CopyValuesView() => AvaloniaXamlLoader.Load(this);
}
