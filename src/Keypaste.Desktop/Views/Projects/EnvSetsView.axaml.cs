using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Projects: the one open, or the page that makes a new one.</summary>
internal sealed partial class EnvSetsView : UserControl
{
    public EnvSetsView() => AvaloniaXamlLoader.Load(this);
}
