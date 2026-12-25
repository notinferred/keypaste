using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The menu of a box being filled in: what the buttons beside the box do, then the box's own rows, such as Cut and Paste. Tab goes from box to box
/// and passes over those buttons, so this menu is how the keyboard reaches them. It opens on a secondary click, the menu key, Shift+F10 and, on a Mac,
/// Control+Return.
/// </summary>
/// <remarks>Each row presses the button it stands for, or runs the command of that button's own menu, so what a row does is said in one place.</remarks>
internal sealed class BoxMenu : PointerMenu
{
    /// <summary>Whether a button belongs to the box beside it: no Tab stop, but a row of the box's menu.</summary>
    public static readonly AttachedProperty<bool> IsActionProperty =
        AvaloniaProperty.RegisterAttached<BoxMenu, Button, bool>("IsAction");

    /// <summary>A button's tooltip, which also says the key that opens the menu while the button is one of a box's.</summary>
    public static readonly AttachedProperty<string?> TipProperty =
        AvaloniaProperty.RegisterAttached<BoxMenu, Button, string?>("Tip");

    /// <summary>What the menu calls such a button, when its tooltip says something else.</summary>
    public static readonly AttachedProperty<string?> WordsProperty =
        AvaloniaProperty.RegisterAttached<BoxMenu, Button, string?>("Words");

    /// <summary>Whether its row comes first, as what fills or shows the value does.</summary>
    public static readonly AttachedProperty<bool> LeadsProperty =
        AvaloniaProperty.RegisterAttached<BoxMenu, Control, bool>("Leads");

    // Where a menu was last opened, for an action whose own menu closes later.
    private static (Place Box, int Start, int End) _lastIn;

    private readonly List<Control> _added = [];
    private (int Start, int End) _selection;
    private Action? _chosen;

    static BoxMenu()
    {
        IsActionProperty.Changed.AddClassHandler<Button>((button, change) =>
        {
            KeyboardNavigation.SetIsTabStop(button, change.NewValue is not true);
            ShowTip(button);
        });
        TipProperty.Changed.AddClassHandler<Button>((button, _) => ShowTip(button));
    }

    /// <summary>The keys that open the menu, as the system it draws for has them.</summary>
    internal static KeyGesture Keys => DrawnSystem.IsMac ? new(Key.Enter, KeyModifiers.Control) : new(Key.F10, KeyModifiers.Shift);

    public static bool GetIsAction(Button button) => button.GetValue(IsActionProperty);

    public static void SetIsAction(Button button, bool value) => button.SetValue(IsActionProperty, value);

    public static string? GetTip(Button button) => button.GetValue(TipProperty);

    public static void SetTip(Button button, string? value) => button.SetValue(TipProperty, value);

    public static string? GetWords(Button button) => button.GetValue(WordsProperty);

    public static void SetWords(Button button, string? value) => button.SetValue(WordsProperty, value);

    public static bool GetLeads(Control control) => control.GetValue(LeadsProperty);

    public static void SetLeads(Control control, bool value) => control.SetValue(LeadsProperty, value);

    /// <summary>Has a Mac's Control+Return open the menu of the box holding the keyboard in <paramref name="window"/>, as the menu key does elsewhere.</summary>
    /// <remarks>It is heard ahead of the form, whose Return saves, and of the box, whose Return adds a line.</remarks>
    internal static void OpenOnControlReturn(Window window) => window.AddHandler(InputElement.KeyDownEvent, OnControlReturn, RoutingStrategies.Tunnel);

    /// <summary>Gives the keyboard back to the box beside a button, once what the button opened has closed.</summary>
    internal static void ReturnFrom(Control action)
    {
        if (RowOf(action) is not { } row)
        {
            return;
        }

        var boxes = row.GetVisualDescendants().OfType<Control>().Where(IsBox);

        if (boxes.FirstOrDefault(_lastIn.Box.Is) is { } last)
        {
            Return(last, (_lastIn.Start, _lastIn.End));
        }
        else
        {
            boxes.FirstOrDefault(box => !box.Classes.Contains("field-name"))?.Focus();
        }
    }

    /// <summary>Gives the keyboard back to the box beside <paramref name="action"/> once what it opens closes, this once.</summary>
    internal static void ReturnOnceClosed(FlyoutBase opens, Control action)
    {
        opens.Closed += OnClosed;

        void OnClosed(object? sender, EventArgs e)
        {
            opens.Closed -= OnClosed;
            Dispatcher.UIThread.Post(() => ReturnFrom(action), DispatcherPriority.Loaded);
        }
    }

