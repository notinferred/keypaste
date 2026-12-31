using System.Globalization;
using System.Runtime.Versioning;

namespace Keypaste.Local;

/// <summary>Linux's reading of who is on the other end of a pipe, which it lists for each process and never says of the pipe itself.</summary>
[SupportedOSPlatform("linux")]
internal static class LinuxPeers
{
    private const int _writes = 3;

    /// <summary>The one process that holds the writing end of the pipe this process reads as its standard input, or null when it is no pipe, or none or several do.</summary>
    internal static int? OfPipe()
    {
        if (TargetOf("/proc/self/fd/0") is not { } pipe || !pipe.StartsWith("pipe:[", StringComparison.Ordinal))
        {
            return null;
        }

        int? writer = null;

        foreach (var process in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(process), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || !Holds(pid, pipe))
            {
                continue;
            }

            if (writer is not null)
            {
                return null;
            }

            writer = pid;
        }

        return writer;
    }

    private static bool Holds(int pid, string pipe)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(FormattableString.Invariant($"/proc/{pid}/fd"))
                .Any(entry => string.Equals(TargetOf(entry), pipe, StringComparison.Ordinal) && IsWritten(pid, Path.GetFileName(entry)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another user's process, or one that has just ended.
            return false;
        }
    }

    // The flags are in octal, and the lowest two bits say whether it reads, writes or does both.
    private static bool IsWritten(int pid, string descriptor) =>
        File.ReadLines(FormattableString.Invariant($"/proc/{pid}/fdinfo/{descriptor}")).FirstOrDefault(line => line.StartsWith("flags:", StringComparison.Ordinal)) is { } flags
        && (Convert.ToInt32(flags["flags:".Length..].Trim(), 8) & _writes) != 0;

    private static string? TargetOf(string link)
    {
        try
        {
            return new FileInfo(link).LinkTarget;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
