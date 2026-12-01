using System.Runtime.InteropServices;

namespace Keypaste.App;

/// <summary>Whether the system asks apps to reduce motion, read once at start: macOS's Reduce motion, Windows's Show animations off.</summary>
/// <remarks>Linux has no one setting every desktop shares, so it reads as not asked.</remarks>
internal static class ReducedMotion
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const uint _getClientAreaAnimation = 0x1042;

    private static readonly Lazy<bool> _asked = new(Read);

    /// <summary>Whether motion should give way to an instant change.</summary>
    internal static bool IsAsked => _asked.Value;

    private static bool Read()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var workspace = Send(GetClass("NSWorkspace\0"u8.ToArray()), Selector("sharedWorkspace\0"u8.ToArray()));
                return workspace != IntPtr.Zero && SendByte(workspace, Selector("accessibilityDisplayShouldReduceMotion\0"u8.ToArray())) != 0;
            }

            if (OperatingSystem.IsWindows())
            {
                return SystemParametersInfo(_getClientAreaAnimation, 0, out var animates, 0) && !animates;
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return false;
    }

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern byte SendByte(IntPtr receiver, IntPtr selector);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);
}
