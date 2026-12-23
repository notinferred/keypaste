using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Desktop.Platform;

/// <summary>Windows's suspend notice and its session's lock notice, sent to a window of keypaste's own.</summary>
/// <remarks>
/// Windows gives an app about two seconds after the suspend notice and waits for no answer. It sends none before a
/// suspend forced by a critically low battery; the notice then comes as the computer resumes.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class WindowsSystemAway : ISystemAway
{
    private const uint _powerBroadcast = 0x0218;
    private const uint _sessionChange = 0x02B1;
    private const nint _suspend = 0x4;
    private const nint _resumeAutomatic = 0x12;
    private const nint _sessionLock = 0x7;
    private const uint _toAWindow = 0;
    private const uint _thisSession = 0;

    private WindowsMessageWindow? _window;
    private IntPtr _power;
    private bool _session;
    private bool _started;

    public bool TellsSleep => !_started || _power != IntPtr.Zero;

    public bool TellsScreenLock => !_started || _session;

    /// <summary>The window the notices reach, once started.</summary>
    internal IntPtr Window => _window?.Handle ?? IntPtr.Zero;

    public event Action? Sleeping;

    public event Action? ScreenLocked;

    public void Start()
    {
        _started = true;
        _window = WindowsMessageWindow.TryMake(hearsBroadcasts: true, Took);

        if (_window is { Handle: var handle })
        {
            _power = RegisterSuspendResumeNotification(handle, _toAWindow);
            _session = WTSRegisterSessionNotification(handle, _thisSession);
        }
    }

    public void Dispose()
    {
        if (_power != IntPtr.Zero)
        {
            _ = UnregisterSuspendResumeNotification(_power);
            _power = IntPtr.Zero;
        }

        if (_session)
        {
            _ = WTSUnRegisterSessionNotification(Window);
            _session = false;
        }

        _window?.Dispose();
        _window = null;
    }

    private bool Took(uint message, nint what)
    {
        // A resume locks too, so a suspend whose notice Windows never sent still leaves the vaults locked.
        if (message == _powerBroadcast && what is _suspend or _resumeAutomatic)
        {
            Sleeping?.Invoke();
        }
        else if (message == _sessionChange && what == _sessionLock)
        {
            ScreenLocked?.Invoke();
        }

        return false;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr RegisterSuspendResumeNotification(IntPtr recipient, uint flags);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterSuspendResumeNotification(IntPtr registration);

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr window, uint flags);

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
}
