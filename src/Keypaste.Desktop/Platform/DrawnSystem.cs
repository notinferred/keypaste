namespace Keypaste.Desktop.Platform;

/// <summary>The system the app draws itself for, which the title bar and every written shortcut follow.</summary>
internal static class DrawnSystem
{
    /// <summary>The one it runs on, or the one a drawing of another system's window names.</summary>
    internal static DesktopSystem Current { get; set; } =
        OperatingSystem.IsMacOS() ? DesktopSystem.MacOS : OperatingSystem.IsWindows() ? DesktopSystem.Windows : DesktopSystem.Linux;

    /// <summary>Whether it is macOS, whose shortcuts use ⌘ where Windows and Linux use Ctrl.</summary>
    internal static bool IsMac => Current == DesktopSystem.MacOS;
}
