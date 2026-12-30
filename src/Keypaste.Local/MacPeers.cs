using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Local;

/// <summary>macOS's reading of who is on the other end of a file descriptor, each named by its audit token.</summary>
[SupportedOSPlatform("macos")]
internal static class MacPeers
{
    private const int _solLocal = 0;
    private const int _localPeerToken = 6;
    private const int _pathBytes = 4096;
    private const uint _allProcesses = 1;
    private const int _listDescriptors = 1;
    private const int _pipeInformation = 6;
    private const uint _pipeType = 6;
    private const int _socketInformation = 3;
    private const uint _socketType = 2;
    private const int _unixSocket = 3;
    private const int _standardInput = 0;
    private const int _taskAuditToken = 15;
    private const int _taskAuditTokenWords = 8;
    private const int _spareProcesses = 256;

    /// <summary>The process that last used the other end of a socket, or null when the descriptor is no connected socket.</summary>
    internal static MacAuditToken? OfSocket(int descriptor)
    {
        var length = (uint)Marshal.SizeOf<MacAuditToken>();
        return getsockopt(descriptor, _solLocal, _localPeerToken, out var token, ref length) == 0 ? token : null;
    }

    /// <summary>The one process that holds the writing end of the pipe this process reads, or null when none or several do.</summary>
    internal static MacAuditToken? OfPipe(int descriptor)
    {
        var size = Marshal.SizeOf<PipeInformation>();

        if (proc_pidfdinfo(Environment.ProcessId, descriptor, _pipeInformation, out PipeInformation mine, size) != size || mine.PeerHandle == 0)
        {
            return null;
        }

        int? writer = null;

        foreach (var pid in Processes())
        {
            if (pid <= 0 || !Holds(pid, mine.PeerHandle, size))
            {
                continue;
            }

            if (writer is not null)
            {
                return null;
            }

            writer = pid;
        }

        // Read again once named, so an id reused in between names nobody.
        return writer is { } found && TokenOf(found) is { } token && Holds(found, mine.PeerHandle, size) && TokenOf(found) is { } still && still == token ? token : null;
    }

    /// <summary>The one process that holds the other end of the process <paramref name="pid"/>'s standard input, or null when none or several do, or it is neither a connected socket nor a pipe.</summary>
    /// <remarks>
    /// The app reads this of keypaste's own bridge instead of taking the bridge's word, so a program that execs keypaste or shares its
    /// socket with a keypaste child names whoever really holds that input, normally itself. Several holders, none, or any doubt is nobody.
    /// </remarks>
    internal static InputPeer? InputHolderOfProcess(int pid)
    {
        if (SingleHolderOfInput(pid) is not { } holder)
        {
            return null;
        }

        // Read again once named, so an id reused in between names nobody.
        return TokenOf(holder) is { } token && PidOf(token) == holder
            && SystemProcessTree.Instance.Read(holder) is { Started: { } started }
            && TokenOf(holder) is { } still && still == token
                ? new InputPeer(holder, started, token)
                : null;
    }

    private static int? SingleHolderOfInput(int pid)
    {
        var socketSize = Marshal.SizeOf<SocketInformation>();

        if (proc_pidfdinfo(pid, _standardInput, _socketInformation, out SocketInformation socket, socketSize) == socketSize && socket.Kind == _unixSocket)
        {
            return socket.ConnectedSocket == 0 ? null : SingleHolder(holder => HoldsSocket(holder, socket.ConnectedSocket, socketSize));
        }

        var pipeSize = Marshal.SizeOf<PipeInformation>();

        if (proc_pidfdinfo(pid, _standardInput, _pipeInformation, out PipeInformation pipe, pipeSize) == pipeSize)
        {
            return pipe.PeerHandle == 0 ? null : SingleHolder(holder => Holds(holder, pipe.PeerHandle, pipeSize));
        }

        return null;
    }

    private static int? SingleHolder(Func<int, bool> holds)
    {
        int? one = null;

        foreach (var pid in Processes())
        {
            if (pid <= 0 || !holds(pid))
            {
                continue;
            }

            if (one is not null)
            {
                return null;
            }

            one = pid;
        }

        return one;
    }

