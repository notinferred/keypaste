using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The keys of an item's field row: ⌘E (Ctrl+E elsewhere) opens Edit, Return copies its value as its hint says and a second Return opens Edit,
/// ⌘R reveals it, and Delete, Backspace on a Mac, runs <see cref="DeleteProperty"/> with <see cref="PartProperty"/>.
/// </summary>
/// <remarks>A click selects a value. An empty field can ask to open Edit, which still takes a separate action.</remarks>
internal sealed class RowKeys : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> EditProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, ICommand?>("Edit");

    /// <summary>What <see cref="DeleteProperty"/> runs with, such as the field row itself.</summary>
    public static readonly AttachedProperty<object?> PartProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, object?>("Part");

    public static readonly AttachedProperty<ICommand?> DeleteProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, ICommand?>("Delete");

    /// <summary>Whether a row with nothing to edit still takes Return to copy and ⌘R to reveal, as in Trash.</summary>
    public static readonly AttachedProperty<bool> ReadsProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, bool>("Reads");

    private static readonly AttachedProperty<ReturnPress> _returnProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, ReturnPress>("ReturnPress");

    // The keys that act on a row and are down in its window now, wherever they were pressed.
    private static readonly AttachedProperty<HashSet<Key>?> _heldProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Window, HashSet<Key>?>("Held");

    // Set while the row's own menu is open, for its style to keep the ring.
    private const string _underMenu = ":under-menu";

    private enum ReturnPress
    {
        None,
        Held,
        Released,
    }

    static RowKeys()
    {
        EditProperty.Changed.AddClassHandler<Control>(Listen);
        DeleteProperty.Changed.AddClassHandler<Control>(Listen);
        ReadsProperty.Changed.AddClassHandler<Control>(Listen);
        // On every element, since a menu's keys never pass through the window it opened over.
        InputElement.KeyDownEvent.AddClassHandler<InputElement>(NoteDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.KeyUpEvent.AddClassHandler<InputElement>(NoteUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A key let go in another window sends its release there.
        WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>((window, _) => window.ClearValue(_heldProperty));
    }

    private RowKeys()
    {
    }

    public static ICommand? GetEdit(Control control) => control.GetValue(EditProperty);

    public static void SetEdit(Control control, ICommand? value) => control.SetValue(EditProperty, value);

    public static object? GetPart(Control control) => control.GetValue(PartProperty);

    public static void SetPart(Control control, object? value) => control.SetValue(PartProperty, value);

    public static ICommand? GetDelete(Control control) => control.GetValue(DeleteProperty);

    public static void SetDelete(Control control, ICommand? value) => control.SetValue(DeleteProperty, value);

    public static bool GetReads(Control control) => control.GetValue(ReadsProperty);

    public static void SetReads(Control control, bool value) => control.SetValue(ReadsProperty, value);

    /// <summary>Whether Return on the row has a value to copy.</summary>
    internal static bool CanCopy(Control row) => Copies(row) is { Command: { } copy } && copy.CanExecute(null);

    /// <summary>Copies the row's value as its Copy button does.</summary>
    internal static void Copy(Control row) => Copies(row)?.Copy();

    /// <summary>Whether ⌘R on the row has a hidden value to show.</summary>
    internal static bool CanReveal(Control row) => Eye(row) is not null;

    /// <summary>Shows the row's hidden value, or hides it, as its Reveal button does.</summary>
    internal static void Reveal(Control row) => Eye(row)?.Toggle();

    private static CopyableValue? Copies(Control row) => row.GetVisualDescendants().OfType<CopyableValue>().FirstOrDefault(cell => cell.IsEffectivelyVisible);

    private static RevealButton? Eye(Control row) => row.GetVisualDescendants().OfType<RevealButton>().FirstOrDefault(eye => eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled);

    /// <summary>Opens Edit from the row, as ⌘E does; for a test and for the menus.</summary>
    internal static bool Begin(Control row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (GetEdit(row) is { } edit && edit.CanExecute(null))
        {
            edit.Execute(null);
            return true;
        }

        return false;
    }

    private static void Listen(Control row, AvaloniaPropertyChangedEventArgs change)
    {
        row.ClearValue(_returnProperty);
        row.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        row.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        row.DataContextChanged -= OnRebound;
        row.DataContextChanged += OnRebound;
        row.GotFocus -= OnRowFocused;
        row.GotFocus += OnRowFocused;
        row.LostFocus -= OnRowLeft;
        row.LostFocus += OnRowLeft;
    }

    // A row the keyboard reached shows its buttons with their keys; a click leaves them as hover draws them.
    private static void OnRowFocused(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not Control row || !ReferenceEquals(e.Source, row))
        {
            return;
        }

        if (e.NavigationMethod != NavigationMethod.Pointer)
        {
            ShowKeys(row, true);
        }

        WaitForHeld(row);
    }

    /// <summary>Keeps a key that is still down from what was just given the keyboard, such as a row, a box or a menu: held since a menu, a button or another row chose something, it is not a press on this one.</summary>
    internal static void WaitForHeld(Control focused)
    {
        foreach (var held in Holder(focused)?.GetValue(_heldProperty)?.ToArray() ?? [])
        {
            WaitForRelease(focused, held);
        }
    }

    private static void NoteDown(InputElement element, KeyEventArgs e)
    {
        if (ReferenceEquals(element, e.Source) && e.Key is Key.Enter or Key.Space or Key.Delete or Key.Back && Holder(element) is { } window)
        {
            if (window.GetValue(_heldProperty) is not { } held)
            {
                window.SetValue(_heldProperty, held = []);
            }

            held.Add(e.Key);
        }
    }

    private static void NoteUp(InputElement element, KeyEventArgs e)
    {
        if (ReferenceEquals(element, e.Source))
        {
            Holder(element)?.GetValue(_heldProperty)?.Remove(e.Key);
        }
    }

    // A menu or picker drawn in a popup of its own belongs to the window it opened over.
    private static Window? Holder(Visual element)
    {
        var top = TopLevel.GetTopLevel(element);

        while (top is PopupRoot popup)
        {
            top = popup.ParentTopLevel;
        }

        return top as Window;
    }

    private static void OnRowLeft(object? sender, RoutedEventArgs e)
    {
        if (sender is Control row)
        {
            row.ClearValue(_returnProperty);
            ShowKeys(row, row.Classes.Contains(_underMenu));
        }
    }

    /// <summary>Gives the row the keyboard, for the keys its menu shows to work there once it closes, and keeps its ring and keys drawn while the menu has it.</summary>
    internal static void HoldUnder(Control row, FlyoutBase menu)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(menu);

        row.Focus(NavigationMethod.Directional);
        ((IPseudoClasses)row.Classes).Set(_underMenu, true);
        ShowKeys(row, true);
        menu.Closed += OnMenuClosed;

        void OnMenuClosed(object? sender, EventArgs e)
        {
            menu.Closed -= OnMenuClosed;
            ((IPseudoClasses)row.Classes).Set(_underMenu, false);
            ShowKeys(row, row.IsFocused);
        }
    }

    private static void OnRebound(object? sender, EventArgs e)
    {
        if (sender is Control row)
        {
            row.ClearValue(_returnProperty);
        }
    }

    // A press can move focus to another row or to an editor that would take a repeat as Save.
    internal static void WaitForRelease(Control row, Key held = Key.Enter)
    {
        // A menu may be drawn in a window of its own.
        if (TopLevel.GetTopLevel(row) is not WindowBase window)
        {
            return;
        }

        // A menu's keys never pass through the window it opened over.
        InputElement hears = row is MenuBase ? row : window;
        hears.AddHandler(InputElement.KeyDownEvent, OnRepeat, RoutingStrategies.Tunnel);
        hears.AddHandler(InputElement.KeyUpEvent, OnRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        hears.AddHandler(InputElement.LostFocusEvent, OnFocusMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        window.Deactivated += Stop;
        row.DetachedFromVisualTree += Stop;

        void OnFocusMoved(object? sender, FocusChangedEventArgs e)
        {
            // A menu can take the release in a different window.
            if (e.NewFocusedElement is not Visual target)
            {
                return;
            }

            if (TopLevel.GetTopLevel(target) != window || (target.FindAncestorOfType<FieldRow>(includeSelf: true) is null && target != row && !row.IsVisualAncestorOf(target)))
            {
                Stop(sender, e);
            }
        }

        void OnRepeat(object? sender, KeyEventArgs e)
        {
            if (e.Key == held)
            {
                e.Handled = true;
            }
        }

        void OnRelease(object? sender, KeyEventArgs e)
        {
            if (e.Key != held)
            {
                return;
            }

            var copied = held == Key.Enter && row.GetValue(_returnProperty) == ReturnPress.Held;
            Stop(sender, e);
            if (copied && ReferenceEquals(e.Source, row) && e.KeyModifiers == KeyModifiers.None)
            {
                row.SetValue(_returnProperty, ReturnPress.Released);
                window.Deactivated -= OnWindowLeft;
                window.Deactivated += OnWindowLeft;
            }
        }

        void Stop(object? sender, EventArgs e)
        {
            hears.RemoveHandler(InputElement.KeyDownEvent, OnRepeat);
            hears.RemoveHandler(InputElement.KeyUpEvent, OnRelease);
            hears.RemoveHandler(InputElement.LostFocusEvent, OnFocusMoved);
            window.Deactivated -= Stop;
            row.DetachedFromVisualTree -= Stop;
            if (held == Key.Enter)
            {
                row.ClearValue(_returnProperty);
            }
        }
    }

    private static void OnWindowLeft(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.Deactivated -= OnWindowLeft;
            if (window.FocusManager?.GetFocusedElement() is Control row)
            {
                row.ClearValue(_returnProperty);
            }
        }
    }

    private static void ShowKeys(Control row, bool shown)
    {
        foreach (var cell in row.GetVisualDescendants().OfType<FieldCell>())
        {
            cell.KeyHints = shown && cell.Actions is not null && cell.Classes.Contains("words");
        }
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Keys typed into an editor, or a menu or picker it opened, are the editor's.
        if (sender is not Control row || e.Source is TextBox or SecretEditor || (e.Source is Visual source && TopLevel.GetTopLevel(source) is PopupRoot))
        {
            return;
        }

        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        var returned = row.GetValue(_returnProperty) == ReturnPress.Released;
        row.ClearValue(_returnProperty);

        switch (e.Key)
        {
            case Key.E when e.KeyModifiers == command:
                e.Handled = Begin(row);
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, row):
                if (returned)
                {
                    WaitForRelease(row);
                    e.Handled = true;
                    Begin(row);
                }
                else if (Copies(row) is { } copies)
                {
                    WaitForRelease(row);
                    row.SetValue(_returnProperty, ReturnPress.Held);
                    e.Handled = true;
                    copies.Copy();
                }

                break;

            case Key.R when e.KeyModifiers == command:
                if (Eye(row) is { } eye)
                {
                    WaitForRelease(row, Key.R);
                    eye.Toggle();
                    e.Handled = true;
                }

                break;

            case Key.Delete or Key.Back when e.KeyModifiers == KeyModifiers.None && GetDelete(row) is { } delete:
                var part = GetPart(row);

                if (delete.CanExecute(part))
                {
                    delete.Execute(part);
                    e.Handled = true;
                }

                break;

            default:
                break;
        }
    }
}