    protected override void OnOpening(CancelEventArgs args)
    {
        _chosen = null;
        Forget();

        if (Target is { } box)
        {
            var (leading, others) = Actions(box);
            _added.AddRange(leading);

            if (leading.Count > 0 && others.Count > 0)
            {
                _added.Add(new Separator());
            }

            _added.AddRange(others);

            if (_added.Count > 0 && Items.Count > 0)
            {
                _added.Add(new Separator());
            }

            for (var at = 0; at < _added.Count; at++)
            {
                Items.Insert(at, _added[at]);
            }

            _selection = Selection(box);
            _lastIn = (new(box), _selection.Start, _selection.End);
        }

        // Made while the menu had no row of its own, the presenter keeps that empty list.
        if (Popup.Child is MenuFlyoutPresenter presenter && presenter.ItemCount != Items.Count)
        {
            presenter.ItemsSource = null;
            presenter.ItemsSource = Items;
        }

        if (Items.Count == 0)
        {
            args.Cancel = true;
        }
        else
        {
            RevealedValue.HideShown();
        }

        base.OnOpening(args);
    }

    protected override void OnOpened()
    {
        base.OnOpened();

        // A key down since before the menu opened chooses nothing in it.
        if (Popup.Child is { } presenter)
        {
            RowKeys.WaitForHeld(presenter);
        }
    }

    protected override void OnClosed()
    {
        var box = Target;
        var selection = _selection;
        var chosen = _chosen;
        _chosen = null;
        base.OnClosed();

        // The app has one menu for every text box, and its rows would keep a closed form's fields.
        Forget();

        if (box is null)
        {
            return;
        }

        // Once the menu has let the keyboard go, and before the next key.
        Dispatcher.UIThread.Post(
            () =>
            {
                // A lock takes the form away under its menu.
                if (TopLevel.GetTopLevel(box) is not { } window)
                {
                    return;
                }

                if (chosen is not null || window.FocusManager?.GetFocusedElement() is null)
                {
                    Return(box, selection);
                }

                // A key held on any row of the menu, Paste and the box's others included, is no press on the box, which would save or write.
                if (box.IsKeyboardFocusWithin)
                {
                    RowKeys.WaitForHeld(box);
                }

                if (chosen is not null)
                {
                    var next = After(box);
                    chosen();
                    Dispatcher.UIThread.Post(() => TakeOver(window, next), DispatcherPriority.Background);
                }
            },
            DispatcherPriority.Loaded);
    }

    // The box or button after the row, for when what was chosen takes the row away.
    private static Place? After(Control box) =>
        RowOf(box) is { } row && TopLevel.GetTopLevel(row) is { } window
        && window.GetVisualDescendants().OfType<Control>().SkipWhile(part => part != row).FirstOrDefault(part => !row.IsVisualAncestorOf(part) && IsStop(part)) is { } next
            ? new(next)
            : null;

    private static void TakeOver(TopLevel window, Place? next)
    {
        if (next is { } place && window.FocusManager?.GetFocusedElement() is null)
        {
            if (window.GetVisualDescendants().OfType<Control>().FirstOrDefault(part => place.Is(part) && IsStop(part)) is { } stop)
            {
                stop.Focus();
                RowKeys.WaitForHeld(stop);
            }
        }
    }

    private void Forget()
    {
        foreach (var row in _added)
        {
            Items.Remove(row);
        }

        _added.Clear();
    }

    private (List<Control> Leading, List<Control> Others) Actions(Control box)
    {
        List<Control> leading = [], others = [];

        foreach (var button in RowOf(box)?.GetVisualDescendants().OfType<Button>().Where(button => GetIsAction(button) && button.IsEffectivelyVisible) ?? [])
        {
            if (button.Flyout is ButtonMenu menu)
            {
                foreach (var item in menu.Items.OfType<MenuItem>())
                {
                    // A menu that has never opened has not reached what its rows are about.
                    item.DataContext = button.DataContext;

                    if (item.IsVisible)
                    {
                        (GetLeads(item) ? leading : others).Add(Copy(item, button));
                    }

                    item.ClearValue(StyledElement.DataContextProperty);
                }
            }
            else
            {
                (GetLeads(button) ? leading : others).Add(Row(button));
            }
        }

        // The eye first, wherever it sits.
        leading.Sort((one, other) => (other.Tag is RevealButton).CompareTo(one.Tag is RevealButton));
        return (leading, others);
    }

