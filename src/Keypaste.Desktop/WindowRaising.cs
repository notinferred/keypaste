using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Keypaste.Desktop;

/// <summary>
/// Brings a window in front of the others without making it the one that takes the keyboard, so a request to a locked vault puts
/// keypaste's unlock in view while the person's typing still lands where it was: AppKit's <c>orderFrontRegardless</c>, Windows's
/// <c>SetWindowPos</c> with no activation, X11's <c>XRaiseWindow</c>, which a window manager may still refuse.
/// </summary>
internal static class WindowRaising
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const nint _topmost = -1;
    private const nint _notTopmost = -2;
    private const uint _keepPlaceSizeAndFocus = 0x0001 | 0x0002 | 0x0010;
    private const int _showWithoutActivating = 4;

    /// <summary>Raises the window where the platform can, leaving the keyboard where it is.</summary>
    internal static void RaiseWithoutFocus(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.TryGetPlatformHandle() is not { } handle)
        {
            return;
        }

        if (OperatingSystem.IsMacOS() && handle.HandleDescriptor == "NSWindow")
        {
            _ = Send(handle.Handle, Selector("orderFrontRegardless\0"u8.ToArray()));
        }
        else if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
        {
            if (IsIconic(handle.Handle))
            {
                _ = ShowWindow(handle.Handle, _showWithoutActivating);
            }

            // Above every window and then back among the ordinary ones: a plain move to the top is refused while another app is in front.
            _ = SetWindowPos(handle.Handle, _topmost, 0, 0, 0, 0, _keepPlaceSizeAndFocus);
            _ = SetWindowPos(handle.Handle, _notTopmost, 0, 0, 0, 0, _keepPlaceSizeAndFocus);
        }
        else if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID")
        {
            var display = XOpenDisplay(0);

            if (display == 0)
            {
                return;
            }

            _ = XRaiseWindow(display, handle.Handle);
            _ = XFlush(display);
            _ = XCloseDisplay(display);
        }
    }

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("libX11.so.6")]
    private static extern nint XOpenDisplay(nint name);

    [DllImport("libX11.so.6")]
    private static extern int XRaiseWindow(nint display, nint window);

    [DllImport("libX11.so.6")]
    private static extern int XFlush(nint display);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(nint display);
}
