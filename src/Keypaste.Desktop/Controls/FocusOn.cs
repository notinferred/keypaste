using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Keypaste.Desktop.Controls;

/// <summary>Gives a control the keyboard each time a view model's request count goes up, such as Add variable asking for the paste row.</summary>
internal sealed class FocusOn : AvaloniaObject
{
    public static readonly AttachedProperty<int> RequestsProperty =
        AvaloniaProperty.RegisterAttached<FocusOn, InputElement, int>("Requests");

    static FocusOn() => RequestsProperty.Changed.AddClassHandler<InputElement>(OnRequested);

    private FocusOn()
    {
    }

    public static int GetRequests(InputElement element) => element.GetValue(RequestsProperty);

    public static void SetRequests(InputElement element, int value) => element.SetValue(RequestsProperty, value);

    private static void OnRequested(InputElement element, AvaloniaPropertyChangedEventArgs change)
    {
        // The first value is the binding arriving, not a request.
        if (change.OldValue is not int before || change.NewValue is not int after || after <= before)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (element.IsEffectivelyVisible)
                {
                    (element as Control)?.BringIntoView();
                    element.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Loaded);
    }
}
