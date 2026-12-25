using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// How far the notices and toasts floating over the content reach up from the content's foot, inherited by everything in the content. Each
/// outermost scroller that scrolls up and down adds that much margin under what it scrolls, so its last row can scroll clear of
/// them while the scroller keeps its whole height, its rows still drawn under them, and nothing in view moves. What a scroller
/// brings into view, such as a form's button, it brings above them.
/// </summary>
internal sealed class ToastClearance : AvaloniaObject
{
    public static readonly AttachedProperty<double> FootProperty =
        AvaloniaProperty.RegisterAttached<ToastClearance, Control, double>("Foot", inherits: true);

    // What this class last added to the margin of what a scroller scrolls, so a new clearance replaces it rather than adding to it.
    private static readonly AttachedProperty<double> _addedProperty =
        AvaloniaProperty.RegisterAttached<ToastClearance, Layoutable, double>("Added");

    static ToastClearance()
    {
        FootProperty.Changed.AddClassHandler<ScrollViewer>((viewer, _) => Apply(viewer));
        ContentControl.ContentProperty.Changed.AddClassHandler<ScrollViewer>((viewer, change) =>
        {
            if (change.OldValue is Layoutable old)
            {
                Give(old, 0);
            }

            Apply(viewer);
        });

        // What is brought into view lands above them too, not under them: the scroller is asked for the room beneath it as well.
        Control.RequestBringIntoViewEvent.AddClassHandler<Control>((scrolled, request) =>
        {
            if (scrolled.GetValue(_addedProperty) is var room and > 0 && request.TargetObject is not null)
            {
                var asked = request.TargetRect;
                request.TargetRect = asked.WithHeight(asked.Height + room);
            }
        });
    }

    private ToastClearance()
    {
    }

    public static double GetFoot(Control control) => control.GetValue(FootProperty);

    public static void SetFoot(Control control, double value) => control.SetValue(FootProperty, value);

    private static void Apply(ScrollViewer viewer)
    {
        // Inherited before it joins the window, it can't yet tell which scrollers hold it, so it decides once it has joined.
        if (TopLevel.GetTopLevel(viewer) is null)
        {
            viewer.AttachedToVisualTree -= OnJoined;
            viewer.AttachedToVisualTree += OnJoined;
            return;
        }

        // Only a scroller drawn inside what carries the clearance, never a menu's popup that inherits it; and of those, only the outermost
        // that scrolls up and down, since an inner one moves with it. The window's zoom frame holds the content and is not under them.
        // A text box's own scroller scrolls its text, not rows, so room under it would only make the box taller.
        var ancestors = viewer.GetVisualAncestors().ToList();
        var outermost = viewer.TemplatedParent is not TextBox
            && viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
            && ancestors.Any(holder => holder.IsSet(FootProperty))
            && !ancestors.OfType<ScrollViewer>().Any(outer => outer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && GetFoot(outer) > 0);

        if (viewer.Content is Layoutable scrolled)
        {
            Give(scrolled, outermost ? GetFoot(viewer) : 0);
        }
    }

    private static void OnJoined(object? sender, VisualTreeAttachmentEventArgs e)
    {
        var viewer = (ScrollViewer)sender!;
        viewer.AttachedToVisualTree -= OnJoined;
        Apply(viewer);
    }

    // On what the scroller scrolls, which no style of the scroller sets, so the room adds to that content's own margin.
    private static void Give(Layoutable scrolled, double room)
    {
        var added = scrolled.GetValue(_addedProperty);

        if (room.Equals(added))
        {
            return;
        }

        var margin = scrolled.Margin;
        scrolled.SetCurrentValue(Layoutable.MarginProperty, new Thickness(margin.Left, margin.Top, margin.Right, margin.Bottom - added + room));
        scrolled.SetValue(_addedProperty, room);
    }
}
