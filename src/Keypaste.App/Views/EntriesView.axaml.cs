using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

/// <summary>
/// The Entries screen.
/// </summary>
/// <remarks>
/// Everything this screen does — searching, building the group tree, reading and writing the vault —
/// belongs to <see cref="ViewModels.EntriesViewModel"/>, which names no Avalonia type and is
/// therefore assertable with no application and no display. What is here is layout: the keyboard's place when a narrow width swaps the list for the detail.
/// </remarks>
internal sealed partial class EntriesView : UserControl
{
    /// <summary>The name of the list's search field, which Copy reads as outside a field while it has nothing selected.</summary>
    internal const string SearchName = "ListSearch";

    private readonly ListDetail _split;
    private readonly ListBox _rows;
    private EntriesViewModel? _entries;
    private EntryDetailViewModel? _detail;
    private EntryRow? _opened;

    public EntriesView()
    {
        AvaloniaXamlLoader.Load(this);

        _split = this.FindControl<ListDetail>("Split")!;
        _split.HidKeyboardPane += OnKeyboardPaneHid;

        AddHandler(Button.ClickEvent, OnClick, RoutingStrategies.Bubble);

        _rows = this.FindControl<ListBox>("Rows")!;
        _rows.ContainerPrepared += OnRowPrepared;
        _rows.AddHandler(KeyDownEvent, OnRowsKeyDown, RoutingStrategies.Tunnel);

        this.FindControl<TextBox>(SearchName)!.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// The arrows choose through the matches while the keyboard stays in the search, and Return chooses the first, as in Spotlight.
    /// Where the detail would replace the list, only Return chooses, since a choice there hides the search.
    /// </summary>
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _entries is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up when !_split.ListStandsAlone:
                _entries.MoveChoice(e.Key == Key.Down ? 1 : -1);
                ShowChosenRow();
                e.Handled = true;
                break;
            case Key.Enter:
                _entries.ChooseFirstMatch();
                ShowChosenRow();
                e.Handled = true;
                break;
        }
    }

    private void ShowChosenRow()
    {
        if (_entries?.Selected is { } chosen && _rows.Items.IndexOf(chosen) is >= 0 and var index)
        {
            _rows.ScrollIntoView(index);
        }
    }

    /// <summary>The keyboard goes with the pane it was in: from the list to the open item's Back, but not to a form that takes it itself, and from the detail back to the row it came from.</summary>
    private void OnKeyboardPaneHid(ListDetail.Pane pane)
    {
        if (pane == ListDetail.Pane.List)
        {
            _opened = _entries?.Selected;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this) is not Window { IsVisible: true })
                {
                    return;
                }

                if (pane == ListDetail.Pane.Detail)
                {
                    FocusRow(_opened);
                }
                else if (_entries is { IsAdding: false })
                {
                    this.FindControl<Button>("BackToList")?.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Loaded);
    }

    private void FocusRow(EntryRow? row)
    {
        var index = row is null ? -1 : _rows.Items.IndexOf(row);

        if (index < 0)
        {
            _rows.Focus(NavigationMethod.Tab);
            return;
        }

        _rows.ScrollIntoView(index);
        (_rows.ContainerFromIndex(index) ?? _rows).Focus(NavigationMethod.Tab);
    }

    /// <summary>A day's heading names the rows under it and cannot be chosen.</summary>
    private static void OnRowPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        var heading = e.Container.DataContext is RowSection;
        e.Container.Focusable = !heading;
        e.Container.IsEnabled = !heading;
        e.Container.Classes.Set("heading", heading);
    }

    /// <summary>Where the detail would replace the list, a choice would hide it, so the arrows only move the keyboard and Enter or Space opens the row.</summary>
    private void OnRowsKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_split.ListStandsAlone || e.KeyModifiers != KeyModifiers.None || _entries is null)
        {
            return;
        }

        var focused = (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        var rows = _entries.Rows;
        var at = focused?.DataContext is EntryRow current ? rows.ToList().IndexOf(current) : -1;
        var last = rows.Count - 1;

        switch (e.Key)
        {
            case Key.Down or Key.Up or Key.Home or Key.End when last >= 0:
                FocusRow(rows[Math.Clamp(e.Key switch { Key.Down => at + 1, Key.Up => at < 0 ? 0 : at - 1, Key.Home => 0, _ => last }, 0, last)]);
                e.Handled = true;
                break;
            case Key.Enter or Key.Space when focused?.DataContext is EntryRow row:
                _entries.Selected = row;
                e.Handled = true;
                break;
        }
    }

    /// <summary>Find asks for the search, so it comes into reach first; the shell focuses it after the next layout.</summary>
    internal void MakeSearchReachable() => _entries?.MakeSearchReachable(_split.ShowsBack);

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

    private void WatchDetail()
    {
        if (_detail is not null)
        {
            _detail.FieldRebuilt -= FocusFieldMenu;
            _detail.EditedFieldAdded -= FocusEditedFieldName;
        }

        _detail = _entries?.Detail;

        if (_detail is not null)
        {
            _detail.FieldRebuilt += FocusFieldMenu;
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

    /// <summary>A rebuilt row took the keyboard's place with it, so its new ⋯ takes it, keeping the Item menu's field commands on.</summary>
    private void FocusFieldMenu(string field) =>
        Dispatcher.UIThread.Post(
            () => this.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Name == "FieldMenu" && button.DataContext is EntryFieldRow row && row.Name == field)
                ?.Focus(NavigationMethod.Tab),
            DispatcherPriority.Loaded);

    private void OnEntriesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EntriesViewModel.Detail))
        {
            WatchDetail();
        }

        // A new list of rows clears the ListBox's selection, and its binding re-reads Selected inside that change, where the value is lost and then counts as already published.
        if (e.PropertyName == nameof(EntriesViewModel.Selected) && !ReferenceEquals(_rows.SelectedItem, _entries?.Selected))
        {
            _rows.SelectedItem = _entries?.Selected;
        }
    }

    /// <summary>A field's ⋯ asks for that row's menu as the menu key does.</summary>
    // Notes often hold secrets, so a copied selection goes through the clipboard that clears itself, as Copy password does.
    private void OnNotesCopying(object? sender, RoutedEventArgs e)
    {
        if (sender is SelectableTextBlock { SelectedText: { Length: > 0 } selection, DataContext: EntryDetailViewModel detail })
        {
            e.Handled = true;
            _ = detail.CopyNotesSelectionAsync(selection);
        }
    }

    private void OnClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Name: "FieldMenu" } fieldMenu)
        {
            fieldMenu.RaiseEvent(new ContextRequestedEventArgs());
        }
    }
}
