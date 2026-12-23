using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Keypaste.Desktop.Platform;

/// <summary>macOS's sleep notice from IOKit, which waits for this app's answer, and the notice the login window posts as the screen locks.</summary>
/// <remarks>
/// macOS waits up to 30 seconds for the answer, which may come from any thread once the notice has been taken. Apple documents no notice for the
/// screen lock; <c>com.apple.screenIsLocked</c> is the one macOS posts to every app that listens for it.
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed class MacSystemAway : ISystemAway
{
    /// <summary>The notice macOS posts to every app as its screen locks.</summary>
    internal const string ScreenLockedNotice = "com.apple.screenIsLocked";

    private const string _ioKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string _coreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint _canSystemSleep = 0xE0000270;
    private const uint _systemWillSleep = 0xE0000280;
    private const uint _utf8 = 0x08000100;

    /// <summary>How long the answer waits for the lock, inside the 30 seconds macOS waits for the answer.</summary>
    internal static readonly TimeSpan HoldsSleepFor = TimeSpan.FromSeconds(20);

    // AppKit holds an app's distributed notices back while it is not in front, which is when a screen locks.
    private const nint _deliverImmediately = 4;

    private readonly string _notice;

    // Held here so the collector leaves them alone while the system holds their function pointers.
    private readonly PowerProc _onPower;
    private readonly NoticeProc _onNotice;

    private uint _power;
    private uint _notifier;
    private IntPtr _port;
    private IntPtr _center;
    private bool _started;

    /// <param name="notice">The notice that says the screen locked; a test's own name, so no test posts the system's.</param>
    internal MacSystemAway(string notice = ScreenLockedNotice)
    {
        ArgumentException.ThrowIfNullOrEmpty(notice);

        _notice = notice;
        _onPower = OnPower;
        _onNotice = OnNotice;
    }

    public bool TellsSleep => !_started || _power != 0;

    public bool TellsScreenLock => !_started || _center != IntPtr.Zero;

    public event Func<Task>? Sleeping;

    public event Action? ScreenLocked;

    public void Start()
    {
        _started = true;
        _power = IORegisterForSystemPower(IntPtr.Zero, out _port, Marshal.GetFunctionPointerForDelegate(_onPower), out _notifier);

        if (_power != 0)
        {
            CFRunLoopAddSource(CFRunLoopGetMain(), IONotificationPortGetRunLoopSource(_port), CommonModes());
        }

        _center = CFNotificationCenterGetDistributedCenter();

        if (_center != IntPtr.Zero)
        {
            var name = CFStringCreateWithCString(IntPtr.Zero, Encoding.UTF8.GetBytes(_notice + "\0"), _utf8);
            CFNotificationCenterAddObserver(_center, Observer, Marshal.GetFunctionPointerForDelegate(_onNotice), name, IntPtr.Zero, _deliverImmediately);
            CFRelease(name);
        }
    }

    public void Dispose()
    {
        if (_center != IntPtr.Zero)
        {
            CFNotificationCenterRemoveEveryObserver(_center, Observer);
            _center = IntPtr.Zero;
        }

        if (_power != 0)
        {
            CFRunLoopRemoveSource(CFRunLoopGetMain(), IONotificationPortGetRunLoopSource(_port), CommonModes());
            _ = IODeregisterForSystemPower(ref _notifier);
            _ = IOServiceClose(_power);
            IONotificationPortDestroy(_port);
            _power = 0;
        }
    }

    /// <summary>What the system's power message calls for: a lock before a sleep it announces, and no objection to one it asks about.</summary>
    /// <param name="message">The message.</param>
    /// <param name="allow">Lets the computer sleep.</param>
    /// <returns>Completes once the message is answered.</returns>
    internal Task AnswerAsync(uint message, Action allow) => message switch
    {
        _systemWillSleep => BeforeSleep.FinishAsync(Sleeping, HoldsSleepFor, allow),
        _canSystemSleep => BeforeSleep.FinishAsync(null, HoldsSleepFor, allow),
        _ => Task.CompletedTask,
    };

    private IntPtr Observer => Marshal.GetFunctionPointerForDelegate(_onNotice);

    private static IntPtr CommonModes() =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(_coreFoundation), "kCFRunLoopCommonModes"));

    private void OnPower(IntPtr context, uint service, uint message, IntPtr argument) =>
        _ = AnswerAsync(message, () => _ = IOAllowPowerChange(_power, argument));

    private void OnNotice(IntPtr center, IntPtr observer, IntPtr name, IntPtr sender, IntPtr info) => ScreenLocked?.Invoke();

    private delegate void PowerProc(IntPtr context, uint service, uint message, IntPtr argument);

    private delegate void NoticeProc(IntPtr center, IntPtr observer, IntPtr name, IntPtr sender, IntPtr info);

    [DllImport(_ioKit)]
    private static extern uint IORegisterForSystemPower(IntPtr context, out IntPtr port, IntPtr callback, out uint notifier);

    [DllImport(_ioKit)]
    private static extern int IODeregisterForSystemPower(ref uint notifier);

    [DllImport(_ioKit)]
    private static extern int IOAllowPowerChange(uint power, nint notification);

    [DllImport(_ioKit)]
    private static extern int IOServiceClose(uint connection);

    [DllImport(_ioKit)]
    private static extern IntPtr IONotificationPortGetRunLoopSource(IntPtr port);

    [DllImport(_ioKit)]
    private static extern void IONotificationPortDestroy(IntPtr port);

    [DllImport(_coreFoundation)]
    private static extern IntPtr CFRunLoopGetMain();

    [DllImport(_coreFoundation)]
    private static extern void CFRunLoopAddSource(IntPtr loop, IntPtr source, IntPtr mode);

    [DllImport(_coreFoundation)]
    private static extern void CFRunLoopRemoveSource(IntPtr loop, IntPtr source, IntPtr mode);

    [DllImport(_coreFoundation)]
    private static extern IntPtr CFNotificationCenterGetDistributedCenter();

    [DllImport(_coreFoundation)]
    private static extern void CFNotificationCenterAddObserver(IntPtr center, IntPtr observer, IntPtr callback, IntPtr name, IntPtr sender, nint suspension);

    [DllImport(_coreFoundation)]
    private static extern void CFNotificationCenterRemoveEveryObserver(IntPtr center, IntPtr observer);

    [DllImport(_coreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, byte[] text, uint encoding);

    [DllImport(_coreFoundation)]
    private static extern void CFRelease(IntPtr reference);
}
