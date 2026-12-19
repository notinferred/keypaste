using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>
/// macOS's open panel for a <c>.env</c>, showing hidden files: every <c>.env</c> is a dot-file, which the panel Avalonia opens
/// hides with no option to show it. A folder can be chosen too, for the files it holds.
/// </summary>
/// <remarks>Run on the main thread, as AppKit requires, which is the UI thread the app runs on.</remarks>
[SupportedOSPlatform("macos")]
internal static class MacDotEnvPanel
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const nint _ok = 1;

    /// <summary>Asks for a <c>.env</c> or the folder holding one, opening in <paramref name="startIn"/> when it is there; null when cancelled.</summary>
    internal static string? Pick(string title, string? startIn)
    {
        var panel = Configure(title, startIn);

        if (panel == IntPtr.Zero || SendInteger(panel, Sel("runModal")) != _ok)
        {
            return null;
        }

        var url = Send(Send(panel, Sel("URLs")), Sel("firstObject"));
        var path = url == IntPtr.Zero ? IntPtr.Zero : Send(Send(url, Sel("path")), Sel("UTF8String"));
        return path == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(path);
    }

    /// <summary>The panel, set to show hidden files, take a file or a folder, and open in <paramref name="startIn"/>; zero when AppKit is not loaded.</summary>
    internal static IntPtr Configure(string title, string? startIn)
    {
        var panel = Send(Class("NSOpenPanel"), Sel("openPanel"));

        if (panel == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        SendFlag(panel, Sel("setShowsHiddenFiles:"), true);
        SendFlag(panel, Sel("setCanChooseFiles:"), true);
        SendFlag(panel, Sel("setCanChooseDirectories:"), true);
        SendFlag(panel, Sel("setAllowsMultipleSelection:"), false);
        _ = Send(panel, Sel("setMessage:"), Text(title));

        if (startIn is not null && Directory.Exists(startIn))
        {
            _ = Send(panel, Sel("setDirectoryURL:"), Send(Class("NSURL"), Sel("fileURLWithPath:"), Text(startIn)));
        }

        return panel;
    }

    /// <summary>Whether the panel shows hidden files, for a check on this platform.</summary>
    internal static bool ShowsHiddenFiles(IntPtr panel) => SendByte(panel, Sel("showsHiddenFiles")) != 0;

    /// <summary>The folder the panel opens in, or null.</summary>
    internal static string? DirectoryOf(IntPtr panel)
    {
        var url = Send(panel, Sel("directoryURL"));
        var path = url == IntPtr.Zero ? IntPtr.Zero : Send(Send(url, Sel("path")), Sel("UTF8String"));
        return path == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(path);
    }

    private static IntPtr Text(string text)
    {
        var bytes = Marshal.StringToCoTaskMemUTF8(text);

        try
        {
            return Send(Class("NSString"), Sel("stringWithUTF8String:"), bytes);
        }
        finally
        {
            Marshal.FreeCoTaskMem(bytes);
        }
    }

    private static IntPtr Class(string name) => GetClass(System.Text.Encoding.UTF8.GetBytes(name + "\0"));

    private static IntPtr Sel(string name) => Selector(System.Text.Encoding.UTF8.GetBytes(name + "\0"));

    private static void SendFlag(IntPtr receiver, IntPtr selector, bool value) => SendByteArgument(receiver, selector, value ? (byte)1 : (byte)0);

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint SendInteger(IntPtr receiver, IntPtr selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern byte SendByte(IntPtr receiver, IntPtr selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void SendByteArgument(IntPtr receiver, IntPtr selector, byte argument);
}
