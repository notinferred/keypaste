using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Local;

/// <summary>The program that holds the other end of a process's standard input, as the system names it.</summary>
/// <remarks>
/// It is never the process's parent, which a program chooses for what it starts on Windows. A program of the same user can still
/// pass its end on or take over the one that holds it, so this says which program carries the words, not whose they are.
/// </remarks>
/// <param name="Pid">Its process id.</param>
/// <param name="Started">When it started, as <see cref="ProcessFacts.Started"/> has it, so a reused id does not match.</param>
/// <param name="Token">On macOS, its audit token; null elsewhere.</param>
public sealed record InputPeer(int Pid, long Started, MacAuditToken? Token)
{
    private const int _solSocket = 1;
    private const int _soPeerCredentials = 17;
    private const int _standardInput = -10;

    // Windows names who made the pipe, which never changes, and answers only while no read of it is waiting.
    private static readonly Lazy<InputPeer?> _onWindows = new(Read);

    /// <summary>Who holds the other end of this process's standard input.</summary>
    /// <remarks>On Windows it is read once, so a process asks this first before it reads its input.</remarks>
    /// <returns>The program, or null when the input is no pipe or socket, its other end is closed, or the system does not say.</returns>
    public static InputPeer? OfThisProcess() => OperatingSystem.IsWindows() ? _onWindows.Value : Read();

    /// <summary>On macOS, the single program the system says holds the other end of the process <paramref name="pid"/>'s standard input; null off macOS, or when none, several, or any doubt.</summary>
    /// <remarks>So the app can read who holds a bridge's input itself rather than take the bridge's word for it.</remarks>
    public static InputPeer? HolderOfInput(int pid) => OperatingSystem.IsMacOS() ? MacPeers.InputHolderOfProcess(pid) : null;

    private static InputPeer? Read()
    {
        try
        {
            var token = OperatingSystem.IsMacOS() ? MacPeers.OfSocket(0) ?? MacPeers.OfPipe(0) : null;
            var pid = OperatingSystem.IsMacOS() ? (token is { } named ? MacPeers.PidOf(named) : null)
                : OperatingSystem.IsWindows() ? WindowsPid()
                : OperatingSystem.IsLinux() ? LinuxPid()
                : null;

            // What started after this process can't have been there to give it its input, so its id was reused.
            return pid is { } id && id != Environment.ProcessId
                && SystemProcessTree.Instance.Read(id) is { Started: { } started }
                && SystemProcessTree.Instance.Read(Environment.ProcessId) is { Started: { } own }
                && (OperatingSystem.IsMacOS() || started <= own)
                    ? new InputPeer(id, started, token)
                    : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int? WindowsPid() => GetNamedPipeServerProcessId(GetStdHandle(_standardInput), out var pid) ? (int)pid : null;

    [SupportedOSPlatform("linux")]
    private static int? LinuxPid()
    {
        var length = (uint)Marshal.SizeOf<PeerCredentials>();
        return getsockopt(0, _solSocket, _soPeerCredentials, out var credentials, ref length) == 0 && credentials.Pid > 0 ? credentials.Pid : LinuxPeers.OfPipe();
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
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(nint pipe, out uint processId);
}
