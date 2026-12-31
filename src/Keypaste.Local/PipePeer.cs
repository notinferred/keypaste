using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Local;

/// <summary>The program on the other end of a pipe, as far as the system says.</summary>
/// <remarks>
/// <para>
/// The process id is the operating system's: <c>GetNamedPipeClientProcessId</c> on Windows, and on the Unix
/// socket .NET's pipe is built on, <c>SO_PEERCRED</c> on Linux. There the path is read from that id afterwards,
/// so a process that exits and has its id reused in between is misnamed. macOS gives the socket's audit token,
/// <c>LOCAL_PEERTOKEN</c>, which the path and signature are read through, so a reused id names nothing.
/// </para>
/// <para>
/// <c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>NativeSignals</c> gives: every
/// signature is blittable, and the generator would need unsafe code project-wide.
/// </para>
/// </remarks>
/// <param name="Pid">Its process id, or null.</param>
/// <param name="Path">Its executable, or null.</param>
/// <param name="Token">On macOS, its audit token; null elsewhere or when it could not be read.</param>
public sealed record PipePeer(int? Pid, string? Path, MacAuditToken? Token)
{
    private const int _solSocket = 1;
    private const int _soPeerCredentials = 17;
    private const uint _queryLimitedInformation = 0x1000;

    /// <summary>The program connected to <paramref name="pipe"/>; never throws.</summary>
    /// <param name="pipe">A connected server end.</param>
    /// <returns>What could be read of it.</returns>
    public static PipePeer Of(NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);

        int? pid = null;
        string? path = null;
        MacAuditToken? token = null;

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                token = MacPeers.OfSocket((int)pipe.SafePipeHandle.DangerousGetHandle());

                if (token is { } peer)
                {
                    pid = MacPeers.PidOf(peer);
                    path = MacPeers.PathOf(peer);
                }
            }
            else
            {
                pid = PidOf(pipe.SafePipeHandle);
                path = pid is { } known ? PathOf(known) : null;
            }
        }
        catch (Exception)
        {
            // Naming the peer is advice, so a failure leaves what was read and never ends the connection.
        }

        return new PipePeer(pid, path, token);
    }

    private static int? PidOf(SafePipeHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            return GetNamedPipeClientProcessId(handle, out var pid) ? (int)pid : null;
        }

        var socket = (int)handle.DangerousGetHandle();

        if (OperatingSystem.IsLinux())
        {
            var length = (uint)Marshal.SizeOf<PeerCredentials>();
            return getsockopt(socket, _solSocket, _soPeerCredentials, out PeerCredentials credentials, ref length) == 0 ? credentials.Pid : null;
        }

        return null;
    }

    private static string? PathOf(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsPathOf(pid);
        }

        if (OperatingSystem.IsLinux())
        {
            return new FileInfo(FormattableString.Invariant($"/proc/{pid}/exe")).LinkTarget;
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsPathOf(int pid)
    {
        var process = OpenProcess(_queryLimitedInformation, inheritHandle: false, (uint)pid);

        if (process == 0)
        {
            return null;
        }

        try
        {
            var buffer = new char[32768];
            var length = buffer.Length;
            return QueryFullProcessImageNameW(process, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PeerCredentials
    {
        public int Pid;
        public uint Uid;
        public uint Gid;
    }

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int getsockopt(int socket, int level, int option, out PeerCredentials value, ref uint length);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] name, ref int size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
