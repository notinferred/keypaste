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

    private EntriesViewModel? _entries;

    private NewItemViewModel? _form;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_entries is not null)
        {
            _entries.PropertyChanged -= OnEntriesChanged;
        }

        _entries = DataContext as EntriesViewModel;

        if (_entries is not null)
        {
            _entries.PropertyChanged += OnEntriesChanged;
        }

        WatchForm();
    }

    private void OnEntriesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EntriesViewModel.NewItem))
        {
            WatchForm();
        }
    }

    private void WatchForm()
    {
        if (_form is not null)
        {
            _form.Refused -= FocusRefused;
            _form.DatabaseRefused -= FocusDatabase;
            _form.PropertyChanged -= OnFormChanged;
        }

        _form = _entries?.NewItem;

        if (_form is not null)
        {
            _form.Refused += FocusRefused;
            _form.DatabaseRefused += FocusDatabase;
            _form.PropertyChanged += OnFormChanged;
        }
    }

    // The title comes once the database is chosen, whose list held the keyboard.
    private void OnFormChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NewItemViewModel.CanSave))
        {
            Dispatcher.UIThread.Post(FocusTitle, DispatcherPriority.Loaded);
        }
    }

    private void FocusDatabase(Core.DatabaseProblem problem) => Dispatcher.UIThread.Post(() => this.FindControl<DatabaseFormView>("NewItemDatabase")?.Focus(problem));

    // What Save refused takes the keyboard, once the form takes typing again and its row is drawn.
    private void FocusRefused(NewItemPart part, NewItemCustomField? field) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if ((field is null ? InputOf(part) : InputOf(field)) is { } target)
                {
                    target.BringIntoView();
                    target.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Background);

    private Control? InputOf(NewItemPart part) =>
        this.FindControl<Control>(part switch
        {
            NewItemPart.KeyName => "NewItemKeyName",
            NewItemPart.KeyValue => "NewItemKeyValue",
            NewItemPart.OneTimeCode => "NewItemOneTimeCode",
            _ => "NewItemTitle",
        });

    // A row whose pasted lines wait for an answer has only its answers to give the keyboard.
    private Control? InputOf(NewItemCustomField field)
    {
        List<Control> places = [.. this.GetVisualDescendants().OfType<Control>().Where(control => (control.DataContext == field || control.DataContext == field.Paste) && TakesKeyboard(control))];

        return places.FirstOrDefault(place => place is TextBox or MaskedInput && place.Classes.Contains("field-name") != field.IsValueRefused) ?? places.FirstOrDefault();
    }

    private static bool TakesKeyboard(Control control) => control is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true };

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
        if (_form is { CanSave: false })
        {
            // The list is made once the form is laid out.
            Dispatcher.UIThread.Post(() => this.FindControl<DatabaseFormView>("NewItemDatabase")?.FocusChoices(), DispatcherPriority.Background);
            return;
        }

        if (this.FindControl<TextBox>("NewItemTitle") is { IsEffectivelyVisible: true } title)
        {
            title.Focus(NavigationMethod.Tab);
        }
    }
}
