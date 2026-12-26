using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Says a line once through its window's hidden live text, so what a control draws, such as a countdown, stays quiet.
/// Never give it a secret: the line reaches the automation tree.
/// </summary>
internal sealed class Announcer : AvaloniaObject
{
    public static readonly AttachedProperty<string?> SaysProperty =
        AvaloniaProperty.RegisterAttached<Announcer, Control, string?>("Says");

    private static readonly AttachedProperty<int> _turnProperty =
        AvaloniaProperty.RegisterAttached<Announcer, Control, int>("Turn");

    // Two reports can say the same thing. Keep the last speaker without retaining the control or its vault.
    private static readonly AttachedProperty<WeakReference<Control>?> _speakerProperty =
        AvaloniaProperty.RegisterAttached<Announcer, TextBlock, WeakReference<Control>?>("Speaker");

    static Announcer()
    {
        SaysProperty.Changed.AddClassHandler<Control>((control, _) => Queue(control));
        Visual.IsVisibleProperty.Changed.AddClassHandler<Control>((control, change) =>
        {
            if (change.NewValue is true)
            {
                Queue(control);
            }
        });
    }

    private Announcer()
    {
    }

    public static string? GetSays(Control control) => control.GetValue(SaysProperty);

    public static void SetSays(Control control, string? value) => control.SetValue(SaysProperty, value);

    /// <summary>Empties the window's live text, so a line said for a form that has gone is not read again.</summary>
    internal static void Clear(Visual visual)
    {
        if (LiveText(visual) is { } live)
        {
            live.ClearValue(_speakerProperty);
            live.Text = string.Empty;
        }
    }

    // A report may leave while another announcement has already taken its place.
    internal static void ClearReport(Control report, Visual? window = null)
    {
        if (LiveText(window ?? report) is { } live
            && live.GetValue(_speakerProperty)?.TryGetTarget(out var speaker) == true && ReferenceEquals(report, speaker))
        {
            live.ClearValue(_speakerProperty);
            live.Text = string.Empty;
        }
    }

    private static TextBlock? LiveText(Visual visual) =>
        (visual as TopLevel ?? TopLevel.GetTopLevel(visual))?.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Classes.Contains("live"));

    // Later than layout: a row's binding and its window's opening both arrive before its window has live text to change.
    private static void Queue(Control control)
    {
        if (string.IsNullOrWhiteSpace(GetSays(control)))
        {
            return;
        }

        // Only its latest turn speaks: a line built before it shows would otherwise be said before a notice already up, which then replaced it.
        var turn = control.GetValue(_turnProperty) + 1;
        control.SetValue(_turnProperty, turn);
        Dispatcher.UIThread.Post(() => Say(control, turn), DispatcherPriority.Loaded);
    }

    private static void Say(Control control, int turn)
    {
        var line = GetSays(control);

        if (control.GetValue(_turnProperty) != turn || string.IsNullOrWhiteSpace(line) || !control.IsEffectivelyVisible || LiveText(control) is not { } live)
        {
            return;
        }

        // A screen reader hears a change, so the same refusal twice takes a change between.
        if (live.Text == line)
        {
            live.Text = string.Empty;
        }

        live.SetValue(_speakerProperty, new WeakReference<Control>(control));
        live.Text = line;
    }
}
