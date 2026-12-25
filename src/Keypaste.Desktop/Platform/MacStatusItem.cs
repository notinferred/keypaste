using System.Runtime.InteropServices;
using Avalonia;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Finds keypaste's own menu bar icon on macOS, where Avalonia's tray icon gives no position: the icon is drawn in a
/// status bar window that belongs to this app, so its frame is read from the app's own window list.
/// </summary>
internal static class MacStatusItem
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";

    /// <summary>The icon's frame on the desktop in points, its origin top-left of the main screen as Avalonia counts it, or null when there is none.</summary>
    /// <param name="mainScreenHeight">The main screen's height in points, which turns AppKit's bottom-up origin into a top-down one.</param>
    /// <returns>The frame, or null off macOS or without a menu bar icon.</returns>
    internal static Rect? Frame(double mainScreenHeight)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        try
        {
            var app = Send(GetClass("NSApplication\0"u8.ToArray()), Selector("sharedApplication\0"u8.ToArray()));
            var windows = app == IntPtr.Zero ? IntPtr.Zero : Send(app, Selector("windows\0"u8.ToArray()));

            if (windows == IntPtr.Zero)
            {
                return null;
            }

            var count = (long)Send(windows, Selector("count\0"u8.ToArray()));

            for (nint index = 0; index < count; index++)
            {
                var window = SendIndex(windows, Selector("objectAtIndex:\0"u8.ToArray()), index);

                if (!IsStatusBar(window))
                {
                    continue;
                }

                var frame = FrameOf(window, Selector("frame\0"u8.ToArray()));
                return frame.Width <= 0 ? null : new Rect(frame.X, mainScreenHeight - frame.Y - frame.Height, frame.Width, frame.Height);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            // The corner under the menu bar stands in for the icon.
        }

        return null;
    }

    // Asked by kind, since AppKit can put a class of its own on a window, to observe it.
    internal static bool IsStatusBar(IntPtr window) =>
        window != IntPtr.Zero && GetClass("NSStatusBarWindow\0"u8.ToArray()) is var kind && kind != IntPtr.Zero
        && (byte)SendIndex(window, Selector("isKindOfClass:\0"u8.ToArray()), kind) != 0;

    private static CgRect FrameOf(IntPtr receiver, IntPtr selector)
    {
        // A 32-byte struct comes back in registers on Apple silicon and through the stret entry on Intel.
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return SendRect(receiver, selector);
        }

        SendRectStret(out var frame, receiver, selector);
        return frame;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CgRect(double X, double Y, double Width, double Height);

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendIndex(IntPtr receiver, IntPtr selector, nint index);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern CgRect SendRect(IntPtr receiver, IntPtr selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend_stret")]
    private static extern void SendRectStret(out CgRect frame, IntPtr receiver, IntPtr selector);
}
