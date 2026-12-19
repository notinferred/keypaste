using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.Controls;

namespace Keypaste.Desktop.Views.Items;

/// <summary>New item's form in the item pane, its title holding the keyboard as it opens.</summary>
internal sealed partial class NewItemSheet : UserControl
{
    public NewItemSheet()
    {
        AvaloniaXamlLoader.Load(this);
        // The form opens with its title holding the keyboard.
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
}
