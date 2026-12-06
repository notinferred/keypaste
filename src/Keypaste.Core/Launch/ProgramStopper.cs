using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Keypaste.Core.Launch;

/// <summary>Ends a listed program and what it started, as far as the system lets keypaste reach them.</summary>
internal interface IProgramStopper
{
    /// <summary>Ends the process <paramref name="pid"/>, which its caller has just matched by its start time, and everything it started that can be found.</summary>
    /// <param name="pid">The process.</param>
    /// <param name="started">Its start time as the system reports it, which names its Windows job.</param>
    /// <returns>Whether everything it started was in reach: true only where a Windows job held them all.</returns>
    bool Stop(int pid, long started);
}

/// <summary>
/// The system's way to end a program and its descendants: its Windows job, its process group where it leads one, and its tree.
/// </summary>
/// <remarks>
/// <para>
/// <b>Windows:</b> a run's child is put in a job named by <see cref="RunningPrograms.JobName"/> as it starts, which allows no
/// breakaway, so terminating the job ends everything it started after that moment.
/// </para>
/// <para>
/// <b>Linux and macOS:</b> an agent's run on Linux leads a process group of its own, which is ended whole; a terminal's run shares its
/// terminal's group with keypaste, so only its tree is ended, never the group, which may be the shell's. A descendant that left the
/// group, or whose parent exited so it no longer descends from the program, is out of reach.
/// </para>
/// <para>
/// It ends them at once, as a force quit does: Stop is the person's instruction, and a lock cannot wait on a program's cooperation.
/// <c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>NativeSignals</c> gives.
/// </para>
/// </remarks>
internal sealed class SystemProgramStopper : IProgramStopper
{
    private const int _sigkill = 9;
    private const uint _jobObjectTerminate = 0x0008;

    internal static SystemProgramStopper Instance { get; } = new();

    /// <inheritdoc/>
    public bool Stop(int pid, long started)
    {
        var whole = OperatingSystem.IsWindows() && TerminateJob(RunningPrograms.JobName(pid, started));
        var leadsGroup = !OperatingSystem.IsWindows() && LeadsGroup(pid);

        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // It exited between the match and the kill, or the job already ended it.
        }

        if (leadsGroup)
        {
            _ = kill(-pid, _sigkill);
        }

        return whole;
    }

    private static bool LeadsGroup(int pid)
    {
        try
        {
            return getpgid(pid) == pid;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool TerminateJob(string name)
    {
        try
        {
            var job = OpenJobObjectW(_jobObjectTerminate, inheritHandle: false, name);

            if (job == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                return TerminateJobObject(job, 1);
            }
            finally
            {
                _ = CloseHandle(job);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    [DllImport("libc", EntryPoint = "getpgid", SetLastError = true)]
    private static extern int getpgid(int pid);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenJobObjectW(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, string name);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
