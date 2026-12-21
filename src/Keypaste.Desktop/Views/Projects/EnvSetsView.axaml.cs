using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>
/// The Projects place: a project's stages in the list pane and the chosen stage's variables beside them.
/// </summary>
/// <remarks>
/// <see cref="Controls.RevealedValue"/> hides itself. <see cref="EnvProjectViewModel"/> allows only one reveal at a time.
/// </remarks>
internal sealed partial class EnvSetsView : UserControl
{
    public EnvSetsView() => AvaloniaXamlLoader.Load(this);
}
