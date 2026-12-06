using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Core.Ownership;

/// <summary>Waits for a peer to reach a pipe instance on the calling thread, and reads what a peer gone since left there.</summary>
/// <remarks>.NET completes a wait for a connection on the thread pool, which may have no thread for the arrival.</remarks>
[SupportedOSPlatform("windows")]
internal static class PipeArrival
{
    private const int _pipeConnected = 535;
    private const int _noData = 232;
    private const int _ioPending = 997;

    // A gone peer's bytes are already in the instance, so a read that pends has nothing to wait for.
    private static readonly TimeSpan _leftBound = TimeSpan.FromSeconds(1);

    // Bit 0 of the event keeps the completion off the port .NET bound the handle to.
    private const nint _skipCompletionPort = 1;

    /// <summary>Returns once a peer has reached <paramref name="pipe"/>, whether or not it is still connected.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="stop"/> was cancelled first.</exception>
    /// <exception cref="IOException">The instance cannot be waited on.</exception>
    internal static void Wait(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using var arrived = new ManualResetEvent(initialState: false);
        var handle = pipe.SafePipeHandle.DangerousGetHandle();
        var overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());

        try
        {
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = arrived.SafeWaitHandle.DangerousGetHandle() | _skipCompletionPort }, overlapped, fDeleteOld: false);

            var alreadyReached = ConnectNamedPipe(handle, overlapped);
            var error = Marshal.GetLastPInvokeError();
            if (alreadyReached || error is _pipeConnected or _noData)
            {
                return;
            }

            if (error != _ioPending)
            {
                throw new IOException(Marshal.GetPInvokeErrorMessage(error));
            }

            if (WaitHandle.WaitAny([arrived, stop.WaitHandle]) == 1)
            {
                _ = CancelIoEx(handle, overlapped);
                arrived.WaitOne();
                stop.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            Marshal.FreeHGlobal(overlapped);
        }
    }

    /// <summary>What the peer of <paramref name="pipe"/> wrote before it hung up, up to <paramref name="most"/> bytes, which .NET cannot read once its wait for the peer failed.</summary>
    /// <returns>The bytes, or none when the peer left none or they cannot be read.</returns>
    internal static byte[] Left(NamedPipeServerStream pipe, int most)
    {
        using var read = new ManualResetEvent(initialState: false);
        var handle = pipe.SafePipeHandle.DangerousGetHandle();
        var overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        var buffer = Marshal.AllocHGlobal(most);

        try
        {
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = read.SafeWaitHandle.DangerousGetHandle() | _skipCompletionPort }, overlapped, fDeleteOld: false);

            if (!ReadFile(handle, buffer, most, 0, overlapped) && Marshal.GetLastPInvokeError() != _ioPending)
            {
                return [];
            }

            if (!read.WaitOne(_leftBound))
            {
                _ = CancelIoEx(handle, overlapped);
            }

            if (!GetOverlappedResult(handle, overlapped, out var count, wait: true))
            {
                return [];
            }

            var left = new byte[count];
            Marshal.Copy(buffer, left, 0, count);
            return left;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            Marshal.FreeHGlobal(overlapped);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConnectNamedPipe(nint handle, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(nint handle, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(nint handle, nint buffer, int count, nint read, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(nint handle, nint overlapped, out int transferred, [MarshalAs(UnmanagedType.Bool)] bool wait);
}
