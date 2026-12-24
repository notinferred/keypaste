using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>
/// Makes the app's main window in a copy of this test process, never shows it, and prints where macOS's buttons are after each change. AppKit makes
/// windows only on a process's first thread, which a test never has, and this runs there before the test runner starts.
/// </summary>
internal static class UnshownMacWindow
{
    /// <summary>The variable that makes a copy of this process print the window and end, instead of running tests.</summary>
    internal const string Variable = "KEYPASTE_TESTS_UNSHOWN_MAC_WINDOW";

    private const string _objc = "/usr/lib/libobjc.A.dylib";

    /// <summary>Where the buttons are after a step: each one's left edge and middle from the window's top left corner, close first.</summary>
    internal sealed record Reading(string Step, double WindowWidth, double Zoom, double ButtonWidth, double[] Left, double[] Middle);

    [ModuleInitializer]
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable(Variable) is null)
        {
            return;
        }

        _ = Desktop.Program.BuildAvaloniaApp()
            .With(new MacOSPlatformOptions { ShowInDock = false, DisableDefaultApplicationMenuItems = true })
            .SetupWithoutStarting();

        var window = new MainWindow();
        var native = window.TryGetPlatformHandle()!.Handle;

        Read("made", window, native);
        Resize(native, 1300, 860);
        Read("resized", window, native);
        InterfaceZoom.Set(200);
        Read("text at 200%", window, native);
        Resize(native, 1000, 700);
        Read("text at 200%, resized", window, native);
        InterfaceZoom.Set(100);
        Read("text back at 100%", window, native);
        window.FlowDirection = FlowDirection.RightToLeft;
        Read("right to left", window, native);
        Resize(native, 1200, 800);
        Read("right to left, resized", window, native);

        Environment.Exit(0);
    }

    private static void Read(string step, MainWindow window, nint native)
    {
        _ = Send(native, Selector("layoutIfNeeded"));
        var frame = Rect(native, "frame");
        var buttons = Enumerable.Range(0, 3)
            .Select(kind => Send(native, Selector("standardWindowButton:"), kind))
            .Select(button => (Frame: Rect(button, "frame"), Bar: Rect(Send(button, Selector("superview")), "frame"), Holder: Rect(Send(Send(button, Selector("superview")), Selector("superview")), "frame")))
            .Select(each => (Left: each.Holder.X + each.Bar.X + each.Frame.X, Middle: frame.Height - (each.Holder.Y + each.Bar.Y + each.Frame.Y + (each.Frame.Height / 2)), each.Frame.Width))
            .ToList();

        Console.WriteLine(JsonSerializer.Serialize(new Reading(step, frame.Width, InterfaceZoom.Factor, buttons[0].Width, [.. buttons.Select(button => button.Left)], [.. buttons.Select(button => button.Middle)])));
        GC.KeepAlive(window);
    }

    private static void Resize(nint native, double width, double height) =>
        SetFrame(native, Selector("setFrame:display:"), new MacWindowButtons.CgRect(0, 0, width, height), 0);

    private static MacWindowButtons.CgRect Rect(nint receiver, string name)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return SendForRect(receiver, Selector(name));
        }

        SendForRectStret(out var rect, receiver, Selector(name));
        return rect;
    }

    private static nint Selector(string name) => RegisterName(System.Text.Encoding.UTF8.GetBytes(name + '\0'));

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern nint RegisterName(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void SetFrame(nint receiver, nint selector, MacWindowButtons.CgRect frame, nint display);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern MacWindowButtons.CgRect SendForRect(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendForRectStret(out MacWindowButtons.CgRect rect, nint receiver, nint selector);
}
