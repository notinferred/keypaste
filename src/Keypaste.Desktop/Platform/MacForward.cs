using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Brings the app forward on macOS by having the system open the running copy again, as a second open from Finder does. macOS refuses an app
/// that asks for the front itself while a password box has the keyboard, so its window would open behind a browser and what is typed next
/// would land in the page.
/// </summary>
internal static class MacForward
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const string _carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";

    // Long enough for macOS to bring the app forward, which takes up to 0.3 seconds.
    private static readonly TimeSpan _comesWithin = TimeSpan.FromSeconds(1);

    // Held here so the collector leaves it alone while the system holds its function pointer.
    private static readonly OpenedProc _onOpened = OnOpened;
    private static readonly Lazy<nint> _opened = new(() => MacBlock.Of(Marshal.GetFunctionPointerForDelegate(_onOpened)));
    private static Action? _refused;

    /// <summary>Asks macOS to open this copy again. Where it isn't running from an app bundle there is nothing to open, and macOS would show its folder in Finder.</summary>
    /// <param name="refused">Called on any thread if macOS answers that it did not, so no reopen message comes.</param>
    /// <returns>Whether macOS was asked to open it; it then sends the app its reopen message.</returns>
    internal static bool Come(Action refused)
    {
        var bundle = Send(Class("NSBundle"), Selector("mainBundle"));
        var address = Send(bundle, Selector("bundleURL"));

        if (address == 0 || !IsApp(bundle, address))
        {
            return false;
        }

        // An opening names the bundle and not the process, so beside a second start, or a copy with another home, macOS may open that one.
        if (Copies(bundle) > 1)
        {
            ComeWithSecureInput();
            return false;
        }

        var how = Send(Class("NSWorkspaceOpenConfiguration"), Selector("configuration"));
        Set(how, "setActivates:", true);
        Set(how, "setCreatesNewApplicationInstance:", false);

        // Another installed copy never stands in for this one.
        Set(how, "setAllowsRunningApplicationSubstitution:", false);
        Set(how, "setAddsToRecentItems:", false);
        _refused = refused;
        Send(Send(Class("NSWorkspace"), Selector("sharedWorkspace")), Selector("openApplicationAtURL:configuration:completionHandler:"), address, how, _opened.Value);
        return true;
    }

    private static nint Copies(nint bundle) =>
        Send(Send(Class("NSRunningApplication"), Selector("runningApplicationsWithBundleIdentifier:"), Send(bundle, Selector("bundleIdentifier"))), Selector("count"));

    // macOS grants the front over a password box to an app that has secure input on itself, which goes off again once it has come.
    private static void ComeWithSecureInput()
    {
        if (EnableSecureEventInput() != 0)
        {
            return;
        }

        DispatcherTimer.RunOnce(() => _ = DisableSecureEventInput(), _comesWithin);
        Send(Send(Class("NSApplication"), Selector("sharedApplication")), Selector("activateIgnoringOtherApps:"), (byte)1);
    }

    private static void OnOpened(nint block, nint app, nint error)
    {
        if (error != 0)
        {
            _refused?.Invoke();
        }
    }

    private static bool IsApp(nint bundle, nint address) =>
        Send(bundle, Selector("bundleIdentifier")) != 0
        && Marshal.PtrToStringUTF8(Send(Send(address, Selector("pathExtension")), Selector("UTF8String"))) == "app";

    private static void Set(nint how, string setting, bool value) => Send(how, Selector(setting), value ? (byte)1 : (byte)0);

    private delegate void OpenedProc(nint block, nint app, nint error);

    [DllImport(_objc, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Class(string name);

    [DllImport(_objc, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Selector(string name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, byte argument);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern void Send(nint receiver, nint selector, nint first, nint second, nint third);

    [DllImport(_carbon)]
    private static extern int EnableSecureEventInput();

    [DllImport(_carbon)]
    private static extern int DisableSecureEventInput();
}
