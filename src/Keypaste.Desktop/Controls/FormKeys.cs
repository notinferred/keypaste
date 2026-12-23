using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Keypaste.Desktop.Controls;

/// <summary>What Return and Escape do inside a form: its confirm, never a danger one, and its Cancel, which first asks when the form holds a draft.</summary>
internal sealed class FormKeys : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> ConfirmProperty =
        AvaloniaProperty.RegisterAttached<FormKeys, Control, ICommand?>("Confirm");

    public static readonly AttachedProperty<ICommand?> CancelProperty =
        AvaloniaProperty.RegisterAttached<FormKeys, Control, ICommand?>("Cancel");

    public static readonly AttachedProperty<Func<string?>?> DraftProperty =
        AvaloniaProperty.RegisterAttached<FormKeys, Control, Func<string?>?>("Draft");

    /// <summary>Raised from a form whose Cancel finds a draft, for whatever holds it to ask whether to discard it; unhandled, the form cancels at once.</summary>
    public static readonly RoutedEvent<DiscardAskedEventArgs> DiscardAskedEvent =
        RoutedEvent.Register<FormKeys, DiscardAskedEventArgs>("DiscardAsked", RoutingStrategies.Bubble);

    static FormKeys()
    {
        ConfirmProperty.Changed.AddClassHandler<Control>(Listen);
        CancelProperty.Changed.AddClassHandler<Control>(Listen);
    }

    private FormKeys()
    {
    }

    public static ICommand? GetConfirm(Control control) => control.GetValue(ConfirmProperty);

    public static void SetConfirm(Control control, ICommand? value) => control.SetValue(ConfirmProperty, value);

    public static ICommand? GetCancel(Control control) => control.GetValue(CancelProperty);

    public static void SetCancel(Control control, ICommand? value) => control.SetValue(CancelProperty, value);

    public static Func<string?>? GetDraft(Control control) => control.GetValue(DraftProperty);

    public static void SetDraft(Control control, Func<string?>? value) => control.SetValue(DraftProperty, value);

    private static void Listen(Control form, AvaloniaPropertyChangedEventArgs change)
    {
        // Removed first because Confirm and Cancel each arrive here, and one form answers a key once.
        form.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        form.AddHandler(InputElement.KeyDownEvent, OnKeyDown);
        form.RemoveHandler(InputElement.KeyDownEvent, OnReturnInChoice);
        form.AddHandler(InputElement.KeyDownEvent, OnReturnInChoice, RoutingStrategies.Tunnel);
    }

    // A closed dropdown would take Return to open itself and a box to tick or untick itself, so each does only while the form cannot yet be confirmed.
    private static void OnReturnInChoice(object? sender, KeyEventArgs e)
    {
        if (sender is Control form && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None
            && e.Source is ComboBox { IsDropDownOpen: false } or CheckBox
            && GetConfirm(form) is { } confirm && confirm.CanExecute(null))
        {
            confirm.Execute(null);
            e.Handled = true;
        }
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control form || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when e.Source is not TextBox { AcceptsReturn: true } && GetConfirm(form) is { } confirm && confirm.CanExecute(null):
                confirm.Execute(null);
                e.Handled = true;
                break;

            case Key.Escape when GetCancel(form) is { } cancel && cancel.CanExecute(null):
                Cancel(form, cancel);
                e.Handled = true;
                break;

            default:
                break;
        }
    }

    private static void Cancel(Control form, ICommand cancel)
    {
        if (GetDraft(form)?.Invoke() is { } draft)
        {
            var asked = new DiscardAskedEventArgs(draft, () => cancel.Execute(null));
            form.RaiseEvent(asked);

            if (asked.Handled)
            {
                return;
            }
        }

        cancel.Execute(null);
    }
}

/// <summary>A form's draft, and the Cancel that discards it, for whoever asks the person first.</summary>
internal sealed class DiscardAskedEventArgs(string draft, Action discard) : RoutedEventArgs(FormKeys.DiscardAskedEvent)
{
    /// <summary>What the form holds, as the question names it.</summary>
    internal string Draft { get; } = draft;

    /// <summary>The form's Cancel, to run once the person chose to discard.</summary>
    internal Action Discard { get; } = discard;
}
