using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Metadata;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A sheet over the whole window, as DESIGN's sheet is drawn (DX-029): its scrim covers the window and its box sits centred 84 down,
/// whatever part of the window the view declaring it fills. Its <see cref="Sheet"/> sits in a <c>Border.backdrop</c> named as this control
/// is and shown while <see cref="IsOpen"/>: in the panel the window marks with <see cref="HostsSheetsProperty"/>, the shell's, just over its
/// first child and under the shell's own dialogs and toasts, or where it is declared when no ancestor is marked, as a view shown alone
/// draws it.
/// </summary>
/// <remarks>
/// The sheet keeps this control's data context, and the view's names resolve in it as before; a binding in it reaches the view by name
/// (<c>#Name</c>), since <c>$parent</c> walks the panel that hosts it, not the view.
/// </remarks>
internal sealed class WindowSheet : Control
{
    internal static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<WindowSheet, bool>(nameof(IsOpen));

    internal static readonly StyledProperty<Control?> SheetProperty = AvaloniaProperty.Register<WindowSheet, Control?>(nameof(Sheet));

    internal static readonly StyledProperty<bool> TakesKeyboardProperty = AvaloniaProperty.Register<WindowSheet, bool>(nameof(TakesKeyboard));

    internal static readonly StyledProperty<Panel?> FootProperty = AvaloniaProperty.Register<WindowSheet, Panel?>(nameof(Foot));

    internal static readonly StyledProperty<bool> IsWaitingProperty = AvaloniaProperty.Register<WindowSheet, bool>(nameof(IsWaiting));

    /// <summary>Marks the control in a sheet that the keyboard starts on while it shows, in place of the first one.</summary>
    public static readonly AttachedProperty<bool> StartsKeyboardProperty = AvaloniaProperty.RegisterAttached<WindowSheet, Control, bool>("StartsKeyboard");

    /// <summary>Marks the panel that spans the window, where every sheet of the views inside it is shown.</summary>
    public static readonly AttachedProperty<bool> HostsSheetsProperty = AvaloniaProperty.RegisterAttached<WindowSheet, Panel, bool>("HostsSheets");

    /// <summary>Whether any sheet shows in a panel marked with <see cref="HostsSheetsProperty"/>, kept by the sheets themselves so none is left out.</summary>
    public static readonly AttachedProperty<bool> HasOpenSheetProperty = AvaloniaProperty.RegisterAttached<WindowSheet, Panel, bool>("HasOpenSheet");

    private static readonly AttachedProperty<int> _openSheetsProperty = AvaloniaProperty.RegisterAttached<WindowSheet, Panel, int>("OpenSheets");

    private Border? _scrim;

    private Panel? _host;

    // The host that counts this sheet as open.
    private Panel? _covers;

    private Control? _before;

    private NavigationMethod _how;

    private (int Start, int End, int Caret) _selected;

    // How the keyboard last came to a control in the sheet; null until one has it.
    private NavigationMethod? _held;

    private HeldKeyboard? _heldBeforeWait;

    private (int Start, int End, int Caret) _selectedBeforeWait;

    // The part of the open sheet that last took the keyboard, which a button turned off as the wait begins has already lost.
    private Control? _last;

    // What the sheet gave the keyboard to when the control before it went or turned off, so not where the person left it.
    private Control? _standsIn;

    private readonly KeyboardTurn _turn;

    static WindowSheet() => HeldKeys.Track();

    public WindowSheet() => _turn = new KeyboardTurn(this);

    /// <summary>Whether the sheet shows over the window.</summary>
    internal bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>
    /// Whether the keyboard moves into the sheet as it opens, to the control marked <see cref="StartsKeyboardProperty"/> or else the first, and
    /// back to where it was as it closes, its focus drawn when it was drawn before and a box's caret and selection as they were.
    /// </summary>
    internal bool TakesKeyboard
    {
        get => GetValue(TakesKeyboardProperty);
        set => SetValue(TakesKeyboardProperty, value);
    }

    /// <summary>Finds what takes the keyboard as the sheet closes where the control that had it before is gone, as when what the sheet did replaced its page; null to leave it with none.</summary>
    internal Func<Control?>? Instead { get; set; }

    /// <summary>
    /// The sheet's buttons, whose first that can takes the keyboard when the control holding it goes or turns off, or the sheet's first
    /// control once the buttons are gone; null to leave it with none.
    /// </summary>
    internal Panel? Foot
    {
        get => GetValue(FootProperty);
        set => SetValue(FootProperty, value);
    }

