using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Launch;

/// <summary>
/// A file served on Windows as a named pipe with a random name that only the current user may open, from this computer only; each
/// connection is given the whole content, from memory, until disposed.
/// </summary>
/// <remarks>
/// <para>
/// The pipe is made with an explicit DACL granting the current user alone, since the default one lets everyone read it;
/// <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c>, so a pipe another process already holds under the name is refused rather than joined; and
/// <c>PIPE_REJECT_REMOTE_CLIENTS</c>. Its buffers are in the nonpaged pool, never on disk. Each later instance is made while an
/// earlier one holds the name, so the name is never free for another process to take.
/// </para>
/// <para>A reader cannot seek in it or learn its size. <c>DllImport</c> for the reason <c>PipeCaller</c> gives.</para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class PipeFile : IServedFile
{
    private const uint _outbound = 0x2;
    private const uint _firstInstance = 0x80000;
    private const uint _rejectRemoteClients = 0x8;
    private const uint _unlimitedInstances = 255;
    private static readonly TimeSpan _stopGrace = TimeSpan.FromSeconds(2);

    private readonly byte[] _content;
    private readonly string _name;
    private readonly Thread _serving;
    private readonly CancellationTokenSource _stop = new();
    private NamedPipeServerStream? _waiting;
    private volatile bool _stopping;

    /// <summary>Makes the pipe's first instance and starts serving it.</summary>
    /// <param name="content">The content, which this copies.</param>
    /// <exception cref="IOException">The pipe could not be made, or its name is taken.</exception>
    internal PipeFile(byte[] content)
    {
        _content = [.. content];
        _name = "keypaste-file-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        Path = $@"\\.\pipe\{_name}";

        try
        {
            _waiting = Instance(first: true);
        }
        catch
        {
            Array.Clear(_content);
            _stop.Dispose();
            throw;
        }

        _serving = new Thread(Serve) { IsBackground = true, Name = "keypaste file variable" };
        _serving.Start();
    }

    /// <inheritdoc/>
    public string Path { get; }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;
        _stop.Cancel();

        // A wait for a connection is released by this one, and then sees it is stopping.
        try
        {
            using var waking = new NamedPipeClientStream(".", _name, PipeDirection.In);
            waking.Connect(_stopGrace);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // Nothing is waiting.
        }

        _serving.Join(_stopGrace);
        Interlocked.Exchange(ref _waiting, null)?.Dispose();
        Array.Clear(_content);
    }

    private void Serve()
    {
        while (!_stopping && _waiting is { } connecting)
        {
            try
            {
                connecting.WaitForConnection();
            }
            catch (IOException)
            {
                // A reader gone before it was accepted; the instance is made anew.
                Interlocked.Exchange(ref _waiting, null)?.Dispose();
                _waiting = Next();
                continue;
            }

            // The next instance holds the name before this one is handed to its reader.
            _waiting = _stopping ? null : Next();

            if (_stopping)
            {
                connecting.Dispose();
                return;
            }

            _ = Task.Run(() => Give(connecting));
        }
    }

    private NamedPipeServerStream? Next()
    {
        try
        {
            return Instance(first: false);
        }
        catch (IOException)
        {
            // No later reader is served; the run reads what it already opened.
            return null;
        }
    }

    private void Give(NamedPipeServerStream connected)
    {
        using (connected)
        {
            try
            {
                connected.Write(_content);
                connected.Flush();
                connected.WaitForPipeDrain();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // A reader that closed early ends its own copy.
            }
        }
    }

    private NamedPipeServerStream Instance(bool first)
    {
        var user = WindowsIdentity.GetCurrent().User?.Value ?? throw new IOException("the current user has no SID");

        // Protected, so nothing is inherited, and granting the current user alone.
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;GA;;;{user})", 1, out var descriptor, 0))
        {
            throw new IOException("the pipe's access list could not be made", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        SafePipeHandle? handle = null;

        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor, Inherit = 0 };
            handle = CreateNamedPipeW(Path, _outbound | (first ? _firstInstance : 0), _rejectRemoteClients, _unlimitedInstances, 0, 0, 0, ref attributes);

            if (handle.IsInvalid)
            {
                throw new IOException(
                    first ? "the pipe could not be made, or its name is taken" : "another instance of the pipe could not be made",
                    new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            var stream = new NamedPipeServerStream(PipeDirection.Out, isAsync: false, isConnected: false, handle);
            handle = null;
            return stream;
        }
        finally
        {
            handle?.Dispose();
            _ = LocalFree(descriptor);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint Descriptor;
        public int Inherit;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances, uint outBufferSize, uint inBufferSize, uint defaultTimeout, ref SecurityAttributes attributes);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string descriptor, uint revision, out nint securityDescriptor, nint size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint memory);
}
