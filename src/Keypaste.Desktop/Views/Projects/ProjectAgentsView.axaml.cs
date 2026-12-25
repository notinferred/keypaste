using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>What agents can read of the project, environment by environment.</summary>
internal sealed partial class ProjectAgentsView : UserControl
{
    public ProjectAgentsView() => AvaloniaXamlLoader.Load(this);
}
