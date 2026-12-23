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

    private static readonly AttachedProperty<Control?> _returnOwnerProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, Control?>("ReturnOwner");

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
        if (sender is Control row && ReferenceEquals(e.Source, row) && e.NavigationMethod != NavigationMethod.Pointer)
        {
            ShowKeys(row, true);
        }
    }

    private static void OnRowLeft(object? sender, RoutedEventArgs e)
    {
        if (sender is Control row)
        {
            row.ClearValue(_returnProperty);
            ShowKeys(row, false);
        }
    }

    private static void OnRebound(object? sender, EventArgs e)
    {
        if (sender is Control row)
        {
            row.ClearValue(_returnProperty);
        }
    }

    // The close button disappears on Return, so the opener must wait for release in both directions.
    internal static void ShareReturn(Control opener, Control close)
    {
        close.SetValue(_returnOwnerProperty, opener);
        close.AddHandler(InputElement.KeyDownEvent, OnClosingKey, RoutingStrategies.Tunnel);
        close.DetachedFromVisualTree += OnDetached;

        void OnClosingKey(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                WaitForRelease(opener);
            }
        }

        void OnDetached(object? sender, EventArgs e)
        {
            close.ClearValue(_returnOwnerProperty);
            close.RemoveHandler(InputElement.KeyDownEvent, OnClosingKey);
            close.DetachedFromVisualTree -= OnDetached;
        }
    }

    // A press can move focus to another row or to an editor that would take a repeat as Save.
    internal static void WaitForRelease(Control row, Key held = Key.Enter)
    {
        if (TopLevel.GetTopLevel(row) is not Window window)
        {
            return;
        }

        window.AddHandler(InputElement.KeyDownEvent, OnRepeat, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyUpEvent, OnRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.LostFocusEvent, OnFocusMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        window.Deactivated += Stop;
        row.DetachedFromVisualTree += Stop;

        void OnFocusMoved(object? sender, FocusChangedEventArgs e)
        {
            // A menu can take the release in a different window.
            if (e.NewFocusedElement is not Visual target)
            {
                return;
            }

            var paired = held == Key.Enter && ReferenceEquals((target as Control)?.GetValue(_returnOwnerProperty), row);
            if (TopLevel.GetTopLevel(target) != window || (!paired && target.FindAncestorOfType<FieldRow>(includeSelf: true) is null))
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
            window.RemoveHandler(InputElement.KeyDownEvent, OnRepeat);
            window.RemoveHandler(InputElement.KeyUpEvent, OnRelease);
            window.RemoveHandler(InputElement.LostFocusEvent, OnFocusMoved);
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
                else if (row.GetVisualDescendants().OfType<CopyableValue>().FirstOrDefault(cell => cell.IsEffectivelyVisible) is { } copies)
                {
                    WaitForRelease(row);
                    row.SetValue(_returnProperty, ReturnPress.Held);
                    e.Handled = true;
                    copies.Copy();
                }

                break;

            case Key.R when e.KeyModifiers == command:
                if (row.GetVisualDescendants().OfType<RevealButton>().FirstOrDefault(eye => eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled) is { } eye)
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
