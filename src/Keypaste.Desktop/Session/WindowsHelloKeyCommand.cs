using Keypaste.Core.Removal;

namespace Keypaste.Desktop.Session;

/// <summary>
/// The app's answer to <c>keypaste uninstall</c> about keypaste's Windows Hello key, without a window: the command reaches
/// the key through the app, the program that made it, since only the app's Windows build reaches Windows Hello.
/// </summary>
internal static class WindowsHelloKeyCommand
{
    /// <summary>Answers <see cref="WindowsHelloKeyThroughApp.Flag"/> when <paramref name="args"/> carry it.</summary>
    /// <param name="args">The process's arguments.</param>
    /// <param name="key">The key, or null where keypaste makes none, which is a key that is not there.</param>
    /// <param name="stderr">Where a failure says why.</param>
    /// <param name="exitCode">The exit code <see cref="WindowsHelloKeyThroughApp"/> reads, when the flag was there.</param>
    /// <returns>Whether the flag was there.</returns>
    internal static bool TryRun(string[] args, IWindowsHelloKey? key, TextWriter stderr, out int exitCode)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stderr);

        exitCode = KeyThroughApp.Failed;
        var at = Array.IndexOf(args, WindowsHelloKeyThroughApp.Flag);

        if (at < 0)
        {
            return false;
        }

        switch (at + 1 < args.Length ? args[at + 1] : null)
        {
            case KeyThroughApp.ReadAction:
                exitCode = Read(key, stderr);
                break;
            case KeyThroughApp.DeleteAction:
                exitCode = Delete(key, stderr);
                break;
            default:
                stderr.WriteLine($"{WindowsHelloKeyThroughApp.Flag} takes {KeyThroughApp.ReadAction} or {KeyThroughApp.DeleteAction}");
                break;
        }

        return true;
    }

    private static int Read(IWindowsHelloKey? key, TextWriter stderr)
    {
        var reading = key?.Read() ?? new WindowsHelloKeyReading(WindowsHelloKeyPresence.Absent);

        switch (reading.Presence)
        {
            case WindowsHelloKeyPresence.Present:
                return KeyThroughApp.PresentOrGone;
            case WindowsHelloKeyPresence.Absent:
                return KeyThroughApp.Absent;
            default:
                stderr.WriteLine(reading.Reason ?? "Windows did not say whether keypaste's key is there");
                return KeyThroughApp.Failed;
        }
    }

    private static int Delete(IWindowsHelloKey? key, TextWriter stderr)
    {
        if (key?.Delete() is not { } reason)
        {
            return KeyThroughApp.PresentOrGone;
        }

        stderr.WriteLine(reason);
        return KeyThroughApp.Failed;
    }
}
