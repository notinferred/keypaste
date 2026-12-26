using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Styling;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The window controls Avalonia draws over the title bar on Windows and Linux, which the headless platform never asks for: each call asks the
/// window's host for the title bar those systems ask for, through Avalonia's internals, so an upgrade that renames them fails here.
/// </summary>
internal static class DrawnDecorations
{
    /// <summary>Draws the caption buttons over <paramref name="window"/>'s title bar, as tall as the bar at <paramref name="zoom"/>, and returns the host they sit in.</summary>
    internal static Visual Show(Window window, double zoom, WindowState state = WindowState.Normal)
    {
        var host = (Visual)typeof(TopLevel).GetProperty("TopLevelHost", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var update = host.GetType().GetMethod("UpdateDrawnDecorations", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var titleBar = Enum.Parse(Nullable.GetUnderlyingType(update.GetParameters()[0].ParameterType)!, "TitleBar");
        update.Invoke(host, [titleBar, state, (ControlTheme?)null]);

        var decorations = (WindowDrawnDecorations)host.GetType().GetProperty("Decorations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
        typeof(WindowDrawnDecorations).GetProperty("TitleBarHeightOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(decorations, Keypaste.Desktop.Views.Shell.WindowChrome.TitleBarHeight * zoom);

        SayInOwnTitleBar(window, true);
        WindowInput.Drain();
        return host;
    }

    /// <summary>Tells <paramref name="window"/> whether its controls are over keypaste's own title bar, which the platform answers and the headless one always denies.</summary>
    internal static void SayInOwnTitleBar(Window window, bool isIn) =>
        typeof(Window).GetProperty(nameof(Window.IsExtendedIntoWindowDecorations))!.SetValue(window, isIn);
}
