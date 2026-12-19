using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>
/// The Projects place: a project's stages in the list pane and the chosen stage's variables beside them.
/// </summary>
/// <remarks>
/// No code behind the XAML beyond loading it and marking the list's heading. The reveal lives in
/// <see cref="Controls.RevealedValue"/>, which hides itself, and the "one at a
/// time" rule also in <see cref="EnvProjectViewModel"/>, where it is assertable without a display.
/// </remarks>
internal sealed partial class EnvSetsView : UserControl
{
    public EnvSetsView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<ListBox>("StageRows")!.ContainerPrepared += OnStageRowPrepared;
    }

    /// <summary>The Stages heading names the rows under it and cannot be chosen.</summary>
    private static void OnStageRowPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        var heading = e.Container.DataContext is ProjectListHeading;
        e.Container.Focusable = !heading;
        e.Container.IsEnabled = !heading;
        e.Container.Classes.Set("heading", heading);
    }
}
