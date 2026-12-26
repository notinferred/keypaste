using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Which environments the table shows, and a new one.</summary>
internal sealed partial class EnvironmentsMenu : UserControl
{
    public EnvironmentsMenu() => AvaloniaXamlLoader.Load(this);
}
