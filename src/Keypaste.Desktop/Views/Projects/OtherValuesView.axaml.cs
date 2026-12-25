using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Every key of a project another copy of the vault has another value for, side by side.</summary>
internal sealed partial class OtherValuesView : UserControl
{
    public OtherValuesView() => AvaloniaXamlLoader.Load(this);
}
