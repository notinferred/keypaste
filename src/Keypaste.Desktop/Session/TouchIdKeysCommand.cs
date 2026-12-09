using Keypaste.Core.Removal;

namespace Keypaste.Desktop.Session;

/// <summary>
/// The app's answer to <c>keypaste uninstall</c> about the Touch ID keys a crash left, without a window: the command reaches them
/// through the app, since only the app's build reaches the keychain they are in.
/// </summary>
internal static class TouchIdKeysCommand
{
    /// <summary>Answers <see cref="TouchIdKeysThroughApp.Flag"/> when <paramref name="args"/> carry it.</summary>
    /// <param name="args">The process's arguments.</param>
    /// <param name="keys">The keys, or null where keypaste makes none, which is no key there.</param>
    /// <param name="stderr">Where a failure says why.</param>
    /// <param name="exitCode">The exit code <see cref="TouchIdKeysThroughApp"/> reads, when the flag was there.</param>
    /// <returns>Whether the flag was there.</returns>
    internal static bool TryRun(string[] args, ITouchIdKeys? keys, TextWriter stderr, out int exitCode)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stderr);

        exitCode = KeyThroughApp.Failed;
        var at = Array.IndexOf(args, TouchIdKeysThroughApp.Flag);

        if (at < 0)
        {
            return false;
        }

        switch (at + 1 < args.Length ? args[at + 1] : null)
        {
            case KeyThroughApp.ReadAction:
                exitCode = Read(keys, stderr);
                break;
            case KeyThroughApp.DeleteAction:
                exitCode = Delete(keys, stderr);
                break;
            default:
                stderr.WriteLine($"{TouchIdKeysThroughApp.Flag} takes {KeyThroughApp.ReadAction} or {KeyThroughApp.DeleteAction}");
                break;
        }

        return true;
    }

    private static int Read(ITouchIdKeys? keys, TextWriter stderr)
    {
        if (keys is null)
        {
            return KeyThroughApp.Absent;
        }

        if (keys.Any(out var reason))
        {
            return KeyThroughApp.PresentOrGone;
        }

        if (reason is null)
        {
            return KeyThroughApp.Absent;
        }

        stderr.WriteLine(reason);
        return KeyThroughApp.Failed;
    }

    private static int Delete(ITouchIdKeys? keys, TextWriter stderr)
    {
        if (keys?.DeleteAll() is not { } reason)
        {
            return KeyThroughApp.PresentOrGone;
        }

        stderr.WriteLine(reason);
        return KeyThroughApp.Failed;
    }
}
