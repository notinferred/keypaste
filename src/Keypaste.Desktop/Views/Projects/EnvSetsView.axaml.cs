using System.ComponentModel;
using Avalonia;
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
    private Visual? _lastFocused;

    public EnvSetsView()
    {
        AvaloniaXamlLoader.Load(this);
        var stages = this.FindControl<ListBox>("StageRows")!;
        stages.SelectionChanged += OnStageChosen;
        AddHandler(GotFocusEvent, (_, e) => _lastFocused = e.Source as Visual);
        this.FindControl<ListDetail>("Split")!.PropertyChanged += (_, e) =>
        {
            if (e.Property == ListDetail.ShowsBackProperty)
            {
                Dispatcher.UIThread.Post(KeepFocusOnTheStage, DispatcherPriority.Background);
            }
        };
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
        if (e.PropertyName == nameof(EnvProjectViewModel.RenamingStage) && _project is { IsRenamingStage: false })
        {
            Dispatcher.UIThread.Post(KeepFocusOnTheStage, DispatcherPriority.Background);
        }
        else if (e.PropertyName == nameof(EnvProjectViewModel.MendedKey))
        {
            Dispatcher.UIThread.Post(FocusTheMendedRow, DispatcherPriority.Background);
        }
    }

    /// <summary>Where the list goes and its stage's name opens a menu in its place, or the other way, the keyboard follows the stage.</summary>
    private void KeepFocusOnTheStage()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true }
            || _lastFocused?.GetSelfAndVisualAncestors().Any(visual => visual is Control { Name: "StageRows" or "AddStage" or "StageMenu" or "StageRenameBox" }) != true)
        {
            return;
        }

        var shown = this.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).ToList();
        var stage = shown.FirstOrDefault(control => control.Name == "StageRenameBox")
            ?? shown.OfType<ListBox>().FirstOrDefault(list => list.Name == "StageRows") switch
            {
                { SelectedItem: { } chosen } stages => stages.ContainerFromItem(chosen),
                _ => shown.FirstOrDefault(control => control.Name == "StageMenu"),
            };
        stage?.Focus();
    }

    // Linking, restoring or picking an item makes the row again, and with it the button that held the keyboard.
    private void FocusTheMendedRow()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true })
        {
            return;
        }

        var rows = this.GetVisualDescendants().OfType<ItemsControl>().First(list => list.Name == "VariableRows");
        var mended = _project?.Rows.ToList().FindIndex(row => row.Key == _project.MendedKey) ?? -1;
        rows.ScrollIntoView(mended);
        rows.ContainerFromIndex(mended)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true })?.Focus();
    }

    private void OnVariableRowPressed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (e.Source is Button { Name: "LinkVariable" } link)
        {
            this.GetVisualDescendants().OfType<Popup>().First(popup => popup.Name == "LinkPicker").SetCurrentValue(Popup.PlacementTargetProperty, link);
        }
    }

    private Button? MoreButton => this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "ProjectMore");

    // The search opens at the button pressed, else at the header's menu, which adds to the stage in view.
    private void OnAddItemPressed(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        this.GetVisualDescendants().OfType<Popup>().FirstOrDefault(popup => popup.Name == "AddItemPopover")?.SetCurrentValue(Popup.PlacementTargetProperty, sender as Control);

    private void OnSearchOpened(object? sender, EventArgs e)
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
