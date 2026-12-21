using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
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
    public EnvSetsView()
    {
        AvaloniaXamlLoader.Load(this);
        var stages = this.FindControl<ListBox>("StageRows")!;
        stages.SelectionChanged += OnStageChosen;
    }

    private static void OnStageChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: EnvProfileColumn { IsSelected: false } chosen } stages)
        {
            return;
        }

        // Leaving an empty stage removes it. The list must finish reading its old selection before its rows change.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(stages.SelectedItem, chosen) && stages.DataContext is EnvProjectViewModel project && project.Columns.Contains(chosen))
            {
                chosen.Select.Press();
            }
        });
    }
}
