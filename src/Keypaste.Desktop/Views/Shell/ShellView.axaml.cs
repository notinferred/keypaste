using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Search;

namespace Keypaste.Desktop.Views.Shell;

internal sealed partial class ShellView : UserControl
{
    /// <summary>The name of the title bar's search field, which Copy reads as outside a field while it has nothing selected.</summary>
    internal const string SearchName = "TitleSearch";

    private static void ReportsScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer reports)
        {
            reports.Classes.Set("overflow", reports.Extent.Height > reports.Viewport.Height);
            if (e.ExtentDelta.Y > 0)
            {
                reports.ScrollToEnd();
            }
        }
    }

    private static void HoldToast(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as Toast)?.Hold();

    private static void ReleaseToast(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { IsPointerOver: false, IsKeyboardFocusWithin: false, DataContext: Toast toast })
        {
            toast.Release();
        }
    }

    private ShellViewModel? _shell;
    private Control? _focusBeforeImport;
    private readonly KeyboardTurn _turn;
    private HeldKeyboard? _heldBeforeDiscardPrompt;
    private Control? _focusBeforeHandedPrompt;

    // Kept past the moment a control leaves the screen and takes the focus with it.
    private Visual? _lastFocused;
    private HeldKeyboard? _heldBeforeFolderDialog;
    private (HeldKeyboard Keyboard, object? Row)? _heldInSidebar;
    private TopLevel? _root;

    public ShellView()
    {
        AvaloniaXamlLoader.Load(this);
        _turn = new KeyboardTurn(this);
        Cue = this.FindControl<DropCue>(nameof(Cue))!;

        var nav = this.FindControl<ListBox>("Nav")!;
        nav.AddHandler(PointerPressedEvent, OnNavPressed, RoutingStrategies.Tunnel);
        var rail = this.FindControl<ListBox>("RailNav")!;
        nav.ContainerPrepared += OnPlaceRowPrepared;
        rail.ContainerPrepared += OnPlaceRowPrepared;
        rail.ContainerPrepared += OnRailRowPrepared;
        nav.ContainerPrepared += (_, e) => e.Container.Classes.Set("editing", e.Container.DataContext is ProjectRow { IsRenaming: true });
        rail.AddHandler(PointerPressedEvent, OnRailFoldersPressed, RoutingStrategies.Tunnel);
        rail.AddHandler(TappedEvent, OnPlaceTapped);
        nav.AddHandler(TappedEvent, OnPlaceTapped);
        var actions = this.FindControl<StackPanel>("TitleActions")!;
        Grid.SetColumn(actions, WindowChrome.ActionsAtStart ? 0 : 3);
        actions.SizeChanged += (_, _) => CentreSearch();
        this.FindControl<StackPanel>("TitleEnd")!.SizeChanged += (_, _) => CentreSearch();
        CentreSearch();
        this.FindControl<StackPanel>("Notices")!.SizeChanged += (_, _) => PlaceNotices();
        this.FindControl<StackPanel>("ToastStack")!.SizeChanged += (_, _) => PlaceNotices();
        this.FindControl<ToastBox>("ClipboardToast")!.SizeChanged += (_, _) => PlaceNotices();
        this.FindControl<ItemsControl>("LostChange")!.SizeChanged += (_, _) => PlaceNotices();
        this.FindControl<Grid>("ContentColumn")!.SizeChanged += (_, _) => PlaceNotices();
        this.FindControl<StackPanel>("FootStrips")!.SizeChanged += (_, _) => PlaceNotices();
        // A sheet that opens or closes can keep its size, so no size change would tell.
        LayoutUpdated += (_, _) => PlaceToasts();

        AddHandler(GotFocusEvent, (_, e) => _lastFocused = e.Source as Visual);
        AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Bubble);
        AddHandler(FormKeys.DiscardAskedEvent, OnDiscardAsked);
        AddHandler(PointerReleasedEvent, OnControlClick, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnShiftF10, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnShiftF10, RoutingStrategies.Tunnel);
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

        // On the window, so Escape reaches it with nothing focused too, after whatever had Escape for its own job.
        _root?.AddHandler(KeyDownEvent, OnEscapeClearsSearch, RoutingStrategies.Bubble);
        _root?.PropertyChanged += OnWindowChanged;
        InterfaceZoom.Changed += PlaceSidebar;
        PlaceSidebar();
        Commands?.SidebarChanged();
        NameTheWindow();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        _width = e.NewSize.Width;
        if (_shell is not null)
        {
            _shell.IsNarrow = _width < WindowChrome.RailBelow;
        }

        // With the list and the item stacked, Generate keeps only its icon.
        this.FindControl<Button>("GenerateButton")!.Classes.Set("icon", _width < WindowChrome.StackBelow);
        PlacePanes();
        CentreSearch();
    }

    // The desktop answers whether keypaste's title bar holds the window controls only once the window is up.
    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.IsExtendedIntoWindowDecorationsProperty)
        {
            PlaceSidebar();
        }
    }

    private double _width;
    private double _sidebarTightening;

    // Only a list beside a detail shares the shortage with the labelled sidebar. The rail keeps its own breakpoints.
    private void PlacePanes()
    {
        // The data context can arrive before the window's theme resources.
        if (_root is null)
        {
            return;
        }

        var split = this.FindControl<Border>("ContentArea")!.FindDescendantOfType<ListDetail>();
        var rail = _shell is { ShowsRail: true };
        var full = Token.Of<double>("KpNarrowShrink");
        var amount = !rail && split is { ShowsList: true } && _width >= WindowChrome.RailBelow && _width < full
            ? (full - _width) / (full - WindowChrome.RailBelow)
            : 0;
        var sidebar = Between(WindowChrome.SidebarWidth, Token.Of<double>("KpSideMinWidth"), amount);
        var list = Between(WindowChrome.ListWidth, Token.Of<double>("KpListMinWidth"), amount);
        var column = rail ? WindowChrome.RailWidth : sidebar;
        this.FindControl<Grid>("BodyColumns")!.ColumnDefinitions[0].Width = new GridLength(column);
        if (split is not null)
        {
            split.ListWidth = list;
        }

        this.FindControl<Border>("SidebarTint")!.Width = column;
        FollowPanes(split);
        SpaceSidebar(amount);
    }

    private ListDetail? _split;

    private void FollowPanes(ListDetail? split)
    {
        if (!ReferenceEquals(split, _split))
        {
            if (_split is not null)
            {
                _split.PanesShown -= TintListColumn;
            }

            _split = split;

            if (_split is not null)
            {
                _split.PanesShown += TintListColumn;
            }
        }

        TintListColumn();
    }

    private void TintListColumn() => this.FindControl<Border>("ListTint")!.Width = _split?.ListSpan ?? 0;

    private static double Between(double full, double narrow, double amount) => full + ((narrow - full) * amount);

    // The full sidebar and the rail use the theme's own measures. Only this sidebar's horizontal space changes.
    private void SpaceSidebar(double amount)
    {
        if (amount == _sidebarTightening)
        {
            return;
        }

        _sidebarTightening = amount;
        var resources = this.FindControl<Border>("Sidebar")!.Resources;
        var padding = Token.Of<double>("KpNarrowSidePadding");
        var gap = Token.Of<double>("KpNarrowSideGap");
        Size("KpSidePaneMargin", Token.Of<double>("KpNarrowSideInset"));
        Size("KpVaultHeadingPadding", padding);
        Size("KpSidebarRowPadding", padding);
        Size("KpSidebarRowSectionPadding", padding);
        Size("KpSidebarRowRuleMargin", padding);
        Size("KpSideRuleMargin", padding);
        Size("KpPlaceIconMargin", gap);
        Size("KpPlaceCountMargin", gap);
        Size("KpPlaceMarkMargin", gap);

        void Size(string key, double narrow)
        {
            if (amount == 0)
            {
                resources.Remove(key);
                return;
            }

            var normal = (Thickness)this.FindResource(key)!;
            double Edge(double full) => full == 0 ? 0 : Between(full, narrow, amount);
            resources[key] = new Thickness(Edge(normal.Left), normal.Top, Edge(normal.Right), normal.Bottom);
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

    /// <summary>What opens the vault menu now: the sidebar's heading or the rail's tile.</summary>
    private Button VaultButton => this.FindControl<Button>(_shell is { ShowsRail: true } ? "RailVault" : "VaultHeading")!;

    private ButtonMenu VaultMenu => (ButtonMenu)VaultButton.Flyout!;

    /// <summary>The sidebar's column is the sidebar's width or the icon rail's; the title bar keeps room for the traffic lights or the window controls.</summary>
    private void PlaceSidebar()
    {
        var title = this.FindControl<Grid>("TitleColumns")!;
        var caption = WindowChrome.CaptionInset(InterfaceZoom.Factor, _root is Window { IsExtendedIntoWindowDecorations: true });
        title.Margin = new Thickness(WindowChrome.LeadingInset(InterfaceZoom.Factor), 0, caption.Right + WindowChrome.BarPad, 0);
        VaultMenu.Placement = _shell is { ShowsRail: true } ? PlacementMode.RightEdgeAlignedTop : PlacementMode.BottomEdgeAlignedLeft;
        PlacePanes();
        CentreSearch();
    }

    /// <summary>The rail takes the keyboard from the sidebar it replaced, on the same place or the vault, and the sidebar from the project's name that opened its menu, so the keyboard is never left on nothing.</summary>
    private void OnSidebarShownChanged()
    {
        if (VaultMenu.IsOpen)
        {
            // Its button has just gone, so it would stay where that was.
            VaultMenu.Closed += OnVaultMenuClosed;
            VaultMenu.Hide();
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true }
                    && _lastFocused?.GetSelfAndVisualAncestors().Any(visual => visual is Control { Name: "Sidebar" or "Rail" }) == true)
                {
                    if (_lastFocused is Button { Name: "VaultHeading" or "RailVault" })
                    {
                        GiveFocus(VaultButton, NavigationMethod.Directional);
                    }
                    else
                    {
                        FocusChosenRow();
                    }
                }

                KeepFocusOnProjectName();
            },
            DispatcherPriority.Loaded);

        void OnVaultMenuClosed(object? sender, EventArgs e)
        {
            VaultMenu.Closed -= OnVaultMenuClosed;

            // After the menu hands the keyboard back to the button that opened it, which is gone.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true })
                    {
                        GiveFocus(VaultButton, NavigationMethod.Directional);
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    /// <summary>A project's name being typed keeps the keyboard when the row holding it is made again or the rail replaces it, and hands it to the project once it is saved or left.</summary>
    private void KeepFocusOnProjectName()
    {
        if (_lastFocused is not Control { Name: "RenameTo" or "ProjectMenu" }
            || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true })
        {
            return;
        }

        var name = this.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible);
        var next = name.FirstOrDefault(control => control.Name == "RenameTo") ?? name.FirstOrDefault(control => control.Name == "ProjectMenu");

        if (next is null)
        {
            FocusChosenRow();
        }
        else
        {
            GiveFocus(next, NavigationMethod.Directional);
        }
    }

    // Focusing a control that already holds focus adds its focus adorner a second time and throws.
    private static void GiveFocus(Control? control, NavigationMethod method)
    {
        if (control is { IsFocused: false })
        {
            control.Focus(method);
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
        _root?.PropertyChanged -= OnWindowChanged;
        _root?.RemoveHandler(KeyDownEvent, OnDiscardPromptEscape);
        _root?.RemoveHandler(KeyDownEvent, OnEscapeClearsSearch);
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

    private static void OnPlaceRowPrepared(object? sender, ContainerPreparedEventArgs e) =>
        ListRow.SetHasDivider((ListBoxItem)e.Container, e.Container.DataContext is SectionRow { HasDivider: true });

    /// <summary>On the rail, a label with no line over it starts a group by the room over it.</summary>
    private static void OnRailRowPrepared(object? sender, ContainerPreparedEventArgs e) =>
        e.Container.Classes.Set("gap", e.Container.DataContext is SectionRow { HasDivider: false });

    /// <summary>
    /// A press that chooses no row: on a label, which can't be chosen, though a button beside it, Projects' +, takes its own press; and one
    /// that asks for a project's menu, since choosing the row would leave the project in view before anything is picked.
    /// </summary>
    private void OnNavPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is { } row
            && (ListRow.GetIsHeading(row) ? !source.GetSelfAndVisualAncestors().OfType<Button>().Any() : row.DataContext is ProjectRow { IsRenaming: false } && AsksForMenu(e)))
        {
            e.Handled = true;
        }
    }

    // Control-click opens a menu on macOS alone.
    private bool AsksForMenu(PointerPressedEventArgs e) =>
        e.GetCurrentPoint(this).Properties is var pressed && (pressed.IsRightButtonPressed || (pressed.IsLeftButtonPressed && e.KeyModifiers == KeyModifiers.Control && Commands is { Mac: true }));

    /// <summary>Selection changes already navigate. A tap on the chosen row can still leave a search.</summary>
    private void OnPlaceTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && _shell is { } shell
            && source.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is { } row
            && Equals(row, shell.SelectedSidebarRow))
        {
            shell.ActivateSidebarRow(row);
        }
    }

    /// <summary>The rail's Folders opens a menu of the vault's folders, since the rail has no room to list them.</summary>
    private void OnRailFoldersPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_shell is not { } shell
            || (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is not { DataContext: SectionRow { IsPlace: false } } label)
        {
            return;
        }

        e.Handled = true;
        var menu = new ButtonMenu { Placement = PlacementMode.RightEdgeAlignedTop };

        foreach (var folder in shell.SidebarRows.OfType<FolderRow>())
        {
            var row = folder;
            menu.Items.Add(new MenuItem
            {
                Header = row.Name,
                Icon = new KpIcon { Icon = "folder" },
                Command = new RelayCommand(() => shell.ActivateSidebarRow(row)),
            });
        }

        FlyoutBase.SetAttachedFlyout(label, menu);
        FlyoutBase.ShowAttachedFlyout(label);
    }

    /// <summary>The vault menu: each open vault and its lock state, with a tick beside the vault in view; then Create vault… and Open KeePass file….</summary>
    private void FillVaultMenu()
    {
        var menu = VaultMenu;

        // Filled while open, as when another vault locks, the menu keeps the keyboard on its row, however often it fills before the new rows are drawn.
        if (menu.Items.OfType<MenuItem>().FirstOrDefault(row => row.IsFocused) is { } held)
        {
            _litVaultRow = menu.Items.IndexOf(held);
            Dispatcher.UIThread.Post(LightVaultRow, DispatcherPriority.Loaded);
        }

        menu.Items.Clear();

        if (_shell is not { } shell)
        {
            return;
        }

        foreach (var vault in shell.VaultMenuRows)
        {
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Classes = { "menu-choice-row", "vault" } };
            header.Children.Add(new TextBlock { Text = vault.Title, TextTrimming = TextTrimming.CharacterEllipsis });
            var state = new TextBlock { Text = vault.State, Classes = { "state" } };
            Grid.SetColumn(state, 1);
            header.Children.Add(state);
            var item = new MenuItem
            {
                Name = "VaultChoice",
                Classes = { "no-keys" },
                Header = header,
                Icon = vault.IsInView ? new KpIcon { Icon = "check" } : null,
                IsChecked = vault.IsInView,
                Command = shell.ShowVaultFromMenuCommand,
                CommandParameter = vault,
                DataContext = vault,
            };
            AutomationProperties.SetName(item, vault.ToString());
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Name = "CreateVault", Classes = { "no-keys" }, Header = Strings.CreateVaultLabel, Icon = new KpIcon { Icon = "plus" }, Command = shell.CreateVaultCommand });
        menu.Items.Add(new MenuItem { Name = "OpenVault", Classes = { "no-keys" }, Header = Strings.OpenKeePassFileLabel, Icon = new KpIcon { Icon = "folder" }, Command = shell.OpenVaultCommand });
    }

    private int _litVaultRow;

    private void LightVaultRow()
    {
        // A shell replaced meanwhile leaves the menu empty.
        var rows = VaultMenu.Items;
        (rows.ElementAtOrDefault(Math.Min(_litVaultRow, rows.Count - 1)) as MenuItem)?.Focus();
    }

    /// <summary>Escape from anywhere in the window clears a search in effect and shows the whole list again, once whatever had Escape for its own job has taken it and nothing covers the window.</summary>
    private void OnEscapeClearsSearch(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _shell is { SearchBar.HasSearch: true, IsCovered: false } shell)
        {
            shell.SearchBar.Clear();
            e.Handled = true;
        }
    }

    /// <summary>
    /// A row's context menu, from a right-click, the menu key or Shift+F10, which Avalonia raises as one request,
    /// and from a Control-click on macOS: the row's commands from the menus, at the pointer or at the row. A scroll bar over a row or a pane has none.
    /// </summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Commands is not { } menus || e.Source is not Visual source || source.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null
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

        var button = source as RowMenuButton;
        button?.OpenUnder(menu);

        if (row is ItemField or EntryAttachmentRow && source.FindAncestorOfType<FieldRow>(includeSelf: true) is { } field)
        {
            RowKeys.HoldUnder(field, menu, keepsKeyboard: button is { HoldsKeyboard: true });
        }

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
    internal void FocusChosenRow() => GiveFocus(ChosenRow(), NavigationMethod.Directional);

    private Control? ChosenRow()
    {
        var rail = _shell is { ShowsRail: true };
        return (rail ? _shell?.SelectedRailRow : _shell?.SelectedSidebarRow) is { } row ? PlacesList.ContainerFromItem(row)
            : _shell?.SelectedFootPlace is { } place ? FootList.ContainerFromItem(place)
            : null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_shell is not null)
        {
            _shell.SearchFocusRequested -= OnSearchFocusRequested;
            _shell.NewMenuRequested -= OnNewMenuRequested;
            _shell.PropertyChanged -= OnShellChanged;
            _shell.SidebarRedrawing -= HoldSidebarKeyboard;
            _shell.PageChanging -= HoldPageKeyboard;
            _shell.VaultMoved -= RevealedValue.HideShown;
        }

        _shell = DataContext as ShellViewModel;

        if (_shell is not null)
        {
            _shell.VaultMoved += RevealedValue.HideShown;
            _shell.SearchFocusRequested += OnSearchFocusRequested;
            _shell.NewMenuRequested += OnNewMenuRequested;
            _shell.PropertyChanged += OnShellChanged;
            _shell.SidebarRedrawing += HoldSidebarKeyboard;
            _shell.PageChanging += HoldPageKeyboard;
            _width = Bounds.Width;
            _shell.IsNarrow = _width > 0 && _width < WindowChrome.RailBelow;
        }

        PlaceSidebar();
        FillVaultMenu();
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
    }

    private void OnDiscardPromptChanged(bool asking)
    {
        if (asking)
        {
            _heldBeforeDiscardPrompt = HeldKeyboard.InWindowOf(this);
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (asking)
                {
                    _turn.Take(() => this.FindControl<Button>(_shell is { OffersSave: true } ? "KeepEditing" : "KeepDraft")?.Focus());
                }
                else
                {
                    // The lists keep the row they wrote, and a binding does not republish a value its source never took.
                    this.FindControl<ListBox>("Nav")!.SelectedItem = _shell?.SelectedSidebarRow;
                    this.FindControl<ListBox>("RailNav")!.SelectedItem = _shell?.SelectedRailRow;
                    this.FindControl<ListBox>("FootNav")!.SelectedItem = _shell?.SelectedFootPlace;
                    this.FindControl<ListBox>("RailFoot")!.SelectedItem = _shell?.SelectedFootPlace;

                    if (_heldBeforeDiscardPrompt is { } before)
                    {
                        _turn.Take(() => ReturnFromDialog(before));
                    }
                }
            },
            DispatcherPriority.Loaded);
    }

    private void ReturnFromDialog(HeldKeyboard before)
    {
        if (!before.GiveTo(before.Control))
        {
            // What was typed in went with its page, and the page now open may take the keyboard for itself.
            Dispatcher.UIThread.Post(() => _turn.Take(() => before.GiveTo(ChosenRow())), DispatcherPriority.Background);
        }
    }

    /// <summary>A folder's dialog or the smart group editor takes the keyboard to its first field, or to Cancel when it asks before deleting, and gives it back as it closes.</summary>
    private void OnFolderDialogChanged(bool open)
    {
        if (open)
        {
            _heldBeforeFolderDialog ??= HeldKeyboard.InWindowOf(this);
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (open)
                {
                    _turn.Take(() => FirstInFolderDialog()?.Focus(NavigationMethod.Tab));
                    return;
                }

                this.FindControl<ListBox>("Nav")!.SelectedItem = _shell?.SelectedSidebarRow;

                if (_heldBeforeFolderDialog is { } before)
                {
                    _heldBeforeFolderDialog = null;
                    _turn.Take(() => ReturnFromDialog(before));
                }
            },
            DispatcherPriority.Loaded);
    }

    private Control? FirstInFolderDialog() =>
        _shell?.FolderPrompt is { AsksName: false } ? this.FindControl<Control>("CancelFolder")
            : _shell?.HasFolderPrompt == true ? this.FindControl<Control>("FolderName")
            : this.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == "SmartGroupName" && control.IsEffectivelyVisible);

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

    /// <summary>A page that goes with the keyboard on it leaves the keyboard on the place now open, as opening that place from the sidebar does.</summary>
    private void HoldPageKeyboard()
    {
        if (HeldKeyboard.In(this.FindControl<Border>("ContentArea")!) is { } held)
        {
            // After what the new page, or a sheet over it, takes the keyboard for itself.
            Dispatcher.UIThread.Post(() => _turn.Take(() => _ = held.GiveTo(held.Control) || held.GiveTo(ChosenRow())), DispatcherPriority.Background);
        }
    }

    private void HoldSidebarKeyboard()
    {
        if (_heldInSidebar is null && (HeldKeyboard.In(PlacesList) ?? HeldKeyboard.In(FootList)) is { } held)
        {
            _heldInSidebar = (held, held.Control.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext);
            Dispatcher.UIThread.Post(ReturnKeyboardToSidebar, DispatcherPriority.Loaded);
        }
    }

    /// <summary>Gives the keyboard back to the place that had it, or to the chosen one once that place is gone.</summary>
    private void ReturnKeyboardToSidebar()
    {
        if (_heldInSidebar is not { } held)
        {
            return;
        }

        _heldInSidebar = null;
        KeepFocusOnProjectName();
        var row = new[] { PlacesList, FootList }
            .Select(list => list.Items.FirstOrDefault(row => ShellViewModel.IsSamePlace(row, held.Row)) is { } same ? list.ContainerFromItem(same) : null)
            .FirstOrDefault(row => row is not null);

        // Projects' + is a button in its row.
        var control = held.Keyboard.Control is Button { Name: { } name } ? row?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == name) : null;

        if (!held.Keyboard.GiveTo(control) && !held.Keyboard.GiveTo(row))
        {
            held.Keyboard.GiveTo(ChosenRow());
        }
    }

    private ListBox PlacesList => this.FindControl<ListBox>(_shell is { ShowsRail: true } ? "RailNav" : "Nav")!;

    private ListBox FootList => this.FindControl<ListBox>(_shell is { ShowsRail: true } ? "RailFoot" : "FootNav")!;

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.WindowTitle))
        {
            NameTheWindow();
        }

        // Filled before it opens, since rows added while a flyout opens are never drawn.
        if (e.PropertyName is nameof(ShellViewModel.VaultMenuRows) or nameof(ShellViewModel.SidebarRows))
        {
            FillVaultMenu();
        }

        if (e.PropertyName == nameof(ShellViewModel.Content))
        {
            // The content presenter installs the new screen after the property changes.
            Dispatcher.UIThread.Post(PlacePanes, DispatcherPriority.Loaded);
        }

        if (e.PropertyName == nameof(ShellViewModel.ShowsRail))
        {
            PlaceSidebar();
            Commands?.SidebarChanged();
            OnSidebarShownChanged();
        }

        if (e.PropertyName == nameof(ShellViewModel.SidebarRows))
        {
            // The list puts back the row it had once its rows are replaced, after the shell has named another, such as the project Environments opened.
            Dispatcher.UIThread.Post(
                () =>
                {
                    this.FindControl<ListBox>("Nav")!.SelectedItem = _shell?.SelectedSidebarRow;
                    this.FindControl<ListBox>("RailNav")!.SelectedItem = _shell?.SelectedRailRow;
                    KeepFocusOnProjectName();
                },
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
                    : this.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name is "NewButton" or "Nav" or "RailNav" && control.IsEffectivelyVisible);
                _focusBeforeImport = null;
                back?.Focus();
            },
            DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Places the notices at the window's foot and the toasts just above them, both above the strips there and floating over the
    /// content, which keeps its whole height. The content's scrollers take their reach as room under their last row, so nothing a
    /// person reads or presses has to stay under a notice or a toast.
    /// </summary>
    /// <remarks>Nothing in view moves: a notice or toast covers the content's foot and pushes nothing down (F.130).</remarks>
    private void PlaceNotices()
    {
        var gap = Token.Of<double>("KpToastListSpacing");
        var notices = this.FindControl<StackPanel>("Notices")!;
        var toasts = this.FindControl<StackPanel>("ToastStack")!;
        var foot = WindowChrome.NoticeMargin;
        // The notices' height holds the gap over each of them.
        var underToasts = foot.Bottom + notices.Bounds.Height;
        var reach = toasts.Bounds.Height > 0 ? underToasts + toasts.Bounds.Height : notices.Bounds.Height > 0 ? underToasts - gap : 0;
        // Above the strips at the window's foot, which say who has access and must stay in view (DESIGN, toast: 16 above the foot).
        var strips = this.FindControl<StackPanel>("FootStrips")!.Bounds.Height;

        var clipboard = this.FindControl<ToastBox>("ClipboardToast")!;
        var copyHeight = clipboard.IsVisible ? clipboard.Bounds.Height + gap : 0;
        var lost = this.FindControl<ItemsControl>("LostChange")!;
        var lostHeight = lost.IsVisible ? lost.Bounds.Height + gap : 0;
        this.FindControl<ScrollViewer>("Reports")!.MaxHeight = Math.Max(0, Bounds.Height - foot.Top - strips - underToasts - copyHeight - lostHeight);
        notices.Margin = new Thickness(foot.Left, foot.Top, foot.Right, foot.Bottom + strips);
        toasts.Margin = new Thickness(foot.Left, foot.Top, foot.Right, underToasts + strips);
        ToastClearance.SetFoot(this.FindControl<Border>("ContentArea")!, reach);
    }

    /// <summary>Stands the toasts below the title bar while a sheet reaches their place at the foot, since there they would cover its buttons.</summary>
    private void PlaceToasts()
    {
        var toasts = this.FindControl<StackPanel>("ToastStack")!;

        if (toasts.Bounds.Height > 0)
        {
            toasts.VerticalAlignment = SheetFoot() is { } sheet && sheet > Bounds.Height - toasts.Margin.Bottom - toasts.Bounds.Height ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        }
    }

    /// <summary>Where the lowest sheet in view ends, or null with none.</summary>
    private double? SheetFoot() => this.GetVisualDescendants().OfType<SheetBox>()
        .Where(sheet => sheet.Classes.Contains("sheet") && sheet.IsEffectivelyVisible)
        .Max(sheet => sheet.TranslatePoint(new Point(0, sheet.Bounds.Height), this)?.Y);

    /// <summary>Centres the search on the window, narrower where the title bar's ends leave less room; a window that stacks its panes gives it the room between them.</summary>
    private void CentreSearch()
    {
        var title = this.FindControl<Grid>("TitleColumns")!;
        var actions = this.FindControl<StackPanel>("TitleActions")!.Bounds.Width;
        var end = this.FindControl<StackPanel>("TitleEnd")!;
        var search = this.FindControl<SearchBarView>("SearchBar")!;
        var room = Token.Of<double>("KpSearchSideGap");
        var leading = title.Margin.Left + (WindowChrome.ActionsAtStart ? actions : 0) + room;
        var trailing = title.Margin.Right + end.Bounds.Width + end.Margin.Right + (WindowChrome.ActionsAtEnd ? actions : 0) + room;
        var side = Math.Max(leading, trailing);

        // At the window's centre, at its width or the room both ends leave; once the list and the item stack, in all the room between them.
        if (Bounds.Width - (2 * side) >= WindowChrome.SearchWidth || Bounds.Width >= WindowChrome.StackBelow)
        {
            search.Width = Math.Min(WindowChrome.SearchWidth, Bounds.Width - (2 * side)) + (2 * WindowChrome.SearchRingInset);
            search.Margin = default;
            search.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        }
        else
        {
            search.Width = double.NaN;
            search.Margin = new Thickness(leading, 0, trailing, 0);
            search.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        }
    }

    /// <summary>New's menu, asked for by ⌘N, opens under New with its first row chosen, once a menu it was asked from has closed.</summary>
    private void OnNewMenuRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (this.FindControl<Button>("NewButton") is { IsEffectivelyVisible: true, Flyout: { } menu } button)
                {
                    menu.ShowAt(button);
                }
            },
            DispatcherPriority.Loaded);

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
