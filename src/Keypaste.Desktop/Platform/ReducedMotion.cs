using System.Runtime.InteropServices;

namespace Keypaste.Desktop.Platform;

/// <summary>Whether the system asks apps to reduce motion, read each time it is asked so a change in the system's settings holds at once: macOS's Reduce motion, Windows's Show animations off.</summary>
/// <remarks>Linux has no one setting every desktop shares, so it reads as not asked.</remarks>
internal static class ReducedMotion
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const uint _getClientAreaAnimation = 0x1042;

    /// <summary>Whether motion should give way to an instant change.</summary>
    internal static bool IsAsked => Pretended ?? Read();

    /// <summary>An answer that stands in for the system's, as drawn tests set it so every frame holds still.</summary>
    internal static bool? Pretended { get; set; }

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
