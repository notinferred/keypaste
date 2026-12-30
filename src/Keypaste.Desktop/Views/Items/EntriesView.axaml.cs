using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Items;

/// <summary>
/// The Entries screen.
/// </summary>
/// <remarks>
/// Everything this screen does — searching, building the group tree, reading and writing the vault —
/// belongs to <see cref="ViewModels.Items.EntriesViewModel"/>, which names no Avalonia type and is
/// therefore assertable with no application and no display. What is here is layout: the keyboard's place when a narrow width swaps the list for the detail.
/// </remarks>
internal sealed partial class EntriesView : UserControl
{
    private readonly ListDetail _split;
    private readonly ListBox _rows;
    private EntriesViewModel? _entries;
    private EntryDetailViewModel? _detail;
    private EntryRow? _opened;
    private (HeldKeyboard Keyboard, int Row, string? Field)? _held;

    private readonly KeyboardTurn _turn;

    // The field Type last opened for, which a question about its type gives the keyboard back to.
    private string? _typedField;
    private HeldKeyboard? _heldBeforeLoosening;
    private readonly KeyboardTurn _looseningTurn;

    private HeldKeyboard? _heldBeforeType;
    private readonly KeyboardTurn _typeTurn;

    public EntriesView()
    {
        AvaloniaXamlLoader.Load(this);

        _turn = new KeyboardTurn(this);
        _looseningTurn = new KeyboardTurn(this);
        _typeTurn = new KeyboardTurn(this);
        _split = this.FindControl<ListDetail>("Split")!;
        _split.HidKeyboardPane += OnKeyboardPaneHid;

        var list = this.FindControl<ItemListView>("List")!;
        _rows = list.Rows;
        _rows.SelectionChanged += OnRowsSelectionChanged;
        _rows.AddHandler(KeyDownEvent, OnRowsKeyDown, RoutingStrategies.Tunnel);
        _rows.GotFocus += (_, e) =>
        {
            if (e.Source is ListBoxItem row)
            {
                RowKeys.WaitForHeld(row);
            }
        };
        _rows.AddHandler(PointerPressedEvent, OnRowPressed, RoutingStrategies.Tunnel);
        _rows.AddHandler(PointerMovedEvent, OnRowDragged, RoutingStrategies.Tunnel);
        _rows.AddHandler(PointerReleasedEvent, OnRowReleased, RoutingStrategies.Tunnel);

        // The title an edit starts with is taken whole when the keyboard reaches it, so typing replaces it.
        AddHandler(GotFocusEvent, OnFieldGotFocus, RoutingStrategies.Bubble);

        AddHandler(GotFocusEvent, (_, e) => KeyboardMoved(e.Source), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, e) => KeyboardMoved(e.NewFocusedElement), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnPressStarted, RoutingStrategies.Tunnel, handledEventsToo: true);

        // Edit's keys in the item pane: ⌘E or Return opens it, ⌘S saves and Esc cancels, once an editor has not taken the key itself.
        AddHandler(KeyDownEvent, OnPaneKeyDown, RoutingStrategies.Bubble);

        // Selection and clipboard shortcuts must leave a masked edit hidden, even when its buttons have focus.
        AddHandler(KeyDownEvent, OnEditTouched, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnEditTouched, RoutingStrategies.Tunnel, handledEventsToo: true);

        // The one-time code's sheet is drawn over the window, out of this view, so its keys and clicks are heard on it.
        TotpSetup.AddHandler(KeyDownEvent, OnSetupTouched, RoutingStrategies.Tunnel, handledEventsToo: true);
        TotpSetup.AddHandler(PointerPressedEvent, OnSetupTouched, RoutingStrategies.Tunnel, handledEventsToo: true);

        // Return held since the menu that opened the sheet is no press on its key's box, which would save.
        var key = this.FindControl<MaskedInput>("NewTotp")!;
        key.AddHandler(GotFocusEvent, (_, _) => RowKeys.WaitForHeld(key), RoutingStrategies.Bubble, handledEventsToo: true);

        // Clear search leaves with the empty list it sat in, so the keyboard goes to the list it brings back rather than to nothing.
        list.ClearSearch.Click += (_, _) => Dispatcher.UIThread.Post(() => FocusRow(_entries?.Selected), DispatcherPriority.Loaded);

