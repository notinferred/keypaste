using System.Runtime.InteropServices;

namespace Keypaste.Core.Login;

/// <summary>What macOS says of the app's own login item, as <c>SMAppService.status</c> reports it.</summary>
public enum MacLoginStatus
{
    /// <summary>The service could not be asked, such as outside an app bundle or on a macOS without it.</summary>
    Unavailable = -1,

    /// <summary>Registered before, and not now.</summary>
    NotRegistered = 0,

    /// <summary>Registered and allowed: the app opens at login.</summary>
    Enabled = 1,

    /// <summary>Registered, and waiting for the person's yes in System Settings' Login Items.</summary>
    RequiresApproval = 2,

    /// <summary>macOS knows no login item of this app, as before its first registration.</summary>
    NotFound = 3,
}

/// <summary>macOS's login item for the running app bundle, which macOS keeps by the bundle's identity rather than its path.</summary>
public interface IMacAppService
{
    /// <summary>Gets what macOS says of the login item now.</summary>
    MacLoginStatus Status { get; }

    /// <summary>Registers the app to open at login.</summary>
    /// <returns><see langword="false"/> when macOS refused, as it does for an unsigned build.</returns>
    bool Register();

    /// <summary>Unregisters it.</summary>
    /// <returns><see langword="false"/> when macOS refused.</returns>
    bool Unregister();
}

/// <summary><c>SMAppService.mainApp</c> from ServiceManagement, called through the Objective-C runtime.</summary>
/// <remarks>macOS 13 added it; the app needs macOS 15. Only a signed app bundle can register.</remarks>
public sealed class MainAppService : IMacAppService
{
    private const string _objc = "/usr/lib/libobjc.A.dylib";
    private const string _serviceManagement = "/System/Library/Frameworks/ServiceManagement.framework/ServiceManagement";

    /// <inheritdoc/>
    public MacLoginStatus Status => Ask(
        service => (MacLoginStatus)(int)SendForInteger(service, Selector("status\0"u8.ToArray())) is var status && Enum.IsDefined(status) ? status : MacLoginStatus.Unavailable,
        MacLoginStatus.Unavailable);

    /// <inheritdoc/>
    public bool Register() => Ask(service => SendForBool(service, Selector("registerAndReturnError:\0"u8.ToArray()), out _) != 0, false);

    /// <inheritdoc/>
    public bool Unregister() => Ask(service => SendForBool(service, Selector("unregisterAndReturnError:\0"u8.ToArray()), out _) != 0, false);

    // Every object the calls return is autoreleased, so each call drains its own pool.
    private static T Ask<T>(Func<nint, T> call, T unavailable)
    {
        if (!OperatingSystem.IsMacOS() || !NativeLibrary.TryLoad(_serviceManagement, out _))
        {
            return unavailable;
        }

        var pool = AutoreleasePoolPush();

        try
        {
            var type = GetClass("SMAppService\0"u8.ToArray());
            var service = type == 0 ? 0 : Send(type, Selector("mainAppService\0"u8.ToArray()));

            return service == 0 ? unavailable : call(service);
        }
        finally
        {
            AutoreleasePoolPop(pool);
        }
    }

    [DllImport(_objc, EntryPoint = "objc_getClass")]
    private static extern nint GetClass(byte[] name);

    [DllImport(_objc, EntryPoint = "sel_registerName")]
    private static extern nint Selector(byte[] name);

    [DllImport(_objc, EntryPoint = "objc_autoreleasePoolPush")]
    private static extern nint AutoreleasePoolPush();

    [DllImport(_objc, EntryPoint = "objc_autoreleasePoolPop")]
    private static extern void AutoreleasePoolPop(nint pool);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern nint SendForInteger(nint receiver, nint selector);

    [DllImport(_objc, EntryPoint = "objc_msgSend")]
    private static extern byte SendForBool(nint receiver, nint selector, out nint error);
}
