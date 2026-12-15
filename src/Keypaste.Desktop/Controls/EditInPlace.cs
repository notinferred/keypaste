using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A row whose value a single click edits in place, and the editor that takes its place.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="EditProperty"/> on a row runs with <see cref="PartProperty"/> on a click that is not a drag and lands on no button, on
/// ⌘E (Ctrl+E elsewhere), and on a second Return: the first Return on a row copies its value, as its hint says, and the second edits it.
/// The Delete key, Backspace on a Mac, runs <see cref="DeleteProperty"/> on a row that is not being edited.
/// </para>
/// <para>
/// <see cref="IsEditorProperty"/> marks the editor: when it turns on, the editor's first input takes the keyboard, so the click that started
/// the edit can type at once.
/// </para>
/// </remarks>
internal sealed class EditInPlace : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> EditProperty =
        AvaloniaProperty.RegisterAttached<EditInPlace, Control, ICommand?>("Edit");

    public static readonly AttachedProperty<object?> PartProperty =
        AvaloniaProperty.RegisterAttached<EditInPlace, Control, object?>("Part");

    public static readonly AttachedProperty<ICommand?> DeleteProperty =
        AvaloniaProperty.RegisterAttached<EditInPlace, Control, ICommand?>("Delete");

    public static readonly AttachedProperty<bool> IsEditorProperty =
        AvaloniaProperty.RegisterAttached<EditInPlace, Control, bool>("IsEditor");

    /// <summary>Marks the input an editor's keyboard goes to first, such as a new field's name; otherwise its first input takes it.</summary>
    public static readonly AttachedProperty<bool> TakesFocusProperty =
        AvaloniaProperty.RegisterAttached<EditInPlace, Control, bool>("TakesFocus");

    private static readonly AttachedProperty<Point?> _pressedAtProperty =
        AvaloniaProperty.RegisterAttached<EditInPlace, Control, Point?>("PressedAt");

    private static readonly AttachedProperty<bool> _returnedProperty =
        AvaloniaProperty.RegisterAttached<EditInPlace, Control, bool>("Returned");

    // A press that moves further than this before it is released is a drag, such as selecting text, not a click.
    private const double _clickSlop = 4;

    static EditInPlace()
    {
        EditProperty.Changed.AddClassHandler<Control>(Listen);
        DeleteProperty.Changed.AddClassHandler<Control>(Listen);
        IsEditorProperty.Changed.AddClassHandler<Control>(OnIsEditorChanged);
    }

    private EditInPlace()
    {
    }

    public static ICommand? GetEdit(Control control) => control.GetValue(EditProperty);

    public static void SetEdit(Control control, ICommand? value) => control.SetValue(EditProperty, value);

    public static object? GetPart(Control control) => control.GetValue(PartProperty);

    public static void SetPart(Control control, object? value) => control.SetValue(PartProperty, value);

    public static ICommand? GetDelete(Control control) => control.GetValue(DeleteProperty);

    public static void SetDelete(Control control, ICommand? value) => control.SetValue(DeleteProperty, value);

    public static bool GetIsEditor(Control control) => control.GetValue(IsEditorProperty);

    public static bool GetTakesFocus(Control control) => control.GetValue(TakesFocusProperty);

    public static void SetTakesFocus(Control control, bool value) => control.SetValue(TakesFocusProperty, value);

    public static void SetIsEditor(Control control, bool value) => control.SetValue(IsEditorProperty, value);

    /// <summary>Whether <paramref name="visual"/> lies inside an editor that is editing now, or a popup one opened.</summary>
    internal static bool IsInEditor(Visual? visual) =>
        visual is not null
        && (visual.GetSelfAndVisualAncestors().OfType<Control>().Any(control => GetIsEditor(control))
            || TopLevel.GetTopLevel(visual) is PopupRoot);

    /// <summary>Starts the row's edit, as a click or ⌘E does; for a test and for the menus.</summary>
    internal static bool Begin(Control row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var part = GetPart(row);

        if (GetEdit(row) is { } edit && edit.CanExecute(part))
        {
            edit.Execute(part);
            return true;
        }

        return false;
    }

    private static void Listen(Control row, AvaloniaPropertyChangedEventArgs change)
    {
        // The whole row answers a click, its empty room included, not only the text drawn in it.
        // Set beneath the styles, so the pointer's fill still shows.
        if (row is TemplatedControl { Background: null } surface)
        {
            surface.SetValue(TemplatedControl.BackgroundProperty, Avalonia.Media.Brushes.Transparent, Avalonia.Data.BindingPriority.Template);
        }

        row.RemoveHandler(InputElement.PointerPressedEvent, OnPressed);
        row.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        row.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
        row.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Bubble, handledEventsToo: true);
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
        foreach (var cell in row.GetVisualDescendants().OfType<CopyableValue>())
        {
            cell.KeyHints = shown;
        }
    }

    private static void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control row && e.GetCurrentPoint(row).Properties.IsLeftButtonPressed && e.ClickCount == 1)
        {
            row.SetValue(_pressedAtProperty, e.GetPosition(row));
        }
    }

    private static void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control row || row.GetValue(_pressedAtProperty) is not { } from)
        {
            return;
        }

        row.SetValue(_pressedAtProperty, null);
        var at = e.GetPosition(row);

        // A ⌘-click (Ctrl-click elsewhere) opens what the value names, as a link does, and is not an edit.
        var opens = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        if (e.InitialPressMouseButton != MouseButton.Left || Math.Abs(at.X - from.X) > _clickSlop || Math.Abs(at.Y - from.Y) > _clickSlop
            || e.KeyModifiers.HasFlag(opens) || e.Source is not Visual source || OnAControl(source, row))
        {
            return;
        }

        if (Begin(row))
        {
            e.Handled = true;
        }
    }

    // A click on the row's own buttons, such as Copy or Reveal, or inside its editor, is theirs.
    private static bool OnAControl(Visual source, Control row) =>
        source.GetSelfAndVisualAncestors().TakeWhile(visual => !ReferenceEquals(visual, row))
            .Any(visual => visual is Button or ToggleButton or TextBox or SecretEditor or CheckBox || (visual is Control control && GetIsEditor(control)));

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control row || IsInEditor(e.Source as Visual))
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
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && returned:
                e.Handled = Begin(row);
                break;

            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                row.SetValue(_returnedProperty, true);

                if (ReferenceEquals(e.Source, row) && row.GetVisualDescendants().OfType<CopyableValue>().FirstOrDefault(cell => cell.IsEffectivelyVisible) is { } copies)
                {
                    copies.Copy();
                    e.Handled = true;
                }

                break;

            case Key.R when e.KeyModifiers == command:
                if (row.GetVisualDescendants().OfType<RevealButton>().FirstOrDefault(eye => eye.IsEffectivelyVisible) is { } eye)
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

    private static void OnIsEditorChanged(Control editor, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.NewValue is not true)
        {
            return;
        }

        // Posted: the editor turns visible in the same change, and only a laid-out control takes focus.
        Dispatcher.UIThread.Post(
            () =>
            {
                var inputs = editor.GetSelfAndVisualDescendants().OfType<Control>()
                    .Where(input => input is TextBox or SecretEditor or AutoCompleteBox or CalendarDatePicker && input.IsEffectivelyVisible && input.IsEffectivelyEnabled)
                    .ToList();

                if (GetIsEditor(editor) && (inputs.FirstOrDefault(GetTakesFocus) ?? inputs.FirstOrDefault()) is { } first)
                {
                    first.Focus(NavigationMethod.Pointer);

                    // The click lands the caret at the value's end with nothing selected, so a key adds to the value rather than replacing it.
                    if ((first as TextBox ?? first.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()) is { } box)
                    {
                        box.ClearSelection();
                        box.CaretIndex = box.Text?.Length ?? 0;
                    }
                }
            },
            DispatcherPriority.Loaded);
    }
}
