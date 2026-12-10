using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Keypaste.Desktop;

/// <summary>
/// Sends a window behind the others without minimizing it, so the app the person was in is in front again and a minimize, which can
/// lock, never happens: Windows's <c>SetWindowPos</c> to the bottom of the order, X11's <c>XLowerWindow</c>. Nothing elsewhere.
/// </summary>
internal static class WindowLowering
{
    private const nint _bottom = 1;
    private const uint _keepPlaceSizeAndFocus = 0x0001 | 0x0002 | 0x0010;

    /// <summary>Lowers the window where the platform can.</summary>
    internal static void SendBehind(Window window)
    {
        if (window.TryGetPlatformHandle() is not { } handle)
        {
            return;
        }

        if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
        {
            _ = SetWindowPos(handle.Handle, _bottom, 0, 0, 0, 0, _keepPlaceSizeAndFocus);
        }
        else if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID")
        {
            var display = XOpenDisplay(0);

            if (display == 0)
            {
                return;
            }

            _ = XLowerWindow(display, handle.Handle);
            _ = XFlush(display);
            _ = XCloseDisplay(display);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("libX11.so.6")]
    private static extern nint XOpenDisplay(nint name);

    [DllImport("libX11.so.6")]
    private static extern int XLowerWindow(nint display, nint window);

    [DllImport("libX11.so.6")]
    private static extern int XFlush(nint display);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(nint display);
}
