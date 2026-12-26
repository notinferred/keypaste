using System.Runtime.InteropServices;

namespace Keypaste.Desktop.Platform;

/// <summary>Whether macOS's menu bar runs a command for a key held down: it matches a chord before the window sees the key, and again at each repeat.</summary>
internal static class MacMenuKeys
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const nint _keyDown = 10;

    internal static Func<bool> IsRepeat { get; set; } = ReadIsRepeat;

    // AppKit raises an exception when an event that is no key press is asked whether it repeats.
    internal static bool ReadIsRepeat()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }

        var app = Send(Class("NSApplication\0"u8.ToArray()), Selector("sharedApplication\0"u8.ToArray()));
        var current = Send(app, Selector("currentEvent\0"u8.ToArray()));
        return current != 0
            && Send(current, Selector("type\0"u8.ToArray())) == _keyDown
            && SendBool(current, Selector("isARepeat\0"u8.ToArray()));
    }

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern nint Class(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern nint Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(nint receiver, nint selector);
}
