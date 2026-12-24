using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>Gives a control the keyboard when a view model asks for it, such as Add variable asking for the paste row.</summary>
internal sealed class FocusOn : AvaloniaObject
{
    public static readonly AttachedProperty<FocusRequest?> RequestProperty =
        AvaloniaProperty.RegisterAttached<FocusOn, InputElement, FocusRequest?>("Request");

    static FocusOn() => RequestProperty.Changed.AddClassHandler<InputElement>(OnRequested);

    private FocusOn()
    {
    }

    public static FocusRequest? GetRequest(InputElement element) => element.GetValue(RequestProperty);

    public static void SetRequest(InputElement element, FocusRequest? value) => element.SetValue(RequestProperty, value);

    private static void OnRequested(InputElement element, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.NewValue is not FocusRequest request)
        {
            return;
        }

        Dispatcher.UIThread.Post(() => Answer(element, request), DispatcherPriority.Loaded);
    }

    private static void Answer(InputElement element, FocusRequest request)
    {
        // A row replaced since it was asked is off the screen, and leaves the request to the one drawn in its place.
        if (!element.IsEffectivelyVisible || TopLevel.GetTopLevel(element)?.FocusManager is not { } keyboard)
        {
            return;
        }

        // A control drawn again brings its old request, which takes the keyboard back only if nothing else has it.
        if (request.IsAnswered && keyboard.GetFocusedElement() is Control { IsEffectivelyVisible: true })
        {
            return;
        }

        (element as Control)?.BringIntoView();
        request.IsAnswered |= element.Focus(NavigationMethod.Tab);
    }
}
