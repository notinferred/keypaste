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
/// <remarks>A click never edits: it selects, as text does everywhere, and Edit is the header's button or a key.</remarks>
internal sealed class RowKeys : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> EditProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, ICommand?>("Edit");

    /// <summary>What <see cref="DeleteProperty"/> runs with, such as the field row itself.</summary>
    public static readonly AttachedProperty<object?> PartProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, object?>("Part");

    public static readonly AttachedProperty<ICommand?> DeleteProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, ICommand?>("Delete");

    private static readonly AttachedProperty<bool> _returnedProperty =
        AvaloniaProperty.RegisterAttached<RowKeys, Control, bool>("Returned");

    static RowKeys()
    {
        EditProperty.Changed.AddClassHandler<Control>(Listen);
        DeleteProperty.Changed.AddClassHandler<Control>(Listen);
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
        row.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        row.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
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
            row.SetValue(_returnedProperty, false);
            ShowKeys(row, false);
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
        var returned = row.GetValue(_returnedProperty);
        row.SetValue(_returnedProperty, false);

        switch (e.Key)
        {
            case Key.E when e.KeyModifiers == command:
                e.Handled = Begin(row);
                break;

            // Return copies, as the row's hint says; Return again straight after edits.
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, row) && returned:
                e.Handled = Begin(row);
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.None && ReferenceEquals(e.Source, row):
                row.SetValue(_returnedProperty, true);

                if (row.GetVisualDescendants().OfType<CopyableValue>().FirstOrDefault(cell => cell.IsEffectivelyVisible) is { } copies)
                {
                    copies.Copy();
                    e.Handled = true;
                }

                break;

            case Key.R when e.KeyModifiers == command:
                if (row.GetVisualDescendants().OfType<RevealButton>().FirstOrDefault(eye => eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled) is { } eye)
                {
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