    private MenuItem Row(Button button)
    {
        var words = button is RevealButton eye ? eye.Word : GetWords(button) ?? GetTip(button) ?? ToolTip.GetTip(button) as string ?? AutomationProperties.GetName(button);
        var hides = button is RevealButton { IsShowing: true };
        return Chooses(words, AutomationProperties.GetName(button), (button.Content as Visual)?.GetSelfAndVisualDescendants().OfType<KpIcon>().FirstOrDefault()?.Icon, button.IsEffectivelyEnabled, button, () =>
        {
            // Opening the menu already hid it, and a button can turn off while the menu is open.
            if (hides || !button.IsEffectivelyEnabled)
            {
                return;
            }

            if (button.Flyout is { } opens)
            {
                ReturnOnceClosed(opens, button);
            }

            ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
        });
    }

    private MenuItem Copy(MenuItem item, Button button)
    {
        var (command, parameter) = (item.Command, item.CommandParameter);
        var row = Chooses(item.Header as string, AutomationProperties.GetName(item), (item.Icon as KpIcon)?.Icon, button.IsEffectivelyEnabled && command?.CanExecute(parameter) == true, item, () =>
        {
            if (button.IsEffectivelyEnabled && command?.CanExecute(parameter) == true)
            {
                command.Press(parameter);
            }
        });
        row.Classes.AddRange(item.Classes.Where(name => !name.StartsWith(':', StringComparison.Ordinal)));
        return row;
    }

    // What it does waits until the menu has closed and the box has the keyboard, since a menu opening or closing hides a shown value.
    private MenuItem Chooses(string? words, string? spoken, string? icon, bool enabled, Control source, Action run)
    {
        // A menu row takes one underscore as the mark of its access key, so a name keeps its own by doubling them.
        var row = new MenuItem { Header = words?.Replace("_", "__", StringComparison.Ordinal), IsEnabled = enabled, Tag = source, Icon = icon is null ? null : new KpIcon { Icon = icon } };

        AutomationProperties.SetName(row, spoken is { Length: > 0 } ? spoken : words);

        row.Click += (_, _) => _chosen = run;
        return row;
    }

    private static Control? RowOf(Control part) =>
        part.FindAncestorOfType<FieldRow>(includeSelf: true)
        ?? part.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(around => around is MaskedInput or SearchField);

    private static bool IsBox(Control control) =>
        control is (TextBox or SecretEditor or CheckBox or ComboBox) and { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true };

    private static bool IsStop(Control part) =>
        (IsBox(part) || part is Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) && KeyboardNavigation.GetIsTabStop(part);

    private static (int Start, int End) Selection(Control box) => box switch
    {
        TextBox text => (text.SelectionStart, text.SelectionEnd),
        SecretEditor secret => secret.Caret == secret.SelectionStart ? (secret.Caret + secret.SelectionLength, secret.Caret) : (secret.SelectionStart, secret.Caret),
        _ => default,
    };

    private static void Return(Control box, (int Start, int End) selection)
    {
        box.Focus();

        switch (box)
        {
            case TextBox text:
                text.CaretIndex = selection.End;
                (text.SelectionStart, text.SelectionEnd) = selection;
                break;
            case SecretEditor secret:
                secret.Select(selection.Start, selection.End);
                break;
            default:
                break;
        }
    }

    private static void ShowTip(Button button)
    {
        if (GetTip(button) is { } tip)
        {
            ToolTip.SetTip(button, GetIsAction(button) ? UseText.WithMenuKey(tip, ShortcutText.Menu(Keys)) : tip);
        }
    }

    private static void OnControlReturn(object? sender, KeyEventArgs e)
    {
        if (!DrawnSystem.IsMac || e is not { Key: Key.Enter, KeyModifiers: KeyModifiers.Control, Handled: false }
            || e.Source is not Control { ContextFlyout: BoxMenu } box)
        {
            return;
        }

        e.Handled = true;
        box.RaiseEvent(new ContextRequestedEventArgs());

        // Noted as down only once the box hears it, which is after the menu opened.
        if (box.ContextFlyout is BoxMenu { IsOpen: true, Popup.Child: { } presenter })
        {
            RowKeys.WaitForRelease(presenter, e.Key);
        }
    }

    /// <summary>A box or button by its name and what it is about, since its row may be built again as it moves or changes type. It keeps no closed form.</summary>
    private readonly struct Place(Control part)
    {
        private readonly string? _name = part.Name;
        private readonly WeakReference _about = new(part.DataContext);

        internal bool Is(Control part) => part.Name == _name && ReferenceEquals(part.DataContext, _about?.Target);
    }
}
