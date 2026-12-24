using System.Runtime.InteropServices;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Brings the app forward on macOS by having the system open the running copy again, as a second open from Finder does. macOS refuses an app
/// that asks for the front itself while a password box has the keyboard, so its window would open behind a browser and what is typed next
/// would land in the page.
/// </summary>
internal static class MacForward
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";

    /// <summary>Asks macOS to open this copy again. Where it isn't running from an app bundle there is nothing to open, and macOS would show its folder in Finder.</summary>
    /// <returns>Whether macOS was asked; it then sends the app its reopen message.</returns>
    internal static bool Come()
    {
        var bundle = Send(Class("NSBundle"), Selector("mainBundle"));
        var address = Send(bundle, Selector("bundleURL"));

        if (address == 0 || !IsApp(bundle, address))
        {
            return false;
        }

        var how = Send(Class("NSWorkspaceOpenConfiguration"), Selector("configuration"));
        Set(how, "setActivates:", true);
        Set(how, "setCreatesNewApplicationInstance:", false);

        // Another installed copy never stands in for this one.
        Set(how, "setAllowsRunningApplicationSubstitution:", false);
        Set(how, "setAddsToRecentItems:", false);
        Send(Send(Class("NSWorkspace"), Selector("sharedWorkspace")), Selector("openApplicationAtURL:configuration:completionHandler:"), address, how, 0);
        return true;
    }

    private static bool IsApp(nint bundle, nint address) =>
        Send(bundle, Selector("bundleIdentifier")) != 0
        && Marshal.PtrToStringUTF8(Send(Send(address, Selector("pathExtension")), Selector("UTF8String"))) == "app";

    private static void Set(nint how, string setting, bool value) => Send(how, Selector(setting), value ? (byte)1 : (byte)0);

    [DllImport(_objc, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Class(string name);

    [DllImport(_objc, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Selector(string name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, byte argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, nint first, nint second, nint third);
}
