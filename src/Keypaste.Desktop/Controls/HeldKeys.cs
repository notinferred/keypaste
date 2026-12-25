using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Keypaste.Desktop.Controls;

/// <summary>The keys that answer, act or close and are down in a window now, so one that has done its work does no more as it repeats.</summary>
internal sealed class HeldKeys : AvaloniaObject
{
    private static readonly AttachedProperty<HashSet<Key>?> _downProperty =
        AvaloniaProperty.RegisterAttached<HeldKeys, Window, HashSet<Key>?>("Down");

    private static readonly AttachedProperty<HashSet<Key>?> _answeredProperty =
        AvaloniaProperty.RegisterAttached<HeldKeys, Window, HashSet<Key>?>("Answered");

    static HeldKeys()
    {
        // On every element, since a menu's keys never pass through the window it opened over.
        InputElement.KeyDownEvent.AddClassHandler<InputElement>(NoteDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.KeyUpEvent.AddClassHandler<InputElement>(NoteUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A key let go in another window sends its release there.
        WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            window.ClearValue(_downProperty);
            window.ClearValue(_answeredProperty);
        });
    }

    private HeldKeys()
    {
    }

    /// <summary>Starts to note keys, before the first press that anything asks about.</summary>
    internal static void Track() => RuntimeHelpers.RunClassConstructor(typeof(HeldKeys).TypeHandle);

    /// <summary>The keys down in the window of <paramref name="part"/>, wherever they were pressed.</summary>
    internal static IReadOnlyCollection<Key> In(Visual part) => Holder(part)?.GetValue(_downProperty)?.ToArray() ?? [];

    /// <summary>Has each key down in the window of <paramref name="part"/> do nothing more there until it is let go.</summary>
    internal static void HaveAnswered(Visual part)
    {
        if (TopLevel.GetTopLevel(part) is Window window && In(part) is { Count: > 0 } down)
        {
            window.SetValue(_answeredProperty, [.. down]);
        }
    }

    private static void NoteDown(InputElement element, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space or Key.Delete or Key.Back or Key.Escape) || Holder(element) is not { } window)
        {
            return;
        }

        if (window.GetValue(_answeredProperty)?.Contains(e.Key) == true)
        {
            e.Handled = true;
        }

        if (ReferenceEquals(element, e.Source))
        {
            if (window.GetValue(_downProperty) is not { } down)
            {
                window.SetValue(_downProperty, down = []);
            }

            down.Add(e.Key);
        }
    }

    private static void NoteUp(InputElement element, KeyEventArgs e)
    {
        if (ReferenceEquals(element, e.Source) && Holder(element) is { } window)
        {
            window.GetValue(_downProperty)?.Remove(e.Key);
            window.GetValue(_answeredProperty)?.Remove(e.Key);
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
}
