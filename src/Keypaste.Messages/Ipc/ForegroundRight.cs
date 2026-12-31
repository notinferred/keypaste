using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Messages.Ipc;

/// <summary>
/// Passes the right to come in front, with the keyboard, from this process to the app at the other end of its pipe, for something the
/// person just pressed.
/// </summary>
/// <remarks>
/// Windows gives the foreground only to the process in front, one it started or one either lets take it, so the app can't take it from the
/// browser by itself, while the relay the browser started can pass it on. Windows decides whether it does, and ends the right at the
/// person's next key or click elsewhere. Other systems have no such right to pass.
/// </remarks>
public static class ForegroundRight
{
    /// <summary>Lets the process that made <paramref name="pipe"/>, and no other, come in front, where this process may let it.</summary>
    /// <param name="pipe">A connection to the app.</param>
    public static void PassTo(NamedPipeClientStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);

        if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var process))
        {
            _ = AllowSetForegroundWindow(process);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
