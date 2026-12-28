using System.Globalization;
using System.Runtime.InteropServices;

namespace Keypaste.Core.Install;

/// <summary>What starting a program on Windows asks of the system.</summary>
internal interface IWindowsProcesses
{
    /// <summary>Starts <paramref name="program"/> with no handle of this process's, and returns at once.</summary>
    /// <param name="program">The program's full path.</param>
    /// <param name="commandLine">Its whole command line, the program first.</param>
    /// <param name="directory">The folder it starts in.</param>
    /// <param name="breakAwayFromJob">Whether it leaves the job this process runs in.</param>
    /// <returns>0 once started, or the system's error.</returns>
    int Create(string program, string commandLine, string directory, bool breakAwayFromJob);

    /// <summary>Whether this process runs in a job that ends every member when it closes.</summary>
    /// <returns>True also where the job can't be read, so nothing is left for a job to end unseen.</returns>
    bool InJobThatKillsOnClose();
}

/// <summary>
/// Starts the desktop app on Windows outside any job the requester runs in (S-0008c): an AI tool may run its bridge, and a browser its
/// relay, in a job that ends every member when it closes, which would end the app with the requester.
/// </summary>
/// <remarks>
/// The start asks to break away from the job. A job that allows no breakaway refuses that; the start is then made in the job only
/// where the job would not end it, and is otherwise refused, so no app is left for the job to end (docs/security-model.md law 7).
/// </remarks>
internal static class WindowsAppStart
{
    private const int _accessDenied = 5;

    /// <summary>The system's own processes.</summary>
    internal static IWindowsProcesses System { get; } = new SystemProcesses();

    /// <summary>Starts <paramref name="program"/> with <paramref name="arguments"/>, out of the requester's job.</summary>
    /// <param name="program">The app's full path.</param>
    /// <param name="arguments">Its arguments, none holding a quote.</param>
    /// <param name="breakAway">Whether it leaves the requester's job, as <see cref="AppStartCommand.BreaksAwayFromJob"/> says.</param>
    /// <param name="windows">What starts it.</param>
    /// <returns>Null once started, or why not.</returns>
    internal static string? Start(string program, IReadOnlyList<string> arguments, bool breakAway, IWindowsProcesses windows)
    {
        ArgumentException.ThrowIfNullOrEmpty(program);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(windows);

        // Windows paths hold no quote, so each argument is quoted whole and read back as it was.
        if (arguments.Prepend(program).Any(argument => argument.Contains('"', StringComparison.Ordinal) || argument.EndsWith('\\', StringComparison.Ordinal)))
        {
            return "an argument keypaste would pass can't be quoted";
        }

        var commandLine = string.Join(' ', arguments.Prepend(program).Select(argument => $"\"{argument}\""));
        var directory = Path.GetDirectoryName(program) ?? string.Empty;
        var error = windows.Create(program, commandLine, directory, breakAway);

        if (breakAway && error == _accessDenied)
        {
            if (windows.InJobThatKillsOnClose())
            {
                return "the program that asked runs in a Windows job that would end keypaste with it and lets nothing leave it";
            }

            error = windows.Create(program, commandLine, directory, breakAwayFromJob: false);
        }

        return error == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"Windows could not start {program} (error {error})");
    }

    /// <summary>CreateProcess and the job's limits, through kernel32.</summary>
    /// <remarks><c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>ChildContainment</c> gives.</remarks>
    private sealed class SystemProcesses : IWindowsProcesses
    {
        private const uint _breakAwayFromJob = 0x01000000;
        private const uint _newProcessGroup = 0x00000200;
        private const uint _defaultErrorMode = 0x04000000;
        private const int _basicLimitInformation = 2;
        private const uint _killOnJobClose = 0x2000;

        public int Create(string program, string commandLine, string directory, bool breakAwayFromJob)
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            var flags = _newProcessGroup | _defaultErrorMode | (breakAwayFromJob ? _breakAwayFromJob : 0);

            try
            {
                if (!CreateProcessW(program, (commandLine + '\0').ToCharArray(), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, directory, ref startup, out var started))
                {
                    return Marshal.GetLastPInvokeError();
                }

                _ = CloseHandle(started.Thread);
                _ = CloseHandle(started.Process);
                return 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return -1;
            }
        }

        public bool InJobThatKillsOnClose()
        {
            try
            {
                if (!IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out var inJob))
                {
                    return true;
                }

                if (!inJob)
                {
                    return false;
                }

                var limits = default(BasicLimits);
                return !QueryInformationJobObject(IntPtr.Zero, _basicLimitInformation, ref limits, (uint)Marshal.SizeOf<BasicLimits>(), IntPtr.Zero)
                    || (limits.LimitFlags & _killOnJobClose) != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return true;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(
            string application,
            [In, Out] char[] commandLine,
            IntPtr processAttributes,
            IntPtr threadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
            uint creationFlags,
            IntPtr environment,
            string currentDirectory,
            ref StartupInfo startupInfo,
            out ProcessInformation processInformation);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObject(IntPtr job, int informationClass, ref BasicLimits information, uint length, IntPtr returnLength);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved;
            public IntPtr Desktop;
            public IntPtr Title;
            public int X;
            public int Y;
            public int XSize;
            public int YSize;
            public int XCountChars;
            public int YCountChars;
            public int FillAttribute;
            public int Flags;
            public short ShowWindow;
            public short Reserved2Size;
            public IntPtr Reserved2;
            public IntPtr StdInput;
            public IntPtr StdOutput;
            public IntPtr StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr Process;
            public IntPtr Thread;
            public int ProcessId;
            public int ThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }
    }
}