    private static bool HoldsSocket(int pid, ulong connectedSocket, int size)
    {
        var bytes = proc_pidinfo(pid, _listDescriptors, 0, null, 0);

        if (bytes <= 0)
        {
            return false;
        }

        var descriptors = new Descriptor[(bytes / Marshal.SizeOf<Descriptor>()) + 1];
        bytes = proc_pidinfo(pid, _listDescriptors, 0, descriptors, descriptors.Length * Marshal.SizeOf<Descriptor>());

        foreach (var descriptor in descriptors.AsSpan(0, Math.Max(bytes, 0) / Marshal.SizeOf<Descriptor>()))
        {
            if (descriptor.Type == _socketType && proc_pidfdinfo(pid, descriptor.Number, _socketInformation, out SocketInformation held, size) == size && held.SocketObject == connectedSocket)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A process's id.</summary>
    internal static int PidOf(MacAuditToken token) => audit_token_to_pid(token);

    /// <summary>The executable of the process a token names, or null when that process is gone.</summary>
    internal static string? PathOf(MacAuditToken token)
    {
        var buffer = new byte[_pathBytes];
        var length = proc_pidpath_audittoken(ref token, buffer, (uint)buffer.Length);
        return length > 0 ? System.Text.Encoding.UTF8.GetString(buffer, 0, length) : null;
    }

    /// <summary>The token of a running process of this user, or null.</summary>
    internal static MacAuditToken? TokenOf(int pid)
    {
        var self = mach_task_self();

        if (task_name_for_pid(self, pid, out var task) != 0)
        {
            return null;
        }

        try
        {
            var words = _taskAuditTokenWords;
            return task_info(task, _taskAuditToken, out var token, ref words) == 0 ? token : null;
        }
        finally
        {
            _ = mach_port_deallocate(self, task);
        }
    }

    private static ReadOnlySpan<int> Processes()
    {
        var bytes = proc_listpids(_allProcesses, 0, null, 0);
        var pids = new int[(Math.Max(bytes, 0) / sizeof(int)) + _spareProcesses];
        bytes = proc_listpids(_allProcesses, 0, pids, pids.Length * sizeof(int));
        return pids.AsSpan(0, Math.Max(bytes, 0) / sizeof(int));
    }

    private static bool Holds(int pid, ulong pipe, int size)
    {
        var bytes = proc_pidinfo(pid, _listDescriptors, 0, null, 0);

        if (bytes <= 0)
        {
            return false;
        }

        var descriptors = new Descriptor[(bytes / Marshal.SizeOf<Descriptor>()) + 1];
        bytes = proc_pidinfo(pid, _listDescriptors, 0, descriptors, descriptors.Length * Marshal.SizeOf<Descriptor>());

        foreach (var descriptor in descriptors.AsSpan(0, Math.Max(bytes, 0) / Marshal.SizeOf<Descriptor>()))
        {
            if (descriptor.Type == _pipeType && proc_pidfdinfo(pid, descriptor.Number, _pipeInformation, out PipeInformation held, size) == size && held.Handle == pipe)
            {
                return true;
            }
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor
    {
        public int Number;
        public uint Type;
    }

    /// <summary>macOS's 184-byte <c>struct pipe_fdinfo</c>, of which the two ends' handles are read.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 184)]
    private struct PipeInformation
    {
        [FieldOffset(160)]
        public ulong Handle;

        [FieldOffset(168)]
        public ulong PeerHandle;
    }

    /// <summary>macOS's 792-byte <c>struct socket_fdinfo</c>, of which the socket's own handle, its kind and the handle of the socket it is connected to are read.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 792)]
    private struct SocketInformation
    {
        [FieldOffset(160)]
        public ulong SocketObject;

        [FieldOffset(256)]
        public int Kind;

        [FieldOffset(264)]
        public ulong ConnectedSocket;
    }

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int getsockopt(int socket, int level, int option, out MacAuditToken value, ref uint length);

    [DllImport("libc", EntryPoint = "proc_pidpath_audittoken", SetLastError = true)]
    private static extern int proc_pidpath_audittoken(ref MacAuditToken token, [Out] byte[] buffer, uint size);

    [DllImport("/usr/lib/libbsm.0.dylib", EntryPoint = "audit_token_to_pid")]
    private static extern int audit_token_to_pid(MacAuditToken token);

    [DllImport("libc", EntryPoint = "proc_listpids")]
    private static extern int proc_listpids(uint type, uint information, [Out] int[]? pids, int size);

    [DllImport("libc", EntryPoint = "proc_pidinfo")]
    private static extern int proc_pidinfo(int pid, int flavor, ulong argument, [Out] Descriptor[]? descriptors, int size);

    [DllImport("libc", EntryPoint = "proc_pidfdinfo")]
    private static extern int proc_pidfdinfo(int pid, int descriptor, int flavor, out PipeInformation information, int size);

    [DllImport("libc", EntryPoint = "proc_pidfdinfo")]
    private static extern int proc_pidfdinfo(int pid, int descriptor, int flavor, out SocketInformation information, int size);

    [DllImport("libc", EntryPoint = "mach_task_self")]
    private static extern uint mach_task_self();

    [DllImport("libc", EntryPoint = "task_name_for_pid")]
    private static extern int task_name_for_pid(uint self, int pid, out uint task);

    [DllImport("libc", EntryPoint = "task_info")]
    private static extern int task_info(uint task, int flavor, out MacAuditToken information, ref int count);

    [DllImport("libc", EntryPoint = "mach_port_deallocate")]
    private static extern int mach_port_deallocate(uint self, uint port);
}
