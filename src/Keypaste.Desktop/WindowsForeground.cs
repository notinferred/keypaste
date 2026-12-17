using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Desktop;

/// <summary>Lets the running app bring its window to the front for a start the person made, and says which window is in front.</summary>
/// <remarks>
/// Windows gives the foreground only to the process the person last used, which is the second start,
/// not the app it asks to show its window.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class WindowsForeground
{
    private const int _anyProcess = -1;

    /// <summary>Passes this process's right to the foreground on to any process, as <c>ASFW_ANY</c> does.</summary>
    internal static void LetAnyProcessTakeIt() => _ = AllowSetForegroundWindow(_anyProcess);

    /// <summary>Passes this process's right to the foreground on to one process.</summary>
    internal static void LetProcessTakeIt(int processId) => _ = AllowSetForegroundWindow(processId);

    /// <summary>The window the system has in front now, which no cached activation of Avalonia's stands in for.</summary>
    internal static IntPtr Window() => GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();
}
