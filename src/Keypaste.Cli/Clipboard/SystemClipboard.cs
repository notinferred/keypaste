using Keypaste.Cli.Prompting;

namespace Keypaste.Cli.Clipboard;

/// <summary>The clipboard of the computer keypaste runs on.</summary>
internal static class SystemClipboard
{
    /// <summary>Windows's and macOS's through their own calls, Linux's through whichever clipboard tool is installed.</summary>
    internal static IClipboard ForThisComputer(IEnvironmentProbe environment)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsClipboard(new Win32Clipboard());
        }

        return OperatingSystem.IsMacOS() ? new MacClipboard() : new LinuxClipboard(new SystemClipboardTools(), environment);
    }
}