        // Search all vaults goes once pressed, or as the only other vault locks, so the keyboard goes to the results or to what the empty list offers instead.
        list.SearchEveryVault.LostFocus += (_, _) =>
        {
            if (!list.SearchEveryVault.IsEffectivelyVisible)
            {
                Dispatcher.UIThread.Post(FocusList, DispatcherPriority.Loaded);
            }
        };
    }

    // The row, its eye and its Copy button all belong to the same value. A note's row does too when it reads as text, so Copy there never takes the item's password.
    internal static FieldRow? ProtectedRow(Visual? source)
    {
        var row = source?.FindAncestorOfType<FieldRow>(includeSelf: true);
        return row?.DataContext switch
        {
            ItemField field when !field.ShowsText || field.IsMultiline => row,
            GeneratedPasswordRow => row,
            EntryRevisionRow when row.GetVisualDescendants().OfType<CopyableValue>().Any(cell => cell.Masked) => row,
            _ => null,
        };
    }

    private void OnPaneKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _detail is not { } detail || e.Source is not Visual source || !InItemPane(source))
        {
            return;
        }

        if (e is { Key: Key.C, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta } && ProtectedRow(source) is { } protectedRow)
        {
            e.Handled = true;
            RowKeys.WaitForRelease(protectedRow, Key.C);
            var isReadable = protectedRow.DataContext is ItemField { ShowsText: true, ShowsValue: true };
            if (_window is { IsActive: true } && (isReadable || protectedRow.GetVisualDescendants().OfType<RevealedValue>().Any(value => value.IsEffectivelyVisible && value.IsRevealed)))
            {
                var copy = protectedRow.DataContext switch
                {
                    ItemField field when isReadable || field.RevealSource is not null => field.CopyValueCommand,
                    EntryRevisionRow => protectedRow.GetVisualDescendants().OfType<CopyableValue>().First(cell => cell.Masked).Command,
                    GeneratedPasswordRow kept => kept.CopyCommand,
                    _ => null,
                };
                copy?.Press();
            }

            return;
        }

        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.None } && source is FieldRow row
            && row.DataContext is ItemField { HasCode: false } or EmptyTemplateRow
            && RowClick.GetCommand(row) is { } ask && ask.CanExecute(null))
        {
            e.Handled = true;
            ask.Execute(null);
            RowKeys.WaitForRelease(row, Key.Space);
            return;
        }

        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        var run = (e.Key, e.KeyModifiers, detail.IsEditing) switch
        {
            (Key.S, var modifiers, true) when modifiers == command => detail.SaveCommand,
            (Key.Escape, KeyModifiers.None, true) => detail.CancelCommand,
            (Key.E, var modifiers, false) when modifiers == command => detail.EditCommand,
            (Key.Enter, KeyModifiers.None, false) when source is not (Button or TextBox or ToggleButton) => detail.EditCommand,
            _ => (System.Windows.Input.ICommand?)null,
        };

        if (run?.CanExecute(null) == true)
        {
            run.Execute(null);
            e.Handled = true;
        }
    }

    private bool InItemPane(Visual source) =>
        this.FindControl<ContentControl>("EntryPane") is { } pane && source.GetSelfAndVisualAncestors().Contains(pane);

    private bool InNewItem(Visual source) =>
        this.FindControl<NewItemSheet>("NewItemPane") is { } form && source.GetSelfAndVisualAncestors().Contains(form);

    /// <summary>
    /// Edit opened: the keyboard goes to the editor of the row that held it, or to the first row's, its caret at the value's end with
    /// nothing selected, so a key adds to the value rather than replacing it.
    /// </summary>
    private void FocusEditFrom(EntryDetailViewModel detail, FieldRow? from) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_detail != detail || !detail.IsEditing || this.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(found => found.Name == "ItemColumn") is not { } column)
                {
                    return;
                }

                // Generate can open Edit and the generator together. Its window has the keyboard.
                if (_detail.HasGenerator)
                {
                    return;
                }

                // Add tag and Add a note disappear as Edit opens. Their new rows take the keyboard.
                if (_detail.EditStartsAt is ViewModels.Items.NewItemField.Tags or ViewModels.Items.NewItemField.Notes)
                {
                    var name = _detail.EditStartsAt == ViewModels.Items.NewItemField.Tags ? "TagsRow" : "NotesRow";
                    from = column.GetVisualDescendants().OfType<FieldRow>().FirstOrDefault(row => row.Name == name);
                }

                // The value takes the caret, not a field's name typed in its label's place.
                bool Takes(Control input) => input is TextBox or SecretEditor or AutoCompleteBox or CalendarDatePicker && input.Name != "EditedFieldName" && input.IsEffectivelyVisible && input.IsEffectivelyEnabled;
                // A field's editor lies over its row, beside it in the row's panel, rather than inside it.
                var first = from?.GetVisualDescendants().OfType<Control>().FirstOrDefault(Takes)
                    ?? (from?.GetVisualParent() as Panel)?.GetVisualDescendants().OfType<Control>().FirstOrDefault(Takes)
                    ?? column.GetVisualDescendants().OfType<Control>().FirstOrDefault(Takes);

                if (first is null)
                {
                    return;
                }

                first.Focus(NavigationMethod.Tab);

                if ((first as TextBox ?? first.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()) is { } box)
                {
                    box.ClearSelection();
                    box.CaretIndex = box.Text?.Length ?? 0;
                }
            },
            DispatcherPriority.Background);

    private static void OnFieldGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is TextBox { Name: "DraftTitle" } title && e.NavigationMethod != NavigationMethod.Pointer)
        {
            title.SelectAll();
        }
    }

    /// <summary>
    /// The arrows in the title bar's search choose through the matches while the keyboard stays there, and Return chooses the first, as in Spotlight.
    /// Where the detail would replace the list, only Return chooses, since a choice there hides the list.
    /// </summary>
    /// <returns>Whether the key chose something.</returns>
    internal bool ChooseFromSearch(Key key, KeyModifiers modifiers)
    {
        if (modifiers != KeyModifiers.None || _entries is null)
        {
            return false;
        }

        switch (key)
        {
            case Key.Down or Key.Up when !_split.ListStandsAlone:
                _entries.MoveChoice(key == Key.Down ? 1 : -1);
                ShowChosenRow();
                return true;
            case Key.Enter:
                _entries.ChooseFirstMatch();
                ShowChosenRow();
                return true;
            default:
                return false;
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

    /// <summary>An empty list has no row for the keyboard, so it goes to what the empty list offers, or to the sidebar's place it lists.</summary>
    private void FocusEmptyList()
    {
        if (this.FindControl<ItemListView>("List")!.ListEmpty.GetVisualDescendants().OfType<Button>().FirstOrDefault(offer => offer.IsEffectivelyVisible) is { } offer)
        {
            offer.Focus(NavigationMethod.Tab);
        }
        else
        {
            this.FindAncestorOfType<ShellView>()?.FocusChosenRow();
        }
    }

    /// <summary>The keyboard goes to the list's chosen row, or to Back where the item opened in the list's place, unless something else has taken it or the page has gone.</summary>
    private void FocusList()
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { FocusManager: { } focus } || focus.GetFocusedElement() is Control { IsEffectivelyVisible: true })
        {
            return;
        }

        if (_rows.IsEffectivelyVisible || _entries is { ShowsListEmpty: true })
        {
            FocusRow(_entries?.Selected);
        }
        else
        {
            this.FindControl<Button>("BackToList")?.Focus(NavigationMethod.Tab);
        }
    }

    /// <summary>Gives the keyboard to a row, or to the first item when the list has no such row, as for an open variable that All items leaves out.</summary>
    private void FocusRow(object? row)
    {
        if (_rows.ItemCount == 0)
        {
            FocusEmptyList();
            return;
        }

        var index = _rows.Items.IndexOf(row is EntryRow item ? _rows.Items.OfType<EntryRow>().FirstOrDefault(item.IsSameItem) : row);

        if (index < 0)
        {
            index = Math.Max(_rows.Items.IndexOf(_rows.Items.OfType<EntryRow>().FirstOrDefault()), 0);
        }

        _rows.ScrollIntoView(index);
        (_rows.ContainerFromIndex(index) ?? _rows).Focus(NavigationMethod.Tab);
    }

    /// <summary>
    /// Shift with an arrow and type-ahead select through the list's own keys, which know no headings, so a heading chosen that way gives the choice back;
    /// rows added with Command- or Ctrl-click and Shift-click are the chosen rows Move to folder, a drag, Duplicate and Move to Trash act on.
    /// </summary>
    private void OnRowsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_rows.SelectedItem is ListSection)
        {
            _rows.SelectedItem = _entries?.ListSelection;
        }

        if (_entries is not null)
        {
            // Rows replaced inside a click, as closing New item's form does, leave SelectedItems short of what the selection holds.
            _entries.Chosen = [.. _rows.Selection.SelectedItems.OfType<EntryRow>()];
        }
    }

    /// <summary>What a drag of items from the list carries: only that it is one, since the shell moves the rows chosen.</summary>
    internal static readonly DataFormat<string> ItemsFormat = DataFormat.CreateInProcessFormat<string>("keypaste-items");

    /// <summary>
    /// The same mark in a format the system's drag pasteboard holds, empty and never read back: macOS makes one dragging item per item and aborts when
    /// an item writes nothing, as one with only an in-process format does.
    /// </summary>
    internal static readonly DataFormat<string> ItemsPasteboardFormat = DataFormat.CreateStringApplicationFormat("keypaste-items");

    /// <summary>A drag of the chosen rows: one item that names no row and holds no value, since other apps can read a drag's pasteboard.</summary>
    internal static DataTransfer ChosenItemsDrag()
    {
        var item = new DataTransferItem();
        item.Set(ItemsFormat, string.Empty);
        item.Set(ItemsPasteboardFormat, string.Empty);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    private const double _dragStartsAfter = 6;
    private (PointerPressedEventArgs Args, EntryRow Row, bool KeepsChosen)? _press;

    /// <summary>A press on a row that may start a drag; one on a row among several chosen keeps them chosen until the press ends without a drag.</summary>
    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        _press = null;

        if (_entries is null || !e.GetCurrentPoint(_rows).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is not EntryRow row)
        {
            return;
        }

        var keepsChosen = e.KeyModifiers == KeyModifiers.None && _entries.Chosen.Count > 1 && _entries.Chosen.Contains(row);
        _press = (e, row, keepsChosen);

        if (keepsChosen)
        {
            e.Handled = true;
        }
    }

    /// <summary>A press that moves far enough drags the chosen rows, which a folder in the sidebar takes (Interaction 11).</summary>
    private void OnRowDragged(object? sender, PointerEventArgs e)
    {
        if (_press is not { Args: var press } || !e.GetCurrentPoint(_rows).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var moved = e.GetPosition(_rows) - press.GetPosition(_rows);

        if (Math.Abs(moved.X) + Math.Abs(moved.Y) < _dragStartsAfter)
        {
            return;
        }

        _press = null;
        _ = DragChosenAsync(press);
    }

    private static async Task DragChosenAsync(PointerPressedEventArgs press)
    {
        using var data = ChosenItemsDrag();
        await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move).ConfigureAwait(true);
    }

    /// <summary>A press on one of several chosen rows that did not drag chooses that row alone, as a click does.</summary>
    private void OnRowReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_press is { KeepsChosen: true, Row: var row } && _entries is not null)
        {
            _rows.SelectedItem = row;
            _entries.Selected = row;
        }

        _press = null;
    }

    /// <summary>
    /// Lets go of each row the page remembers whose vault is locked or that the list no longer has; one folded away or whose values changed stays, for the
    /// way back to the list and the press under way.
    /// </summary>
    private void ForgetGoneRows()
    {
        if (_opened is { } opened && IsGone(opened))
        {
            _opened = null;
        }

        if (_press is { Row: var pressed } && IsGone(pressed))
        {
            _press = null;
        }

        // A list that closed is empty, and the one that follows it, as when another vault locks, says which rows stay.
        bool IsGone(EntryRow row) => row.Vault is { IsUnlocked: false } || (_entries is not { IsClosed: true } && _entries?.Rows.Any(row.IsSameItem) != true);
    }

    /// <summary>
    /// The arrows walk the rows as drawn, headings that fold included, and choose an item as they reach it, or only move the keyboard where the detail would replace
    /// the list; on a heading, Return, Space and Left or Right fold it.
    /// </summary>
    private void OnRowsKeyDown(object? sender, KeyEventArgs e)
    {
        // Shift with an arrow walks as the arrow does: the list chooses one row at a time.
        if (e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) || _entries is null)
        {
            return;
        }

        var focused = (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        var rows = _rows.Items.Cast<object>().Where(row => row is not ListSection { CanFold: false }).ToList();
        var at = focused?.DataContext is { } current ? rows.IndexOf(current) : -1;
        var last = rows.Count - 1;

        switch (e.Key)
        {
            case Key.Down or Key.Up or Key.Home or Key.End when last >= 0:
                var next = rows[Math.Clamp(e.Key switch { Key.Down => at + 1, Key.Up => at < 0 ? 0 : at - 1, Key.Home => 0, _ => last }, 0, last)];
                FocusRow(next);

                if (next is EntryRow chosen && !_split.ListStandsAlone)
                {
                    _entries.Selected = chosen;
                }

                e.Handled = true;
                break;
            case Key.Enter or Key.Space or Key.Left or Key.Right when focused?.DataContext is ListSection section && Folds(e.Key, !section.IsCollapsed):
                _entries.ToggleSectionCommand.Execute(section);
                FocusAfterFold(row => row is ListSection folded && folded.Key == section.Key);
                e.Handled = true;
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, focused) && !_split.ListStandsAlone && focused?.DataContext is EntryRow copied && _entries.CopyRowCommand.CanExecute(copied):
                // A held key would copy again and again.
                RowKeys.WaitForRelease(focused);
                _entries.CopyRowCommand.Execute(copied);
                e.Handled = true;
                break;
            case Key.Enter when ReferenceEquals(e.Source, focused) && !_split.ListStandsAlone && focused?.DataContext is EntryRow:
                // The list may leave this row chosen alone, which a held key would then copy.
                RowKeys.WaitForRelease(focused);
                break;
            case Key.Enter or Key.Space when _split.ListStandsAlone && focused?.DataContext is EntryRow row:
                _entries.Selected = row;
                e.Handled = true;
                break;
        }
    }

    // A fold lists the rows again, so the keyboard goes back to the heading once its new row is drawn.
    private void FocusAfterFold(Func<object, bool> heading) =>
        Dispatcher.UIThread.Post(() => FocusRow(_rows.Items.Cast<object>().FirstOrDefault(heading)), DispatcherPriority.Loaded);

    // Left folds only what is open and Right opens only what is folded, as a tree's keys do; Return and Space flip it.
    private static bool Folds(Key key, bool open) => key switch
    {
        Key.Left => open,
        Key.Right => !open,
        _ => true,
    };

    /// <summary>Find asks for the search, so it comes into reach first; the shell focuses it after the next layout.</summary>
    internal void MakeSearchReachable() => _entries?.MakeSearchReachable(_split.ShowsBack);

    private Window? _window;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RevealedValue.HidingAll += MaskEdit;
        _popups = Popup.IsOpenProperty.Changed.AddClassHandler<Popup>(OnPopupChanged);

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _window = window;
            window.Activated += OnWindowActivated;
            window.Deactivated += OnWindowDeactivated;
            window.PropertyChanged += OnWindowPropertyChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DismissEmptyEdit();
        RevealedValue.HidingAll -= MaskEdit;
        _popups?.Dispose();
        _popups = null;

        if (_window is { } window)
        {
            window.Activated -= OnWindowActivated;
            window.Deactivated -= OnWindowDeactivated;
            window.PropertyChanged -= OnWindowPropertyChanged;
            _window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    // Every secret of an item in Edit masks while the window is not in front, minimized or hidden, or a menu is open; the edit stays open.
    private IDisposable? _popups;

    // A menu the app draws itself, such as the macOS menu bar's, says so through RevealedValue.
    private void MaskEdit()
    {
        DismissEmptyEdit();
        MaskShown(EditMasks.Menu);
    }

    // Any menu that opens in this window masks: a button's or a chip's flyout, a context menu, a text box's own menu, a dropdown's list.
    // A suggestion list under an input being typed in is the input's, not a menu, and a tooltip says nothing.
    private void OnPopupChanged(Popup popup, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.NewValue is true && _window is { } window && IsMenu(popup)
            && TopLevel.GetTopLevel((Visual?)popup.PlacementTarget ?? popup) == window)
        {
            MaskEdit();
        }
    }

    private static bool IsMenu(Popup popup) =>
        popup.Child is MenuBase or FlyoutPresenter || popup.TemplatedParent is ComboBox;

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        DismissEmptyEdit();
        MaskShown(EditMasks.Window);
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _detail?.EditSecrets.WindowBack();
        _detail?.SetupSecrets.WindowBack();
        _entries?.NewItem?.Secrets.WindowBack();
    }

    // An item's Edit, the one-time code's setup and New item's review of a paste draw their secrets in the clear, so all hide them for the same reasons.
    private void MaskShown(EditMasks why)
    {
        _detail?.EditSecrets.MaskFor(why);
        _detail?.SetupSecrets.MaskFor(why);
        _entries?.NewItem?.Secrets.MaskFor(why);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if ((change.Property == Window.WindowStateProperty && change.NewValue is WindowState.Minimized)
            || (change.Property == IsVisibleProperty && change.NewValue is false))
        {
            DismissEmptyEdit();
            MaskShown(EditMasks.Window);
        }
    }

    private void OnEditTouched(object? sender, RoutedEventArgs e)
    {
        if (_window is not { IsActive: true } || e.Source is not Visual source)
        {
            return;
        }

        Touch(InItemPane(source) ? _detail?.EditSecrets : InNewItem(source) ? _entries?.NewItem?.Secrets : null, e);
    }

    private void OnSetupTouched(object? sender, RoutedEventArgs e)
    {
        if (_window is { IsActive: true })
        {
            Touch(_detail?.SetupSecrets, e);
        }
    }

    private static void Touch(ShownSecrets? touched, RoutedEventArgs e)
    {
        if (touched is not null && !(touched.IsMasked && e is KeyEventArgs key && SecretEditor.KeepsMask(key)))
        {
            touched.Touched();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_entries is not null)
        {
            _entries.PropertyChanged -= OnEntriesChanged;
            _entries.Rereading -= HoldRows;
            _entries.Reread -= GiveRowsBack;
        }

        _entries = DataContext as EntriesViewModel;
        ForgetGoneRows();

        if (_entries is not null)
        {
            _entries.PropertyChanged += OnEntriesChanged;
            _entries.Rereading += HoldRows;
            _entries.Reread += GiveRowsBack;
        }

        WatchDetail();
    }

    private void WatchDetail()
    {
        DismissEmptyEdit();
        if (_detail is not null)
        {
            _detail.EmptyFieldClicked -= ShowEmptyEdit;
            _detail.FieldRebuilt -= FocusField;
            _detail.EditedFieldAdded -= FocusEditedFieldName;
            _detail.EditedFieldRefused -= FocusEditedFieldName;
            _detail.EditRowAsked -= FocusAskedRow;
            _detail.DatabaseRefused -= FocusDatabase;
            _detail.EditedFieldMoved -= FocusMovedField;
            _detail.EditedFieldAsksType -= OpenTypes;
            _detail.PropertyChanged -= OnDetailChanged;
            _detail.Redrawing -= HoldKeyboard;
        }

        if (!ReferenceEquals(_detail, _entries?.Detail))
        {
            OpenUnder("DeleteFieldPopup", null);
            _held = null;
            _keyboardRow = null;
        }

        _detail = _entries?.Detail;

        if (_detail is not null)
        {
            _detail.EmptyFieldClicked += ShowEmptyEdit;
            _detail.FieldRebuilt += FocusField;
            _detail.EditedFieldAdded += FocusEditedFieldName;
            _detail.EditedFieldRefused += FocusEditedFieldName;
            _detail.EditRowAsked += FocusAskedRow;
            _detail.DatabaseRefused += FocusDatabase;
            _detail.EditedFieldMoved += FocusMovedField;
            _detail.EditedFieldAsksType += OpenTypes;
            _detail.PropertyChanged += OnDetailChanged;
            _detail.Redrawing += HoldKeyboard;
        }
    }

    private void FocusDatabase(Core.DatabaseProblem problem) => Dispatcher.UIThread.Post(() => this.GetVisualDescendants().OfType<DatabaseFormView>().FirstOrDefault(form => form.IsEffectivelyVisible)?.Focus(problem));

    // Below Loaded, so it runs after the handoffs that opening Edit and closing a menu post at Loaded, which take the title.
    private void FocusEditedFieldName(EditedFieldRow added) => FocusInRow(added, "EditedFieldName");

    private void FocusAskedRow()
    {
        if (_detail is { } detail)
        {
            FocusEditFrom(detail, null);
        }
    }

    // The new field's row the keyboard is in, whose lines come and go with it.
    private EditedFieldRow? _keyboardRow;

    private TopLevel? _pressedIn;

    // The lines under a row wait for the button to come up, so nothing moves away from a press before it lands.
    private void OnPressStarted(object? sender, PointerPressedEventArgs e)
    {
        if (_pressedIn is null && TopLevel.GetTopLevel(this) is { } window)
        {
            _pressedIn = window;
            window.AddHandler(PointerReleasedEvent, OnPressEnded, RoutingStrategies.Bubble, handledEventsToo: true);
            window.PointerCaptureLost += OnPressEnded;
        }
    }

    // A press the system takes over, such as for a drag, loses the pointer and never comes up.
    private void OnPressEnded(object? sender, RoutedEventArgs e)
    {
        if (_pressedIn is not { } window)
        {
            return;
        }

        _pressedIn = null;
        _press = null;
        window.RemoveHandler(PointerReleasedEvent, OnPressEnded);
        window.PointerCaptureLost -= OnPressEnded;
        KeyboardMoved(window.FocusManager?.GetFocusedElement());
    }

    // A menu the row opened, or the window behind another, is still the row's.
    private void KeyboardMoved(object? to)
    {
        if (_pressedIn is not null || to is not Visual next || next.FindAncestorOfType<Popup>() is not null
            || next.FindAncestorOfType<FlyoutPresenter>(includeSelf: true) is not null || next.FindAncestorOfType<MenuFlyoutPresenter>(includeSelf: true) is not null)
        {
            return;
        }

        var row = next.GetSelfAndVisualAncestors().OfType<StyledElement>().Select(element => element.DataContext).OfType<EditedFieldRow>().FirstOrDefault();

        if (ReferenceEquals(row, _keyboardRow))
        {
            return;
        }

        _keyboardRow?.Leave();
        _keyboardRow = row;
        row?.Enter();
    }

    private void OpenTypes(EditedFieldRow row) =>
        Dispatcher.UIThread.Post(
            () => this.GetVisualDescendants().OfType<FieldTypeChip>().FirstOrDefault(chip => ReferenceEquals(chip.DataContext, row))?.OpenMenu(),
            DispatcherPriority.Background);

    // The row moved under the keyboard, so the keyboard follows it to its new place, in the box it was in.
    private void FocusMovedField(EditedFieldRow moved) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (this.GetVisualDescendants().OfType<Button>().FirstOrDefault(found => found.Name == "EditedFieldMenu" && ReferenceEquals(found.DataContext, moved)) is { } menu)
                {
                    menu.BringIntoView();
                    BoxMenu.ReturnFrom(menu);
                }
            },
            DispatcherPriority.Background);

    private void FocusInRow(EditedFieldRow row, string control) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (this.GetVisualDescendants().OfType<Control>().FirstOrDefault(found => found.Name == control && ReferenceEquals(found.DataContext, row)) is { } target)
                {
                    target.BringIntoView();
                    target.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Background);

    /// <summary>Focus returns to Copy, the checkbox or the row itself so the Item menu still acts on the rebuilt field.</summary>
    private void FocusField(string field)
    {
        // Another item can have the same field name by the time the new row is drawn.
        ItemField? named = field == "Notes" ? _detail?.NotesField : _detail?.Fields.FirstOrDefault(row => row.Name == field);

        if (named is not { } rebuilt)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                var row = this.GetVisualDescendants().OfType<FieldRow>().FirstOrDefault(row => ReferenceEquals(row.DataContext, rebuilt));
                if (row is null)
                {
                    return;
                }

                if (ActionOf(row)?.Focus(NavigationMethod.Tab) != true)
                {
                    row.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Loaded);
    }

    private void OnEntriesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EntriesViewModel.Detail))
        {
            WatchDetail();
        }

        if (e.PropertyName == nameof(EntriesViewModel.Search))
        {
            FadeInResults();
        }

        if (e.PropertyName == nameof(EntriesViewModel.IsAdding))
        {
            DismissEmptyEdit();
        }

        // A new list of rows clears the ListBox's selection, and its binding re-reads the choice inside that change, where the value is lost and then counts as already published.
        if (e.PropertyName == nameof(EntriesViewModel.Selected) && !ReferenceEquals(_rows.SelectedItem, _entries?.ListSelection))
        {
            _rows.SelectedItem = _entries?.ListSelection;
        }

        // A list drawn again, by a fold or another grouping, clears the selection too while the choice itself stays; once the rows are in, it is chosen again.
        if (e.PropertyName == nameof(EntriesViewModel.ListedRows))
        {
            ForgetGoneRows();

            Dispatcher.UIThread.Post(
                () =>
                {
                    if (_entries?.ListSelection is { } chosen && !ReferenceEquals(_rows.SelectedItem, chosen) && _rows.Items.Contains(chosen))
                    {
                        _rows.SelectedItem = chosen;
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    private (HeldKeyboard? Keyboard, object? Row, IReadOnlyList<EntryRow> Chosen) _heldRows = (null, null, []);

    private void HoldRows()
    {
        var held = HeldKeyboard.In(_rows);
        _heldRows = (held, held?.Control.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext, _entries is { HasSeveralChosen: true } several ? several.Chosen : []);
    }

    /// <summary>
    /// A change from elsewhere drew the list again: several chosen rows are chosen again at once, but for those the vault no longer lists, and the
    /// keyboard goes back to its row once that is drawn, unless something else took it or the person has chosen another row by then.
    /// </summary>
    private void GiveRowsBack()
    {
        var (keyboard, row, chosen) = _heldRows;
        _heldRows = (null, null, []);

        // The open item first, so it stays the one the pane shows.
        if (_entries?.ListSelection is EntryRow open && !ReferenceEquals(_rows.SelectedItem, open))
        {
            _rows.SelectedItem = open;
        }

        if (chosen.Count > 0)
        {
            var kept = chosen.Select(item => (item.Uuid, item.Vault)).ToHashSet();

            using (_rows.Selection.BatchUpdate())
            {
                for (var index = 0; index < _rows.ItemCount; index++)
                {
                    if (_rows.Items[index] is EntryRow item && kept.Contains((item.Uuid, item.Vault)))
                    {
                        _rows.Selection.Select(index);
                    }
                }
            }
        }

        if (keyboard is null || row is null)
        {
            return;
        }

        var left = ChosenNow();
        Dispatcher.UIThread.Post(
            () =>
            {
                var at = _rows.Items.IndexOf(_rows.Items.FirstOrDefault(listed => (listed, row) switch
                {
                    (EntryRow item, EntryRow was) => item.IsSameItem(was),
                    (ListSection heading, ListSection was) => heading.Key == was.Key,
                    _ => false,
                }));

                if (at >= 0 && ChosenNow().SetEquals(left))
                {
                    keyboard.GiveTo(_rows.ContainerFromIndex(at) ?? _rows);
                }
            },
            DispatcherPriority.Background);

        HashSet<(string, object?)> ChosenNow() => [.. _rows.Selection.SelectedItems.OfType<EntryRow>().Select(item => (item.Uuid, (object?)item.Vault))];
    }

    /// <summary>A search's results come in over 120 ms, as DESIGN's motion has them; a fade, which reduced motion keeps.</summary>
    private void FadeInResults()
    {
        _rows.Transitions = null;
        _rows.Opacity = 0;
        _rows.Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new Avalonia.Animation.Easings.SplineEasing(0, 0, 0, 1) }];
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _rows.Opacity = 1, Avalonia.Threading.DispatcherPriority.Render);
    }

    private void OnDetailChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EntryDetailViewModel.IsEditing) or nameof(EntryDetailViewModel.IsSaving) or nameof(EntryDetailViewModel.Fields))
        {
            DismissEmptyEdit();
        }

        if (e.PropertyName == nameof(EntryDetailViewModel.IsEditing) && _detail is { IsEditing: true })
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            FocusEditFrom(_detail, focused?.GetSelfAndVisualAncestors().OfType<FieldRow>().FirstOrDefault());
        }

        if (e.PropertyName == nameof(EntryDetailViewModel.IsEditing) && _detail is { IsEditing: false })
        {
            ForgetTyping();
        }

        if (e.PropertyName is nameof(EntryDetailViewModel.IsSaving) or nameof(EntryDetailViewModel.Fields) && _detail is { IsSaving: false } && _held is not null)
        {
            Dispatcher.UIThread.Post(() => _turn.Take(ReturnKeyboard), DispatcherPriority.Loaded);
        }

        if (e.PropertyName == nameof(EntryDetailViewModel.TypePopover))
        {
            if (_detail?.TypePopover is { Anchor: { } anchor })
            {
                _typedField = (anchor as EntryFieldRow)?.Name;
            }

            OpenUnder("TypePopup", _detail?.TypePopover?.Anchor);
        }

        if (e.PropertyName == nameof(EntryDetailViewModel.RemovingField))
        {
            OpenUnder("DeleteFieldPopup", _detail?.RemovingField, gap: (double)this.FindResource("KpDeleteAskGap")!);
        }

        if (e.PropertyName == nameof(EntryDetailViewModel.IsDeletingField))
        {
            WaitForDeletion();
        }
    }

    // The pane's boxes stay for the next edit, and one already empty when its text is cleared would keep what Undo brings back.
    private void ForgetTyping()
    {
        foreach (var box in this.FindControl<ContentControl>("EntryPane")!.GetVisualDescendants().OfType<TextBox>().Where(box => box.IsUndoEnabled))
        {
            box.IsUndoEnabled = false;
            box.IsUndoEnabled = true;
        }
    }

    private void OnLooseningOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: { } question })
        {
            _heldBeforeLoosening = HeldKeyboard.In(this.FindControl<ContentControl>("EntryPane")!);
            var how = _heldBeforeLoosening is { IsShown: false } ? NavigationMethod.Pointer : NavigationMethod.Tab;
            _looseningTurn.Take(() => question.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "CancelLoosening")?.Focus(how));
        }
    }

    // At once, so the save that confirming starts holds the keyboard for the field in its turn.
    private void OnLooseningClosed(object? sender, EventArgs e)
    {
        var held = _heldBeforeLoosening;
        _heldBeforeLoosening = null;
        _looseningTurn.Take(() => ReturnFromLoosening(held));
    }

    private void ReturnFromLoosening(HeldKeyboard? held)
    {
        if (_detail is null || held?.GiveTo(held.Control) == true)
        {
            return;
        }

        if (DrawnFields().Find(row => ((EntryFieldRow)row.DataContext!).Name == _typedField) is { } row && ActionOf(row)?.Focus(NavigationMethod.Tab) != true)
        {
            row.Focus(NavigationMethod.Tab);
        }
    }

    /// <summary>Opens one of the pane's popups <paramref name="gap"/> under a field's row, or over it where there is no room, or closes it when there is no field.</summary>
    private void OpenUnder(string name, object? field, double gap = 0)
    {
        // The popup sits in the pane's template, a name scope of its own.
        if (this.GetVisualDescendants().OfType<Popup>().FirstOrDefault(found => found.Name == name) is not { } popup)
        {
            return;
        }

        if (field is not null)
        {
            popup.PlacementTarget = RowOf(field) ?? popup.PlacementTarget;

            if (gap > 0)
            {
                Popover.KeepAway(popup, gap);
            }
        }

        popup.IsOpen = field is not null;
    }

    // Over the window, outside this view's own tree.
    private SheetBox TotpSetup => this.FindControl<SheetBox>("TotpSetupBox")!;

    private FieldRow? RowOf(object field) =>
        this.GetVisualDescendants().OfType<FieldRow>().FirstOrDefault(row => ReferenceEquals(row.DataContext, field));

    private void HoldKeyboard()
    {
        if (_held is not null || HeldKeyboard.In(this.FindControl<ContentControl>("EntryPane")!) is not { } keyboard)
        {
            return;
        }

        var field = keyboard.Control.GetSelfAndVisualAncestors().OfType<FieldRow>().Select(row => row.DataContext).OfType<EntryFieldRow>().FirstOrDefault()?.Name;
        _held = (keyboard, DrawnFields().FindIndex(row => ((EntryFieldRow)row.DataContext!).Name == field), field);
    }

    /// <summary>Gives the keyboard back to the control that had it, else to its field drawn again, else to the field now in that place, else to Edit.</summary>
    private void ReturnKeyboard()
    {
        // A question still open keeps the keyboard until it closes.
        if (_held is not { } held || _question is not null)
        {
            return;
        }

        _held = null;

        if (held.Keyboard.GiveTo(held.Keyboard.Control))
        {
            return;
        }

        var fields = DrawnFields();
        var row = fields.Find(row => ((EntryFieldRow)row.DataContext!).Name == held.Field)
            ?? (held.Row >= 0 && fields.Count > 0 ? fields[Math.Min(held.Row, fields.Count - 1)] : null);

        if (row is null || !(held.Keyboard.GiveTo(ActionOf(row)) || held.Keyboard.GiveTo(row)))
        {
            held.Keyboard.GiveTo(this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "EditItem"));
        }
    }

    private List<FieldRow> DrawnFields() =>
        [.. this.GetVisualDescendants().OfType<FieldRow>().Where(row => row is { DataContext: EntryFieldRow, IsEffectivelyVisible: true })];

    // Copy, or the checkbox a field of that type has in its place.
    private static Control? ActionOf(FieldRow row) =>
        row.GetVisualDescendants().OfType<CopyableValue>().FirstOrDefault()?.CopyButton
            ?? (Control?)row.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault();

    /// <summary>Type lies over the rows, so its first control takes the keyboard.</summary>
    private void OnTypePopoverOpened(object? sender, EventArgs e)
    {
        if (sender is not Popup { Child: { } card } popup)
        {
            return;
        }

        // Now, while the menu it was chosen from still has the keyboard, since how the row was chosen isn't known once it has faded.
        _heldBeforeType = HeldKeyboard.In(this.FindControl<ContentControl>("EntryPane")!);
        RowKeys.WaitForHeld(card);
        Dispatcher.UIThread.Post(
            () =>
            {
                if (popup.IsOpen)
                {
                    var how = _heldBeforeType is { IsShown: false } ? NavigationMethod.Pointer : NavigationMethod.Tab;
                    _typeTurn.Take(() => (StopsIn(card).FirstOrDefault(stop => stop.IsEffectivelyEnabled) ?? card).Focus(how));
                }
            },
            DispatcherPriority.Input);
    }

    /// <summary>
    /// A control of the open card that turns off, as Starts hidden does once the vault's file can't be written, hands the keyboard to the next one that is on, or to the card when none is.
    /// Avalonia would leave it on the row behind the card.
    /// </summary>
    private void OnTypePopoverFocusLost(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not Border card || e.Source is not InputElement { IsEffectivelyEnabled: false } off)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (card is { Parent: Popup { IsOpen: true }, IsKeyboardFocusWithin: false })
                {
                    var stops = StopsIn(card);
                    _typeTurn.Take(() => (stops.SkipWhile(stop => stop != off).Concat(stops).FirstOrDefault(stop => stop.IsEffectivelyEnabled) ?? card).Focus(NavigationMethod.Tab));
                }
            },
            DispatcherPriority.Input);
    }

    private static List<InputElement> StopsIn(Control card) =>
        [.. card.GetVisualDescendants().OfType<InputElement>().Where(control => control is { Focusable: true, IsTabStop: true, IsEffectivelyVisible: true })];

    /// <summary>
    /// The field has the keyboard again, with its ring when a key opened the card. A click outside leaves no ring, and closes Type in the pane too,
    /// so it opens again from the field's menu.
    /// </summary>
    private void OnTypePopoverClosed(object? sender, EventArgs e)
    {
        var held = _heldBeforeType;
        _heldBeforeType = null;
        var clickedAway = (sender as Popup)?.DataContext is EntryDetailViewModel { TypePopover: { } open } ? open : null;

        if (held is not null)
        {
            _typeTurn.Take(() => (held with { IsShown = held.IsShown && clickedAway is null }).GiveTo(held.Control));
        }

        clickedAway?.CloseCommand.Execute(null);
    }

    // The Move popover opens with its query holding the keyboard, shown by its edit line; no Tab brought it there, so it takes no ring.
    private void OnMovePopoverOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: Control drawn } popup)
        {
            Popover.KeepAway(popup, Token.Of<double>("KpMenuGap"));
            Dispatcher.UIThread.Post(() => drawn.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Name == "MoveQuery")?.Focus(NavigationMethod.Unspecified), DispatcherPriority.Loaded);
        }
    }
}
