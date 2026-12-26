using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Keypaste.Desktop.Platform;

/// <summary>Asks the system to show keypaste's icon for a minimized window in place of the picture it took of it. Linux desktops offer no such request.</summary>
internal static class MinimizedIcon
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";

    // DWMWA_FORCE_ICONIC_REPRESENTATION
    private const uint _forceIconic = 7;

    internal static void Show(Window window, bool icon)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.TryGetPlatformHandle() is not { Handle: not 0 } handle)
        {
            return;
        }

        if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
        {
            var value = icon ? 1 : 0;
            var refused = DwmSetWindowAttribute(handle.Handle, _forceIconic, ref value, sizeof(int));

            if (refused != 0)
            {
                Console.Error.WriteLine($"keypaste: Windows did not change a minimized window's preview: 0x{refused:x8}");
            }
        }
        else if (OperatingSystem.IsMacOS() && handle.HandleDescriptor == "NSWindow")
        {
            _ = Send(handle.Handle, Selector(Name("setMiniwindowImage:")), icon ? _macIcon.Value : 0);
        }
    }

    // keypaste's own copy of its icon: macOS can take most of a second to find the app's the first time, on the window's thread.
    private static readonly Lazy<nint> _macIcon = new(() =>
    {
        using var asset = AssetLoader.Open(new Uri("avares://keypaste-app/Assets/keypaste-256.png"));
        using var copy = new MemoryStream();
        asset.CopyTo(copy);
        var bytes = copy.ToArray();
        var data = Send(GetClass(Name("NSData")), Selector(Name("dataWithBytes:length:")), bytes, bytes.Length);
        return Send(Send(GetClass(Name("NSImage")), Selector(Name("alloc"))), Selector(Name("initWithData:")), data);
    });

    private static byte[] Name(string name) => Encoding.UTF8.GetBytes(name + '\0');

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, int size);

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern nint GetClass(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern nint Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, byte[] bytes, nint length);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);
}
