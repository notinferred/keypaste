using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A stage's new name, typed in its row or, where the window has no room for the list, in the header with <c>in-header</c>.</summary>
internal sealed partial class StageNameEdit : UserControl
{
    public StageNameEdit() => AvaloniaXamlLoader.Load(this);
}
