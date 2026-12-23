using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// The keyboard on Windows and Linux, which each asks for and may refuse. Windows gives the foreground only to a process it allows
/// (<c>SetForegroundWindow</c>), so the window in front is read back; an X11 window manager may refuse too, but tells a window it is active
/// only once it is, and puts back the window used before when one closes.
/// </summary>
internal sealed class SystemWindowKeyboard : IWindowKeyboard
{
    // Sent to a window a mouse, a touch or a pen is about to make active, while the window it leaves is still in front.
    private const uint _mouseActivate = 0x0021;
    private const uint _pointerActivate = 0x024B;

    // Windows can hand over a key it queued before another window came in front, but says at once which one that is; a Linux desktop may never say.
    public bool KeysProveIt => OperatingSystem.IsLinux();

    public void Show(Window card, Action beforeClickTakesIt)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(beforeClickTakesIt);

        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWndProcHookCallback(card, (nint _, uint message, nint _, nint _, ref bool _) =>
            {
                if (message is _mouseActivate or _pointerActivate)
                {
                    beforeClickTakesIt();
                }

                return 0;
            });
        }

        card.Show();
        Take(card);
    }

    public void Take(Window card)
    {
        ArgumentNullException.ThrowIfNull(card);
        card.Activate();
    }

    public bool Holds(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return window.IsActive
            && (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var handle } || GetForegroundWindow() == handle);
    }

    public nint InUse()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        var window = GetForegroundWindow();
        _ = GetWindowThreadProcessId(window, out var process);
        return process == Environment.ProcessId ? 0 : window;
    }

    // Allowed, since the card in front is keypaste's; a window since closed is refused and Windows picks the next.
    public void GiveBack(nint earlier)
    {
        if (OperatingSystem.IsWindows() && earlier != 0)
        {
            _ = SetForegroundWindow(earlier);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out int lpdwProcessId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);
}
