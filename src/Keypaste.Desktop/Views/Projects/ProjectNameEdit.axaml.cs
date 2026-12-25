using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A project's new name, typed in its sidebar row or, with <c>in-title</c>, in the title over the rail.</summary>
internal sealed partial class ProjectNameEdit : UserControl
{
    public ProjectNameEdit() => AvaloniaXamlLoader.Load(this);
}
