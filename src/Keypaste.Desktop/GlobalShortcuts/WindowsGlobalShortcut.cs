using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.GlobalShortcuts;

/// <summary>A system-wide chord through Windows's <c>RegisterHotKey</c>, on a message-only window of its own.</summary>
/// <remarks>
/// The window is made on the UI thread, whose message loop Avalonia runs, so <c>WM_HOTKEY</c> reaches it there. Windows
/// refuses a chord another program registered, and lets the program a hot key reaches take the foreground.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class WindowsGlobalShortcut : IGlobalShortcut
{
    private const int _id = 1;
    private const uint _hotKeyMessage = 0x0312;
    private const uint _alt = 0x1;
    private const uint _control = 0x2;
    private const uint _shift = 0x4;
    private const uint _noRepeat = 0x4000;
    private const uint _keyK = 0x4B;
    private const uint _keySpace = 0x20;

    private WindowsMessageWindow? _window;
    private bool _registered;

    public string? Unavailable => null;

    /// <summary>The message-only window the hot key is registered to, once one has been.</summary>
    internal IntPtr Window => _window?.Handle ?? IntPtr.Zero;

    public event EventHandler? Pressed;

    public bool TryRegister(GlobalChord chord)
    {
        ArgumentNullException.ThrowIfNull(chord);

        Unregister();

        _window ??= WindowsMessageWindow.TryMake(hearsBroadcasts: false, Took);

        if (_window is null)
        {
            return false;
        }

        _registered = RegisterHotKey(Window, _id, Modifiers(chord.Modifiers) | _noRepeat, chord.Key == ChordKey.K ? _keyK : _keySpace);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered)
        {
            _ = UnregisterHotKey(Window, _id);
            _registered = false;
        }
    }

    public void Dispose()
    {
        Unregister();

        _window?.Dispose();
        _window = null;
    }

    private bool Took(uint message, nint which)
    {
        if (message != _hotKeyMessage || which != _id)
        {
            return false;
        }

        Pressed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static uint Modifiers(ChordModifiers modifiers) =>
        (modifiers.HasFlag(ChordModifiers.Alt) ? _alt : 0)
        | (modifiers.HasFlag(ChordModifiers.Control) ? _control : 0)
        | (modifiers.HasFlag(ChordModifiers.Shift) ? _shift : 0);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
