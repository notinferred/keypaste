using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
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
    private EnvSetsViewModel? _screen;
    private EnvProjectViewModel? _project;

    public EnvSetsView()
    {
        AvaloniaXamlLoader.Load(this);
        var stages = this.FindControl<ListBox>("StageRows")!;
        stages.SelectionChanged += OnStageChosen;
        stages.ContainerPrepared += (_, e) => e.Container.Classes.Set("editing", e.Container.DataContext is EnvProfileColumn { IsRenaming: true });
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _screen?.PropertyChanged -= OnScreenChanged;
        _screen = DataContext as EnvSetsViewModel;
        _screen?.PropertyChanged += OnScreenChanged;
        Follow(_screen?.OpenProject);
    }

    private void OnScreenChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnvSetsViewModel.OpenProject))
        {
            Follow(_screen?.OpenProject);
        }
    }

    private void Follow(EnvProjectViewModel? project)
    {
        _project?.PropertyChanged -= OnProjectChanged;
        _project = project;
        _project?.PropertyChanged += OnProjectChanged;
    }

    // A stage's name saved or left hands the keyboard to the stage, whose row is made again.
    private void OnProjectChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EnvProjectViewModel.RenamingStage) || _project is not { IsRenamingStage: false })
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true }
                    && this.FindControl<ListBox>("StageRows") is { } stages)
                {
                    (stages is { IsEffectivelyVisible: true, SelectedItem: { } chosen } ? stages.ContainerFromItem(chosen) : MoreButton)?.Focus();
                }
            },
            DispatcherPriority.Background);
    }

    private Button? MoreButton => this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "ProjectMore");

    // The search opens at the button pressed, else at the header's menu, which adds to the stage in view.
    private void OnAddItemPressed(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        this.GetVisualDescendants().OfType<Popup>().FirstOrDefault(popup => popup.Name == "AddItemPopover")?.SetCurrentValue(Popup.PlacementTargetProperty, sender as Control);

    private void OnAddItemOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: { } drawn } popup)
        {
            Popover.FollowResize(popup, this);
            Dispatcher.UIThread.Post(() => drawn.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(), DispatcherPriority.Loaded);
        }
    }

    private void OnAddItemClosed(object? sender, EventArgs e)
    {
        if (sender is not Popup popup)
        {
            return;
        }

        var opener = popup.PlacementTarget;
        popup.SetCurrentValue(Popup.PlacementTargetProperty, MoreButton);
        Dispatcher.UIThread.Post(() => (opener is Button { IsEffectivelyVisible: true } ? opener : MoreButton)?.Focus(), DispatcherPriority.Loaded);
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