    /// <summary>
    /// Whether the sheet waits for what its button started, such as a save: all of it is off, so no key or button closes it or answers
    /// again. The scrim holds the keyboard meanwhile, and if the sheet is still open after, the control that had it takes it back.
    /// </summary>
    internal bool IsWaiting
    {
        get => GetValue(IsWaitingProperty);
        set => SetValue(IsWaitingProperty, value);
    }

    /// <summary>The sheet: a <c>ctl:SheetBox</c> with the class <c>sheet</c>.</summary>
    [Content]
    internal Control? Sheet
    {
        get => GetValue(SheetProperty);
        set => SetValue(SheetProperty, value);
    }

    public static bool GetStartsKeyboard(Control control) => control.GetValue(StartsKeyboardProperty);

    public static void SetStartsKeyboard(Control control, bool value) => control.SetValue(StartsKeyboardProperty, value);

    public static bool GetHostsSheets(Panel panel) => panel.GetValue(HostsSheetsProperty);

    public static void SetHostsSheets(Panel panel, bool value) => panel.SetValue(HostsSheetsProperty, value);

    public static bool GetHasOpenSheet(Panel panel) => panel.GetValue(HasOpenSheetProperty);

    public static void SetHasOpenSheet(Panel panel, bool value) => panel.SetValue(HasOpenSheetProperty, value);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (_scrim is not { } scrim)
        {
            return;
        }

