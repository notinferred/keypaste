using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The stage in view, whose menu lists the project's stages, the open one checked, then Add a stage.</summary>
internal sealed partial class StageSwitcher : UserControl
{
    private readonly MenuFlyout _menu;
    private EnvProjectViewModel? _project;

    public StageSwitcher()
    {
        AvaloniaXamlLoader.Load(this);
        _menu = (MenuFlyout)this.FindControl<Button>("StageMenu")!.Flyout!;
        _menu.Closed += (_, _) => Fill();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _project?.PropertyChanged -= OnProjectChanged;
        _project = DataContext as EnvProjectViewModel;
        _project?.PropertyChanged += OnProjectChanged;
        Fill();
    }

    // Filled before it opens, since rows added while a flyout opens are never drawn.
    private void OnProjectChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EnvProjectViewModel.Columns) or nameof(EnvProjectViewModel.SelectedProfile))
        {
            Fill();
        }
    }

    private void Fill()
    {
        // The row being chosen stays in the menu until it has closed.
        if (_project is not { } project || _menu.IsOpen)
        {
            return;
        }

        _menu.Items.Clear();
        _menu.Items.Add(new MenuItem { Classes = { "heading" }, Header = Strings.Stages, Focusable = false });

        foreach (var stage in project.Columns)
        {
            _menu.Items.Add(MenuChoice.Of(
                "StageChoice",
                stage.DisplayName,
                stage.Icon,
                string.Equals(stage.Name, project.SelectedProfile, StringComparison.Ordinal),
                stage.Select,
                stage.IsProtected ? stage.State : string.Empty));
        }

        _menu.Items.Add(new Separator());
        _menu.Items.Add(new MenuItem { Name = "MenuAddStage", Classes = { "no-keys" }, Header = Strings.AddAStage, Icon = new KpIcon { Icon = "plus" }, Command = project.BeginAddProfileCommand });
    }
}
