using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The system pointer a person sees over a point of a drawn window, read from what the platform would hit there.</summary>
internal static class Pointers
{
    internal const string Arrow = nameof(StandardCursorType.Arrow);
    internal const string Beam = nameof(StandardCursorType.Ibeam);
    internal const string Hand = nameof(StandardCursorType.Hand);

    /// <param name="window">The window, or the menu's own, that draws it.</param>
    /// <param name="control">What is pointed at.</param>
    /// <param name="at">Where on it, or null for its centre.</param>
    internal static string Over(TopLevel window, Control control, Point? at = null)
    {
        DrawnFrame.AssertDrawn(window);
        var point = control.TranslatePoint(at ?? new Rect(control.Bounds.Size).Center, window);
        Assert.NotNull(point);
        var hit = Assert.IsAssignableFrom<InputElement>(window.InputHitTest(point.Value));

        // No pointer of its own or inherited is the system's arrow.
        return hit.Cursor?.ToString() ?? Arrow;
    }
}