        if (change.Property == DataContextProperty)
        {
            scrim.DataContext = DataContext;
        }
        else if (change.Property == IsOpenProperty)
        {
            HeldKeys.HaveAnswered(this);

            if (TakesKeyboard)
            {
                MoveKeyboard(scrim);
            }

            scrim.IsVisible = IsOpen;
            Cover();
        }
        else if (change.Property == IsWaitingProperty)
        {
            Wait(scrim);
        }
    }

    private void Cover()
    {
        var covers = IsOpen ? _host : null;

        if (covers == _covers)
        {
            return;
        }

        Count(_covers, -1);
        Count(covers, 1);
        _covers = covers;

        static void Count(Panel? host, int change)
        {
            if (host is not null)
            {
                var open = host.GetValue(_openSheetsProperty) + change;
                host.SetValue(_openSheetsProperty, open);
                host.SetCurrentValue(HasOpenSheetProperty, open > 0);
            }
        }
    }

    private void Wait(Border scrim)
    {
        if (IsWaiting)
        {
            HeldKeys.HaveAnswered(this);

            // A wait that follows at once finds the keyboard still on the scrim, and what had it before stays the answer.
            _heldBeforeWait = (_standsIn is { IsFocused: true } ? null : HeldKeyboard.In(scrim)) ?? _heldBeforeWait ?? (_last is { } last ? new HeldKeyboard(last, _held == NavigationMethod.Tab) : null);
            _selectedBeforeWait = scrim.IsFocused ? _selectedBeforeWait : SelectionOf(_heldBeforeWait?.Control);
            scrim.Focusable = true;
            _turn.Take(() => HoldKeyboard(scrim));
        }
        else
        {
            EndWait(scrim);
        }

        // Not the scrim: a control that is off lets a click through to the page behind it.
        Sheet?.SetCurrentValue(IsEnabledProperty, !IsWaiting);
    }

    private void HoldKeyboard(Border scrim)
    {
        if (IsWaiting && !IsFocusOver(scrim))
        {
            scrim.Focus();
        }
    }

    // After what ends with the wait, since a command may turn its button on again a moment later.
    private void EndWait(Border scrim) => Dispatcher.UIThread.Post(
        () =>
        {
            if (IsWaiting)
            {
                return;
            }

            if (!IsOpen)
            {
                ReturnKeyboard(scrim);
                return;
            }

            _turn.Take(() =>
            {
                // What still covers the sheet has the keyboard, and hands it on as it goes.
                if (!IsWaiting && !IsFocusOver(scrim))
                {
                    ReturnKeyboard(scrim);
                }
            });
        },
        DispatcherPriority.Input);

    private void ReturnKeyboard(Border scrim)
    {
        // A click may have chosen a part of the sheet since it came on.
        if (IsOpen && (scrim.IsFocused || !scrim.IsKeyboardFocusWithin))
        {
            var how = _heldBeforeWait is { IsShown: false } ? NavigationMethod.Pointer : NavigationMethod.Tab;

            if (_heldBeforeWait is { Control: var control } && TakesFocus(control))
            {
                Return(control, how, _selectedBeforeWait);
            }
            else
            {
                (Foot?.Children.FirstOrDefault(TakesFocus) ?? Start(scrim))?.Focus(how);
            }
        }

        _heldBeforeWait = null;
        scrim.Focusable = false;
    }

    // What covered a sheet that waits, or waited until now, took the keyboard with it as it went.
    private void OnHostLostKeyboard(object? sender, FocusChangedEventArgs e) => Dispatcher.UIThread.Post(
        () =>
        {
            if (_scrim is not { Focusable: true } scrim)
            {
                return;
            }

            if (!IsWaiting)
            {
                EndWait(scrim);
            }
            else
            {
                _turn.Take(() => HoldKeyboard(scrim));
            }
        },
        DispatcherPriority.Loaded);

    private void OnGotKeyboard(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is Control control && control != _scrim && control != _standsIn)
        {
            (_last, _held, _standsIn) = (control, e.NavigationMethod, null);
        }
    }

    // With all of it off, the sheet's own keys go nowhere, and Tab or an arrow would find the page behind.
    private void OnKeyWhileWaiting(object? sender, KeyEventArgs e)
    {
        if (_scrim is { Focusable: true } scrim)
        {
            if (e.Key == Key.Tab)
            {
                Over(scrim).Where(over => over.Classes.Contains("backdrop")).SelectMany(over => over.GetVisualDescendants().OfType<Control>()).FirstOrDefault(TakesFocus)?.Focus(NavigationMethod.Tab);
            }

            e.Handled = true;
        }
    }

    /// <summary>What the window shows over the sheet, such as the wait for a security key the save needs.</summary>
    private IEnumerable<Control> Over(Border scrim) =>
        _host is { } host ? host.Children.Skip(host.Children.IndexOf(scrim) + 1).Where(child => child.IsVisible) : [];

    private bool IsFocusOver(Border scrim) =>
        TopLevel.GetTopLevel(scrim)?.FocusManager?.GetFocusedElement() is Visual focused && Over(scrim).Any(over => over == focused || over.IsVisualAncestorOf(focused));

    // After the sheet is laid out: a control not shown yet takes no focus.
    private void MoveKeyboard(Border scrim)
    {
        _held = null;
        _last = null;
        _standsIn = null;

        // A return that waited for the window's turn is not made any more.
        if (!IsWaiting)
        {
            _heldBeforeWait = null;
            scrim.Focusable = false;
        }

        foreach (var button in Foot?.Children ?? [])
        {
            button.PropertyChanged -= OnFootChanged;

            if (IsOpen)
            {
                button.PropertyChanged += OnFootChanged;
            }
        }

        if (IsOpen)
        {
            // A menu's row is gone once the menu closes, so the keyboard goes back to what opened the menu.
            var focused = TopLevel.GetTopLevel(scrim)?.FocusManager?.GetFocusedElement() is Control control && HeldKeys.WindowOf(control) == HeldKeys.WindowOf(scrim) ? control : null;
            _before = focused?.GetLogicalAncestors().OfType<Popup>().FirstOrDefault()?.PlacementTarget ?? focused;
            _how = focused?.Classes.Contains(":focus-visible") == true ? NavigationMethod.Tab : NavigationMethod.Unspecified;
            _selected = SelectionOf(_before);
        }

        Dispatcher.UIThread.Post(() => _turn.Take(() => PlaceKeyboard(scrim)), DispatcherPriority.Loaded);
    }

    private void PlaceKeyboard(Border scrim)
    {
        if (IsOpen && !scrim.IsKeyboardFocusWithin)
        {
            Start(scrim)?.Focus(_how);
        }
        else if (!IsOpen && _before is { IsEffectivelyVisible: true, IsFocused: false } before && TopLevel.GetTopLevel(before) is not null)
        {
            Return(before, _how, _selected);
        }
        else if (!IsOpen && _before is { } gone && (!gone.IsEffectivelyVisible || TopLevel.GetTopLevel(gone) is null) && IsKeyboardOnNothing(scrim))
        {
            Instead?.Invoke()?.Focus(_how);
        }
    }

    private static bool IsKeyboardOnNothing(Border scrim) =>
        TopLevel.GetTopLevel(scrim)?.FocusManager?.GetFocusedElement() is not Visual { IsEffectivelyVisible: true };

    private static (int Start, int End, int Caret) SelectionOf(Control? control) =>
        control is TextBox box ? (box.SelectionStart, box.SelectionEnd, box.CaretIndex) : default;

    // Focus by the keyboard selects all of a box's text, which the next key would replace.
    private static void Return(Control control, NavigationMethod how, (int Start, int End, int Caret) selected)
    {
        control.Focus(how);

        if (control is TextBox box)
        {
            box.CaretIndex = selected.Caret;
            (box.SelectionStart, box.SelectionEnd) = (selected.Start, selected.End);
        }
    }

    private static Control? Start(Border scrim)
    {
        var takes = scrim.GetVisualDescendants().OfType<Control>().Where(TakesFocus).ToList();
        return takes.Find(GetStartsKeyboard) ?? takes.FirstOrDefault();
    }

    private static bool TakesFocus(Control control) => control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled;

    private void OnFootChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == IsEffectivelyEnabledProperty)
        {
            KeepKeyboard();
        }
    }

    // A control that goes or turns off leaves the keyboard on nothing, where Escape no longer reaches the sheet; a button may be able to take it only later.
    private void KeepKeyboard()
    {
        if (_held is null || Foot is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (IsOpen && LeftOnNothing())
                {
                    _turn.Take(StandIn);
                }
            },
            DispatcherPriority.Loaded);
    }

    private bool LeftOnNothing() =>
        _scrim is { Focusable: false } scrim && TopLevel.GetTopLevel(scrim)?.FocusManager is { } focus && focus.GetFocusedElement() is null;

    private void StandIn()
    {
        if (IsOpen && LeftOnNothing() && _held is { } how && _scrim is { } scrim)
        {
            // A foot gone as a whole left its place to a part of the sheet with buttons of its own.
            _standsIn = Foot is { IsEffectivelyVisible: true } foot ? foot.Children.FirstOrDefault(TakesFocus) : Start(scrim);
            _standsIn?.Focus(how);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The scrim is made once the view has named this control, so it carries the name before anything styles it.
        if (_scrim is null)
        {
            _scrim = new Border { Name = Name, Classes = { "backdrop" }, Child = Sheet, DataContext = DataContext, IsVisible = IsOpen };
            KeyboardNavigation.SetTabNavigation(_scrim, KeyboardNavigationMode.Cycle);
            _scrim.AddHandler(GotFocusEvent, OnGotKeyboard, handledEventsToo: true);
            _scrim.AddHandler(KeyDownEvent, OnKeyWhileWaiting);
            _scrim.AddHandler(LostFocusEvent, (_, _) => KeepKeyboard(), handledEventsToo: true);
        }

        if (this.GetVisualAncestors().OfType<Panel>().FirstOrDefault(GetHostsSheets) is { } host)
        {
            // A removal still waiting from the last detach goes first, so the scrim has one parent.
            (_scrim.Parent as Panel)?.Children.Remove(_scrim);
            _host = host;
            host.AddHandler(LostFocusEvent, OnHostLostKeyboard, handledEventsToo: true);

            // Just over the window's content, its first child, and under everything the shell puts over it later: its own asks, the
            // touch wait, Uninstall and its toasts, which stay on top and answer while a place's sheet is open.
            host.Children.Insert(Math.Min(1, host.Children.Count), _scrim);
        }
        else if (!VisualChildren.Contains(_scrim))
        {
            LogicalChildren.Add(_scrim);
            VisualChildren.Add(_scrim);
        }

        Cover();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        _turn.Forget();

        // The host may be detaching too, walking its children as it does, so the scrim leaves it once that walk is over, unless a sheet
        // attached again meanwhile has taken it.
        if (_host is { } host && _scrim is { } scrim)
        {
            _host = null;
            host.RemoveHandler(LostFocusEvent, OnHostLostKeyboard);
            Cover();
            Dispatcher.UIThread.Post(() =>
            {
                if (_host is null)
                {
                    host.Children.Remove(scrim);
                }
            });
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_host is null)
        {
            _scrim?.Measure(availableSize);
        }

        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_host is null)
        {
            _scrim?.Arrange(new Rect(finalSize));
        }

        return finalSize;
    }
}
