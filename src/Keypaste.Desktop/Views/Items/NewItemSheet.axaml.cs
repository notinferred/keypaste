using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Views.Items;

/// <summary>New item's sheet over the window: its grid of templates takes the keyboard on its first tile.</summary>
internal sealed partial class NewItemSheet : UserControl
{
    public NewItemSheet()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Control>("TemplateSheet")!.PropertyChanged += (sender, change) =>
        {
            if (change.Property == IsVisibleProperty && change.NewValue is true)
            {
                Dispatcher.UIThread.Post(FocusFirstTile, DispatcherPriority.Loaded);
            }
        };

        // The form opens with its title holding the keyboard, whether a template was named or chosen from the tiles.
        this.FindControl<Control>("NewItemRows")!.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && change.NewValue is true)
            {
                Dispatcher.UIThread.Post(FocusTitle, DispatcherPriority.Loaded);
            }
        };
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && change.NewValue is true)
            {
                Dispatcher.UIThread.Post(FocusTitle, DispatcherPriority.Loaded);
            }
        };

        // A title or username the form starts with is taken whole when the keyboard reaches it, so typing replaces it.
        this.FindControl<TextBox>("NewItemTitle")!.GotFocus += (sender, e) =>
        {
            if (e.NavigationMethod != NavigationMethod.Pointer && sender is TextBox title)
            {
                title.SelectAll();
            }
        };
        this.FindControl<UsernameBox>("NewEntryUsername")!.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod != NavigationMethod.Pointer && e.Source is TextBox username)
            {
                username.SelectAll();
            }
        };
    }

    private void FocusTitle()
    {
        if (this.FindControl<TextBox>("NewItemTitle") is { IsEffectivelyVisible: true } title)
        {
            title.Focus(NavigationMethod.Tab);
        }
    }

    private void FocusFirstTile()
    {
        if (this.FindControl<Panel>("TemplateTiles")?.GetVisualDescendants().OfType<Button>().FirstOrDefault(tile => tile.IsEffectivelyVisible) is { } first)
        {
            first.Focus(NavigationMethod.Tab);
        }
    }
}
