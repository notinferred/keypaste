using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class ShellView : UserControl
{
    /// <summary>The name of the title bar's search field, which Copy reads as outside a field while it has nothing selected.</summary>
    internal const string SearchName = "TitleSearch";

    private static void OnToastPointerEntered(object? sender, PointerEventArgs e) => ((sender as Control)?.DataContext as Toast)?.Hold();

    private static void OnToastPointerExited(object? sender, PointerEventArgs e) => ((sender as Control)?.DataContext as Toast)?.Release();

    private ShellViewModel? _shell;
    private Control? _focusBeforeImport;
    private Control? _focusBeforeDiscardPrompt;
    private Control? _focusBeforeHandedPrompt;

    // Kept past the moment a control leaves the screen and takes the focus with it.
    private Visual? _lastFocused;
    private Control? _focusBeforeFolderDialog;
    private TopLevel? _root;

    public ShellView()
    {
        AvaloniaXamlLoader.Load(this);
        Cue = this.FindControl<DropCue>(nameof(Cue))!;

        var nav = this.FindControl<ListBox>("Nav")!;
        nav.ContainerPrepared += OnSidebarRowPrepared;
        nav.AddHandler(KeyDownEvent, OnSidebarKeyDown, RoutingStrategies.Tunnel);
        var rail = this.FindControl<ListBox>("RailNav")!;
        rail.AddHandler(TappedEvent, OnRailPlaceTapped);
        nav.AddHandler(PointerPressedEvent, OnHeadingPressed, RoutingStrategies.Tunnel);
        this.FindControl<StackPanel>("TitleEnd")!.SizeChanged += (_, _) => CentreSearch();
        CentreSearch();
        this.FindControl<StackPanel>("Notices")!.SizeChanged += (_, _) => PlaceNotices();
        this.FindControl<StackPanel>("ToastStack")!.SizeChanged += (_, _) => PlaceNotices();
        this.FindControl<Grid>("ContentColumn")!.SizeChanged += (_, _) => PlaceNotices();
        var saveSearch = (PopupFlyoutBase)this.FindControl<Button>("SaveSearch")!.Flyout!;
        saveSearch.Opening += (_, _) => _shell?.BeginSaveSearch();
        this.FindControl<Button>("CancelSaveSearch")!.Click += (_, _) => saveSearch.Hide();
        this.FindControl<Button>("ConfirmSaveSearch")!.Click += (_, _) => saveSearch.Hide();
        this.FindControl<TextBox>("SaveSearchName")!.AddHandler(
            KeyDownEvent,
            (_, e) =>
            {
                if (e.Key == Key.Enter && _shell is { } shell)
                {
                    e.Handled = true;
                    shell.SaveSearchCommand.Execute(null);
                    saveSearch.Hide();
                }
            },
            RoutingStrategies.Tunnel);

        AddHandler(GotFocusEvent, (_, e) => _lastFocused = e.Source as Visual);
        AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Bubble);
        AddHandler(FormKeys.DiscardAskedEvent, OnDiscardAsked);
        AddHandler(PointerReleasedEvent, OnControlClick, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnShiftF10, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnShiftF10, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnPressOutsideSidebar, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnPressOutsideSearch, RoutingStrategies.Tunnel, handledEventsToo: true);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    // On the window rather than here, ahead of the handlers the dialogs under the question put there, so Escape answers it first.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _root = TopLevel.GetTopLevel(this);
        _root?.AddHandler(KeyDownEvent, OnDiscardPromptEscape, RoutingStrategies.Tunnel);
        InterfaceZoom.Changed += PlaceSidebar;
        PlaceSidebar();
        Commands?.SidebarChanged();
        NameTheWindow();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        CentreSearch();

        if (_shell is not null)
        {
            _width = e.NewSize.Width;
            _shell.IsNarrow = _width < WindowChrome.NarrowBelow;
            JudgeContentTight();
        }
    }

    // The width the window was last measured at, which the sidebar's changes judge the content's room from.
    private double _width;

    /// <summary>Tells the shell whether the content is under <see cref="WindowChrome.ContentTightBelow"/> wide, where the log drops a column, whatever takes the rest of the window.</summary>
    private void JudgeContentTight()
    {
        if (_shell is not null)
        {
            _shell.ContentIsTight =
                _width - WindowChrome.RailWidth - (_shell.ShowsSidebar && !_shell.SidebarOverlays ? WindowChrome.SidebarWidth : 0) < WindowChrome.ContentTightBelow;
        }
    }

    // Held so the title can go back once this has left the window, when the window can no longer be asked for.
    private Window? _named;

    private void NameTheWindow()
    {
        _named = TopLevel.GetTopLevel(this) as Window;

        if (_named is { } window)
        {
            window.Title = _shell?.WindowTitle ?? ShellViewModel.BareWindowTitle;
        }
    }

    /// <summary>The sidebar sits beside the content on Items, or over it in a narrow window, and its column closes while it is away; the title bar keeps room for the traffic lights or the menu button.</summary>
    private void PlaceSidebar()
    {
        var beside = _shell is { ShowsSidebar: true, SidebarOverlays: false };
        var title = this.FindControl<Grid>("TitleColumns")!;
        title.Margin = WindowChrome.CaptionInset(InterfaceZoom.Factor);
        title.ColumnDefinitions[0].Width = new GridLength(WindowChrome.LeadingInset(InterfaceZoom.Factor));
        CentreSearch();
        this.FindControl<Grid>("PlaceColumns")!.ColumnDefinitions[0].Width = new GridLength(beside ? WindowChrome.SidebarWidth : 0);
        Grid.SetColumnSpan(this.FindControl<Border>("Sidebar")!, _shell is { SidebarOverlays: true } ? 2 : 1);
    }

    /// <summary>Draws the rail and the sidebar translucent while the window shows the system's vibrancy through them.</summary>
    internal void ShowVibrancy(bool vibrant)
    {
        this.FindControl<Border>("Rail")!.Classes.Set("vibrant", vibrant);
        this.FindControl<Border>("Sidebar")!.Classes.Set("vibrant", vibrant);
    }

    /// <summary>A sidebar opened over the content takes the keyboard. What goes with the keyboard on it hands it on rather than to nothing, unless a press has already moved it.</summary>
    private void OnSidebarShownChanged() =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_shell is { SidebarOverlays: true })
                {
                    FocusChosenRow();
                }
                else if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true })
                {
                    HandOnTheKeyboard();
                }
            },
            DispatcherPriority.Loaded);

    private void HandOnTheKeyboard()
    {
        // What holds the keyboard still shows, so nothing was lost; handing on again would focus it twice.
        if (_lastFocused is Control { IsFocused: true, IsEffectivelyVisible: true })
        {
            return;
        }

        if (_lastFocused?.GetSelfAndVisualAncestors().Any(visual => visual == this.FindControl<Border>("Sidebar")) != true)
        {
            return;
        }

        if (_shell is { ShowsSidebar: true })
        {
            FocusChosenRow();
        }
        else
        {
            FocusRail();
        }
    }

    // The sidebar has no button of its own, so the keyboard goes to the rail's chosen place, the way back to it.
    private void FocusRail()
    {
        var rail = this.FindControl<ListBox>("RailNav")!;
        GiveFocus(rail.ContainerFromItem(rail.SelectedItem ?? rail.Items[0]!) ?? rail, NavigationMethod.Tab);
    }

    // Focusing a control that already holds focus adds its focus adorner a second time and throws.
    private static void GiveFocus(Control? control, NavigationMethod method)
    {
        if (control is { IsFocused: false })
        {
            control.Focus(method);
        }
    }

    /// <summary>A press outside a sidebar lying over the content closes it, and still does what it presses.</summary>
    private void OnPressOutsideSidebar(object? sender, PointerPressedEventArgs e)
    {
        if (_shell is { SidebarOverlays: true } shell && e.Source is Visual source
            && !source.GetSelfAndVisualAncestors().Contains(this.FindControl<Border>("Sidebar")))
        {
            shell.CloseSidebarOverlay();
        }
    }

    /// <summary>A press outside the search, on a surface that takes no focus such as the list's or the pane's ground, still ends the search's hold on the keyboard (DESIGN, Interaction 21).</summary>
    private void OnPressOutsideSearch(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source)
        {
            this.FindControl<SearchBarView>("SearchBar")!.LetGoUnlessOwn(source);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        InterfaceZoom.Changed -= PlaceSidebar;
        _root?.RemoveHandler(KeyDownEvent, OnDiscardPromptEscape);
        _root = null;

        if (_named is { } window)
        {
            window.Title = ShellViewModel.BareWindowTitle;
            _named = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>The menus a row's context menu comes from; the running app's, or a test's.</summary>
    internal IShellMenus? Commands { get; init; }

    /// <summary>The account's heading names the vaults under it, and Smart groups' the groups under it, and neither can be chosen; a project's row is a denser row.</summary>
    private static void OnSidebarRowPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        var heading = e.Container.DataContext is AccountRow or SmartGroupsHeading;
        e.Container.Focusable = !heading;
        e.Container.Classes.Set("heading", heading);
        e.Container.Classes.Set("vault", e.Container.DataContext is VaultRow);
        e.Container.Classes.Set("group", e.Container.DataContext is ProjectRow);
    }

    /// <summary>The list does not hear a press on its selected row, but the rail's Items still lists every item of the vault in view from a place or a project.</summary>
    private void OnRailPlaceTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && _shell is { ShowsItemsPlace: true } shell
            && source.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is NavItem { Destination.Kind: Navigation.DestinationKind.Entries })
        {
            shell.ShowEveryItem();
        }
    }

    /// <summary>
    /// Right unfolds the chosen vault and Left folds it. Folding replaces the
    /// rows, so the keyboard is handed back to the chosen one, or the next key would go nowhere.
    /// </summary>
    private void OnSidebarKeyDown(object? sender, KeyEventArgs e)
    {
        if (_shell is null || sender is not ListBox nav)
        {
            return;
        }

        if (e.Key is not (Key.Left or Key.Right) || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        var selected = _shell.SelectedSidebarRow;

        if (selected is VaultRow { IsExpandable: true })
        {
            _shell.Fold(selected, open: e.Key == (FlowDirection == FlowDirection.RightToLeft ? Key.Left : Key.Right));
            e.Handled = true;
            Dispatcher.UIThread.Post(FocusChosenRow, DispatcherPriority.Loaded);
        }
    }

    /// <summary>A heading cannot be chosen, so a press on it selects nothing.</summary>
    private static void OnHeadingPressed(object? sender, PointerPressedEventArgs e)
    {
        // The + beside Smart groups is pressed as any button is.
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is { DataContext: AccountRow or SmartGroupsHeading }
            && (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Button>().Any() != true)
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// A row's context menu, from a right-click, the menu key or Shift+F10, which Avalonia raises as one request,
    /// and from a Control-click on macOS: the row's commands from the menus, at the pointer or at the row.
    /// </summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Commands is not { } menus || e.Source is not Visual source
            || source.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(control => menus.HasContextMenu(control.DataContext)) is not { } anchor)
        {
            return;
        }

        var row = anchor.DataContext!;

        if (menus.ContextMenu(row) is not { } entries)
        {
            return;
        }

        e.Handled = true;

        // A menu lies over the pane, and a value shown beneath it would stay out of the person's reach to hide.
        RevealedValue.HideShown();

        // Choosing a sidebar row can rebuild the sidebar, taking the row's container with it.
        if (TopLevel.GetTopLevel(anchor) is null)
        {
            anchor = this.FindControl<ListBox>("Nav")!.ContainerFromItem(row) ?? (Control)this;
        }

        var menu = AppMenu.Context(entries);

        // Attached, not set as the row's ContextFlyout, which would open itself at the next request.
        FlyoutBase.SetAttachedFlyout(anchor, menu);
        menu.ShowAt(anchor, showAtPointer: e.TryGetPosition(anchor, out _));
    }

    /// <summary>Escape on a form holding a draft asks first whether to discard it, as the shell asks for every draft.</summary>
    private void OnDiscardAsked(object? sender, DiscardAskedEventArgs e)
    {
        if (DataContext is ShellViewModel shell)
        {
            shell.AskDiscard(e.Draft, e.Discard);
            e.Handled = true;
        }
    }

    /// <summary>macOS opens a context menu on a Control-click as on a right-click.</summary>
    private void OnControlClick(object? sender, PointerReleasedEventArgs e)
    {
        if (Commands is { Mac: true } && e.InitialPressMouseButton == MouseButton.Left && e.KeyModifiers == KeyModifiers.Control
            && e.Source is Interactive source)
        {
            source.RaiseEvent(new ContextRequestedEventArgs(e));
            e.Handled = true;
        }
    }

    /// <summary>Shift+F10 asks for the focused row's context menu as the menu key does, which not every platform's Avalonia does.</summary>
    private void OnShiftF10(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F10 || e.KeyModifiers != KeyModifiers.Shift)
        {
            return;
        }

        // The key's release is taken too, so a platform that does raise the request raises it once.
        if (e.RoutedEvent == KeyDownEvent && e.Source is Interactive source)
        {
            source.RaiseEvent(new ContextRequestedEventArgs());
        }

        e.Handled = true;
    }

    /// <summary>Gives the keyboard to the sidebar's chosen row.</summary>
    private void FocusChosenRow()
    {
        var chosen = _shell?.SelectedSidebarRow is { } row ? this.FindControl<ListBox>("Nav")!.ContainerFromItem(row) : null;
        GiveFocus(chosen, NavigationMethod.Directional);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_shell is not null)
        {
            _shell.SearchFocusRequested -= OnSearchFocusRequested;
            _shell.PropertyChanged -= OnShellChanged;
            _shell.VaultMoved -= RevealedValue.HideShown;
        }

        _shell = DataContext as ShellViewModel;

        if (_shell is not null)
        {
            _shell.VaultMoved += RevealedValue.HideShown;
            _shell.SearchFocusRequested += OnSearchFocusRequested;
            _shell.PropertyChanged += OnShellChanged;
            _width = Bounds.Width;
            _shell.IsNarrow = _width > 0 && _width < WindowChrome.NarrowBelow;
            JudgeContentTight();
        }

        PlaceSidebar();
    }

    /// <summary>The import dialog hands the keyboard back to what had it, or to Items' "+", when it closes.</summary>
    private void OnDiscardPromptEscape(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _shell is { HasDiscardPrompt: true } shell)
        {
            shell.KeepDraftCommand.Press();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _shell is { HasHandedPrompt: true } asked)
        {
            asked.KeepVaultCommand.Press();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _shell is { SidebarOverlays: true } overlaid)
        {
            overlaid.CloseSidebarOverlay();
            e.Handled = true;
        }
    }

    private void OnDiscardPromptChanged(bool asking)
    {
        if (asking)
        {
            _focusBeforeDiscardPrompt = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (asking)
                {
                    this.FindControl<Button>("KeepDraft")?.Focus();
                }
                else
                {
                    // The lists keep the row they wrote, and a binding does not republish a value its source never took.
                    this.FindControl<ListBox>("Nav")!.SelectedItem = _shell?.SelectedSidebarRow;
                    this.FindControl<ListBox>("RailNav")!.SelectedItem = _shell?.SelectedRailPlace;

                    if (_focusBeforeDiscardPrompt is { IsEffectivelyVisible: true } before)
                    {
                        before.Focus();
                    }
                }
            },
            DispatcherPriority.Loaded);
    }

    /// <summary>A folder's dialog or the smart group editor takes the keyboard to its first field, or to Cancel when it asks before deleting, and gives it back as it closes.</summary>
    private void OnFolderDialogChanged(bool open)
    {
        if (open)
        {
            _focusBeforeFolderDialog ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (open)
                {
                    var first = _shell?.FolderPrompt is { AsksName: false } ? this.FindControl<Control>("CancelFolder")
                        : _shell?.HasFolderPrompt == true ? this.FindControl<Control>("FolderName")
                        : this.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == "SmartGroupName" && control.IsEffectivelyVisible);
                    first?.Focus(NavigationMethod.Tab);
                    return;
                }

                this.FindControl<ListBox>("Nav")!.SelectedItem = _shell?.SelectedSidebarRow;

                if (_focusBeforeFolderDialog is { IsEffectivelyVisible: true } before && TopLevel.GetTopLevel(before) is not null)
                {
                    before.Focus();
                }

                _focusBeforeFolderDialog = null;
            },
            DispatcherPriority.Loaded);
    }

    private void OnHandedPromptChanged(bool asking)
    {
        if (asking)
        {
            _focusBeforeHandedPrompt = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
            Dispatcher.UIThread.Post(() => this.FindControl<Button>("KeepVault")?.Focus(), DispatcherPriority.Loaded);
        }
        else if (_focusBeforeHandedPrompt is { IsEffectivelyVisible: true } before)
        {
            // At once rather than posted, so the discard question Lock and open can lead to returns focus here too.
            before.Focus();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.WindowTitle))
        {
            NameTheWindow();
        }

        if (e.PropertyName is nameof(ShellViewModel.ShowsSidebar) or nameof(ShellViewModel.SidebarOverlays))
        {
            PlaceSidebar();
            Commands?.SidebarChanged();
            OnSidebarShownChanged();
            JudgeContentTight();
        }

        if (e.PropertyName == nameof(ShellViewModel.SidebarRows))
        {
            // The list puts back the row it had once its rows are replaced, after the shell has named another, such as the project Environments opened.
            Dispatcher.UIThread.Post(
                () => this.FindControl<ListBox>("Nav")!.SelectedItem = _shell?.SelectedSidebarRow,
                DispatcherPriority.Loaded);
        }

        if (e.PropertyName == nameof(ShellViewModel.HasDiscardPrompt) && _shell is not null)
        {
            OnDiscardPromptChanged(_shell.HasDiscardPrompt);
        }

        if (e.PropertyName == nameof(ShellViewModel.HasHandedPrompt) && _shell is not null)
        {
            OnHandedPromptChanged(_shell.HasHandedPrompt);
        }

        if (e.PropertyName is nameof(ShellViewModel.HasFolderPrompt) or nameof(ShellViewModel.HasSmartGroupEditor) && _shell is not null)
        {
            OnFolderDialogChanged(_shell.HasFolderPrompt || _shell.HasSmartGroupEditor);
        }

        if (e.PropertyName != nameof(ShellViewModel.HasImport) || _shell is null)
        {
            return;
        }

        if (_shell.HasImport)
        {
            // Read now: the dialog moves focus into itself on a later dispatcher pass.
            _focusBeforeImport = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                var back = _focusBeforeImport is { IsEffectivelyVisible: true } before && TopLevel.GetTopLevel(before) is not null
                    ? before
                    : this.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name is "NewItemButton" or "Nav" or "RailNav" && control.IsEffectivelyVisible);
                _focusBeforeImport = null;
                back?.Focus();
            },
            DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Centres the search on the window rather than on the room left beside the traffic lights or menu button: each side keeps the wider
    /// of the leading column with the caption buttons' room outside the title bar's grid and the title's end, so the bar's middle is the
    /// window's on every platform; a window too narrow for that gives the bar the room between them.
    /// </summary>
    /// <summary>
    /// Centres the notices and toasts over the content beside the sidebar, the toasts just above the notices, and gives them the content's
    /// foot while any shows, so nothing a person reads or presses lies under one.
    /// </summary>
    /// <remarks>The content's top never moves: a notice or toast takes room only from its foot, so nothing in view is pushed down (F.130).</remarks>
    private void PlaceNotices()
    {
        const double gap = 8;
        var notices = this.FindControl<StackPanel>("Notices")!;
        var toasts = this.FindControl<StackPanel>("ToastStack")!;
        var foot = WindowChrome.NoticeMargin;
        var left = this.FindControl<Grid>("ContentColumn")!.TranslatePoint(default, this)?.X ?? 0;
        var underToasts = foot.Bottom + (notices.Bounds.Height > 0 ? notices.Bounds.Height + gap : 0);
        var taken = toasts.Bounds.Height > 0 ? underToasts + toasts.Bounds.Height : notices.Bounds.Height > 0 ? underToasts - gap : 0;

        notices.Margin = new Thickness(left + foot.Left, foot.Top, foot.Right, foot.Bottom);
        toasts.Margin = new Thickness(left + foot.Left, foot.Top, foot.Right, underToasts);
        this.FindControl<Border>("ContentArea")!.Margin = new Thickness(0, 0, 0, taken);
    }

    private void CentreSearch()
    {
        var title = this.FindControl<Grid>("TitleColumns")!;
        var end = this.FindControl<StackPanel>("TitleEnd")!;
        var leading = title.Margin.Left + title.ColumnDefinitions[0].Width.Value + 8;
        var trailing = title.Margin.Right + end.Bounds.Width + end.Margin.Right + 12 + 8;
        var side = Math.Max(leading, trailing);

        // Too narrow to centre at a useful width, the bar takes all the room between the leading column and the title's end instead.
        var (left, right) = Bounds.Width - (2 * side) >= SearchBarView.LeastCentredWidth ? (side, side) : (leading, trailing);
        this.FindControl<SearchBarView>("SearchBar")!.Margin = new Thickness(left - title.Margin.Left, 0, right - title.Margin.Right, 0);
    }

    /// <summary>Find from another place has only just asked for Items, so the list is there to show what it finds once it has been drawn.</summary>
    private void OnSearchFocusRequested(object? sender, EventArgs e)
    {
        this.GetVisualDescendants().OfType<EntriesView>().FirstOrDefault()?.MakeSearchReachable();

        Dispatcher.UIThread.Post(
            () =>
            {
                if (this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.Name == SearchName && box.IsEffectivelyVisible) is { } search)
                {
                    search.Focus(NavigationMethod.Unspecified);
                    search.SelectAll();
                }
            },
            DispatcherPriority.Loaded);
    }
}
