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
    /// <summary>What Windows calls the window of Windows Hello's prompt.</summary>
    internal const string PromptWindowClass = "Credential Dialog Xaml Host";

    private const uint _foregroundChanged = 0x0003;
    private const uint _notKeypastes = 0x0002;

    private delegate void ForegroundChanged(nint hook, uint happened, nint window, int part, int child, uint thread, uint time);

    // Windows can hand over a key it queued before another window came in front, but says at once which one that is; a Linux desktop may never say.
    public bool KeysProveIt => OperatingSystem.IsLinux();

    public void Show(Window card, Action<nint> cameInFront)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(cameInFront);

        card.Show();
        Follow(card, cameInFront);
        Take(card);
    }

    // Windows shows it without activating it; an X11 window manager is told the window wants no focus as it appears, and may give it anyway.
    public void ShowAside(Window card, Action<nint> cameInFront)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(cameInFront);

        card.ShowActivated = false;
        card.Show();
        Follow(card, cameInFront);
    }

    private static void Follow(Window card, Action<nint> cameInFront)
    {
        if (OperatingSystem.IsWindows())
        {
            // A click tells a card Windows refused the keyboard nothing beforehand, since it counts as active already, so each app is noted as it comes in front.
            // By the window Windows names, since a stall can hold this up until the card itself is in front.
            ForegroundChanged changed = (_, _, window, _, _, _, _) =>
            {
                if (AppOf(window) is { } app)
                {
                    cameInFront(app);
                }
            };
            var hook = SetWinEventHook(_foregroundChanged, _foregroundChanged, 0, changed, 0, 0, _notKeypastes);
            card.Closed += (_, _) =>
            {
                _ = UnhookWinEvent(hook);
                GC.KeepAlive(changed);
            };
        }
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

    public nint? InUse() => OperatingSystem.IsWindows() ? AppOf(GetForegroundWindow()) : 0;

    // By what the window is and not by when it is up, since Windows can say so late, and keypaste's own window can ask for Windows Hello too.
    private static nint? AppOf(nint window)
    {
        var name = new char[64];

        if (name.AsSpan(0, GetClassName(window, name, name.Length)).SequenceEqual(PromptWindowClass))
        {
            return null;
        }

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

    // Calls back on the thread that asked, through its message queue.
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWinEventHook(uint first, uint last, nint module, ForegroundChanged changed, uint process, uint thread, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassName(nint hWnd, [Out] char[] name, int length);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out int lpdwProcessId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);
}
