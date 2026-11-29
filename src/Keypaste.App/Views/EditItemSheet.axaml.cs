using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

/// <summary>Edit's sheet over the window: the caret starts in the title, and a field just added takes it at its name.</summary>
internal sealed partial class EditItemSheet : UserControl
{
    private EntriesViewModel? _entries;
    private EntryDetailViewModel? _detail;

    public EditItemSheet()
    {
        AvaloniaXamlLoader.Load(this);

        // A value left showing would stay under the sheet, out of the person's reach to hide.
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && change.NewValue is true)
            {
                Controls.RevealedValue.HideShown();
            }
        };

        // The title the form starts with is taken whole when the keyboard reaches it, so typing replaces it.
        this.FindControl<TextBox>("DraftTitle")!.GotFocus += (sender, e) =>
        {
            if (e.NavigationMethod != NavigationMethod.Pointer && sender is TextBox title)
            {
                title.SelectAll();
            }
        };
    }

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

        WatchDetail();
    }

    private void OnEntriesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EntriesViewModel.Detail))
        {
            WatchDetail();
        }
    }

    private void WatchDetail()
    {
        if (_detail is not null)
        {
            _detail.EditedFieldAdded -= FocusEditedFieldName;
        }

        _detail = _entries?.Detail;

        if (_detail is not null)
        {
            _detail.EditedFieldAdded += FocusEditedFieldName;
        }
    }

    // Below Loaded, so it runs after the handoffs that opening Edit and closing a menu post at Loaded, which take the title.
    private void FocusEditedFieldName(EditedFieldRow added) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Name == "EditedFieldName" && ReferenceEquals(box.DataContext, added)) is { } name)
                {
                    name.BringIntoView();
                    name.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Background);
}
