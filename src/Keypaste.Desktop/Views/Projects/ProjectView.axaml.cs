using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One project's pages. A press outside the value being typed keeps it and closes it, and Save answers its shortcut from anywhere on them.</summary>
internal sealed partial class ProjectView : UserControl
{
    private EnvProjectViewModel? _project;
    private Window? _window;

    public ProjectView()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _project?.Table.PropertyChanged -= OnTableChanged;
        _project = DataContext as EnvProjectViewModel;
        _project?.Table.PropertyChanged += OnTableChanged;
        Narrow(Bounds.Width);
    }

    // Values that show beside one another hide when any other shown value does, and as the window or the project is left.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RevealedValue.HidingAll += HideRevealed;

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _window = window;
            window.Deactivated += OnWindowLeft;
            window.PropertyChanged += OnWindowChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        RevealedValue.HidingAll -= HideRevealed;
        HideRevealed();

        if (_window is { } window)
        {
            window.Deactivated -= OnWindowLeft;
            window.PropertyChanged -= OnWindowChanged;
            _window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void HideRevealed() => _project?.Table.HideRevealed();

    private void OnWindowLeft(object? sender, EventArgs e) => HideRevealed();

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if ((change.Property == Window.WindowStateProperty && change.NewValue is WindowState.Minimized)
            || (change.Property == IsVisibleProperty && change.NewValue is false))
        {
            HideRevealed();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Narrow(e.NewSize.Width);
    }

    private void Narrow(double width)
    {
        if (_project is not null && width > 0)
        {
            _project.IsNarrow = width < Token.Of<double>("KpNarrowStack") - Token.Of<double>("KpRailWidth");
        }
    }

    private void OnTableChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The bar goes with the last change, and the keyboard with it.
        if (e.PropertyName is null or "" or nameof(ProjectTableViewModel.IsSaving) && _project is { Table.HasChanges: false }
            && this.FindControl<Control>("ChangesBar") is { IsKeyboardFocusWithin: true })
        {
            this.FindControl<Button>("NewKey")?.Focus();
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && e.KeyModifiers is KeyModifiers.Meta or KeyModifiers.Control && _project is { Table: { HoldsWork: true } or { Editing: not null } } project)
        {
            e.Handled = true;
            project.Table.SaveCommand.Execute(null);
        }
        else if (e.Key == Key.Escape && _project is { Table: { Query.Length: > 0 } table } && this.FindControl<Control>("FindKey") is { IsKeyboardFocusWithin: true })
        {
            e.Handled = true;
            table.Query = string.Empty;
        }
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_project?.Table is { Editing: not null } table && e.Source is Visual pressed
            && !pressed.GetSelfAndVisualAncestors().Any(part => part is TableEditor or TableCellView))
        {
            table.EndEdit();
        }
    }
}
