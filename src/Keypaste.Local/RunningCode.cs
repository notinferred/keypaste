using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Local;

/// <summary>Whether a running process runs a given program's code, rather than whether that program's file is where the process was started from.</summary>
/// <remarks>A process can put another file in its own place once it runs, so its path alone says nothing of its code.</remarks>
public static class RunningCode
{
    private const int _codeHash = 5;
    private const int _codeHashBytes = 20;

    /// <summary>Whether <paramref name="peer"/> runs the program that <paramref name="holds"/> knows by its file.</summary>
    /// <param name="peer">The process on the other end of a pipe.</param>
    /// <param name="files">The program's own files, against which macOS compares the code the system holds the process running.</param>
    /// <param name="holds">Whether a file is the program, for the systems where the process's file can be held still.</param>
    /// <returns>Whether it does; false whenever it can't be told.</returns>
    public static bool Is(PipePeer peer, IReadOnlyList<string> files, Func<string, bool> holds)
    {
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(holds);

        try
        {
            if (peer is not { Pid: { } pid, Path: { } path })
            {
                return false;
            }

            if (OperatingSystem.IsMacOS())
            {
                return peer.Token is { } token && IsOneOf(files, HashOf(pid, token));
            }

            if (OperatingSystem.IsLinux())
            {
                // The system's own link to the code that runs, whatever stands at its path now.
                return holds(FormattableString.Invariant($"/proc/{pid}/exe"));
            }

            // Held against being renamed or replaced, and still the process's own once held.
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return string.Equals(SystemProcessTree.Instance.Read(pid)?.Path, path, StringComparison.Ordinal) && holds(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    [SupportedOSPlatform("macos")]
    private static bool IsOneOf(IReadOnlyList<string> files, byte[]? running)
    {
        foreach (var file in files)
        {
            if (running is not null && MacCodeSignatures.HashOf(file) is { } known && known.AsSpan().SequenceEqual(running))
            {
                return true;
            }
        }

        return false;
    }

    [SupportedOSPlatform("macos")]
    private static byte[]? HashOf(int pid, MacAuditToken token)
    {
        var hash = new byte[_codeHashBytes];
        return csops_audittoken(pid, _codeHash, hash, (nuint)hash.Length, ref token) == 0 ? hash : null;
    }

    [DllImport("libc", EntryPoint = "csops_audittoken", SetLastError = true)]
    private static extern int csops_audittoken(int pid, uint operation, [Out] byte[] data, nuint size, ref MacAuditToken token);
}
