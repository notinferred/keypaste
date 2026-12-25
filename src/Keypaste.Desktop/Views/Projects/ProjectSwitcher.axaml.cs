using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The open project's name, whose menu lists the sidebar's projects, the open one checked, then New project….</summary>
internal sealed partial class ProjectSwitcher : UserControl
{
    private readonly MenuFlyout _menu;
    private ShellViewModel? _shell;

    public ProjectSwitcher()
    {
        AvaloniaXamlLoader.Load(this);
        _menu = (MenuFlyout)this.FindControl<Button>("ProjectMenu")!.Flyout!;
        _menu.Closed += (_, _) => Fill();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _shell = this.FindAncestorOfType<ShellView>()?.DataContext as ShellViewModel;

        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
        }

        Fill();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
            _shell = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    // Filled before it opens, since rows added while a flyout opens are never drawn.
    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.SidebarRows) or nameof(ShellViewModel.SelectedSidebarRow))
        {
            Fill();
        }
    }

    private void Fill()
    {
        // The row being chosen stays in the menu until it has closed.
        if (_shell is not { } shell || _menu.IsOpen)
        {
            return;
        }

        _menu.Items.Clear();
        _menu.Items.Add(new MenuItem { Classes = { "heading" }, Header = Strings.Projects, Focusable = false });

        foreach (var project in shell.SidebarRows.OfType<ProjectRow>())
        {
            _menu.Items.Add(MenuChoice.Of(
                "ProjectChoice",
                EntryNameSanitizer.Sanitize(project.Name).Text,
                "box",
                Equals(project, shell.SelectedSidebarRow),
                new RelayCommand(() => shell.SelectedSidebarRow = project)));
        }

        _menu.Items.Add(new Separator());
        _menu.Items.Add(new MenuItem { Name = "NewProject", Classes = { "no-keys" }, Header = Strings.NewProjectLabel, Icon = new KpIcon { Icon = "plus" }, Command = shell.NewProjectCommand });
    }
}
