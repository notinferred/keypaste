using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Items;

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
            else if (change.Property == KeyboardHold.IsElsewhereProperty && change.NewValue is false && DataContext is EntriesViewModel { NewItem: { } form })
            {
                form.AwaitsClick = false;
                Announcer.ClearReport(this.FindControl<Control>("NewItemClickFirst")!);
            }
        };

        this.FindControl<Button>("AddNewItemField")!.Click += (_, _) => FocusAddedField();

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

    // After the command the click runs, which adds the row, so the keyboard starts in its name.
    private void FocusAddedField() =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (this.FindControl<ItemsControl>("NewItemCustomFields") is { ItemCount: > 0 } added
                    && added.ContainerFromIndex(added.ItemCount - 1)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Classes.Contains("field-name")) is { } name)
                {
                    name.BringIntoView();
                    name.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Background);

    private void FocusTitle()
    {
        if (this.FindControl<TextBox>("NewItemTitle") is { IsEffectivelyVisible: true } title)
        {
            title.Focus(NavigationMethod.Tab);
        }
    }
}
