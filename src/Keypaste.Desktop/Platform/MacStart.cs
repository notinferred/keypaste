using System.Runtime.InteropServices;

namespace Keypaste.Desktop.Platform;

/// <summary>What started the app, as far as the system says.</summary>
internal enum StartedBy
{
    /// <summary>The system said nothing, as for a program run without its app bundle.</summary>
    Unknown,

    /// <summary>A person's or a script's open.</summary>
    Open,

    /// <summary>The login, through Open at login.</summary>
    Login,
}

/// <summary>
/// Tells a start at login from any other on macOS. Its login items start an app with no arguments, so only the event macOS starts it with
/// says so, and that can be read only while macOS says the start has finished.
/// </summary>
internal static class MacStart
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const string _coreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint _utf8 = 0x08000100;

    // Apple's own four letters: keyAEPropData and keyAELaunchedAsLogInItem.
    internal const uint StartDetail = 0x70726474;
    internal const uint StartedAsLoginItem = 0x6C676974;

    // Held here so the collector leaves it alone while the system holds its function pointer.
    private static readonly NoticeProc _onStarted = OnStarted;
    private static Action<StartedBy>? _tell;

    /// <summary>Says once, on the UI thread and as the run loop starts, what started the app.</summary>
    /// <param name="tell">Takes the answer.</param>
    internal static void Follow(Action<StartedBy> tell)
    {
        _tell = tell;
        var name = CFStringCreateWithCString(0, "NSApplicationDidFinishLaunchingNotification\0"u8.ToArray(), _utf8);
        CFNotificationCenterAddObserver(CFNotificationCenterGetLocalCenter(), Observer, Observer, name, 0, 0);
        CFRelease(name);
    }

    /// <summary>What the event the app is answering says started it.</summary>
    /// <param name="started">The Apple event, or 0 for none.</param>
    internal static StartedBy Read(nint started)
    {
        if (started == 0)
        {
            return StartedBy.Unknown;
        }

        var detail = Send(started, Selector("paramDescriptorForKeyword:"), StartDetail);
        return detail != 0 && (uint)Send(detail, Selector("enumCodeValue")) == StartedAsLoginItem ? StartedBy.Login : StartedBy.Open;
    }

    private static nint Observer => Marshal.GetFunctionPointerForDelegate(_onStarted);

    private static void OnStarted(nint center, nint observer, nint name, nint sender, nint info)
    {
        CFNotificationCenterRemoveEveryObserver(center, Observer);
        var events = Send(Class("NSAppleEventManager"), Selector("sharedAppleEventManager"));
        _tell?.Invoke(Read(Send(events, Selector("currentAppleEvent"))));
        _tell = null;
    }

    private delegate void NoticeProc(nint center, nint observer, nint name, nint sender, nint info);

    [DllImport(_objc, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Class(string name);

    [DllImport(_objc, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint Selector(string name);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, uint keyword);

    [DllImport(_coreFoundation)]
    private static extern nint CFNotificationCenterGetLocalCenter();

    [DllImport(_coreFoundation)]
    private static extern void CFNotificationCenterAddObserver(nint center, nint observer, nint callback, nint name, nint sender, nint suspension);

    [DllImport(_coreFoundation)]
    private static extern void CFNotificationCenterRemoveEveryObserver(nint center, nint observer);

    [DllImport(_coreFoundation)]
    private static extern nint CFStringCreateWithCString(nint allocator, byte[] text, uint encoding);

    [DllImport(_coreFoundation)]
    private static extern void CFRelease(nint reference);
}
