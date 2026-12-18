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
    private const uint _overlapped = 0x40000000;
    private const int _chunk = 4096;
    private const uint _firstInstance = 0x80000;
    private const uint _rejectRemoteClients = 0x8;
    private const uint _unlimitedInstances = 255;
    private static readonly TimeSpan _stopGrace = TimeSpan.FromSeconds(2);

    private readonly byte[] _content;
    private readonly string _name;
    // Two instances always wait, so a reader that opens while another is being connected finds one rather than "all pipe instances are busy".
    private const int _listening = 2;

    private readonly Thread[] _serving = new Thread[_listening];
    private readonly CancellationTokenSource _stop = new();
    private readonly NamedPipeServerStream?[] _waiting = new NamedPipeServerStream?[_listening];
    // The instances handed to readers, which disposing closes itself rather than leave to a pool thread that may not come.
    private readonly HashSet<NamedPipeServerStream> _given = [];
    private volatile bool _stopping;
    private volatile string? _failure;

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
            for (var slot = 0; slot < _listening; slot++)
            {
                _waiting[slot] = Instance(first: slot == 0);
            }
        }
        catch
        {
            foreach (var made in _waiting)
            {
                made?.Dispose();
            }

            Array.Clear(_content);
            _stop.Dispose();
            throw;
        }

        for (var slot = 0; slot < _listening; slot++)
        {
            var served = slot;
            _serving[slot] = new Thread(() => Serve(served)) { IsBackground = true, Name = "keypaste file variable" };
            _serving[slot].Start();
        }
    }

    /// <inheritdoc/>
    public string Path { get; }

    /// <inheritdoc/>
    public string? Failure => _failure;

    /// <summary>How long a reader may read nothing before it is given up on.</summary>
    internal static TimeSpan Stall { get; set; } = TimeSpan.FromSeconds(10);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;
        _stop.Cancel();

        // Each wait for a connection is released by one of these, and then sees it is stopping.
        for (var slot = 0; slot < _listening; slot++)
        {
            try
            {
                using var waking = new NamedPipeClientStream(".", _name, PipeDirection.In);
                waking.Connect(_stopGrace);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                // Nothing is waiting.
            }
        }

        for (var slot = 0; slot < _listening; slot++)
        {
            _serving[slot].Join(_stopGrace);
            Interlocked.Exchange(ref _waiting[slot], null)?.Dispose();
        }

        NamedPipeServerStream[] given;

        lock (_given)
        {
            given = [.. _given];
            _given.Clear();
        }

        foreach (var connected in given)
        {
            connected.Dispose();
        }

        Array.Clear(_content);
    }

    private void Serve(int slot)
    {
        while (!_stopping && _waiting[slot] is { } connecting)
        {
            try
            {
                connecting.WaitForConnection();
            }
            catch (IOException)
            {
                // A reader gone before it was accepted; its replacement holds the name before this instance is let go.
                var replacement = Next();
                connecting.Dispose();
                _waiting[slot] = replacement;
                continue;
            }

            // The next instance holds the name before this one is handed to its reader.
            _waiting[slot] = _stopping ? null : Next();

            if (_stopping)
            {
                connecting.Dispose();
                return;
            }

            lock (_given)
            {
                _given.Add(connecting);
            }

            _ = Task.Run(() => GiveAsync(connecting));
        }
    }

    private NamedPipeServerStream? Next()
    {
        try
        {
            return Instance(first: false);
        }
        catch (IOException ex)
        {
            // Said, so the run learns a later open found nothing; the run reads what it already opened.
            _failure = $"stopped being served after a read: {ex.Message}";
            return null;
        }
    }

    // A reader that reads nothing for Stall, or is still being written to once serving stops, is given up on.
    private async Task GiveAsync(NamedPipeServerStream connected)
    {
        await using (connected.ConfigureAwait(false))
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);

            try
            {
                for (var written = 0; written < _content.Length; written += _chunk)
                {
                    idle.CancelAfter(Stall);
                    await connected.WriteAsync(_content.AsMemory(written, Math.Min(_chunk, _content.Length - written)), idle.Token).ConfigureAwait(false);
                }

                idle.CancelAfter(Stall);
                await Task.Run(connected.WaitForPipeDrain, CancellationToken.None).WaitAsync(idle.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // A reader that closed early ends its own copy.
            }
            finally
            {
                lock (_given)
                {
                    _given.Remove(connected);
                }
            }
        }
    }

    private NamedPipeServerStream Instance(bool first)
    {
        var user = WindowsIdentity.GetCurrent().User?.Value ?? throw new IOException("the current user has no SID");

        // Protected, so nothing is inherited, granting the current user alone, and labelled Medium, so a Low-integrity process of the same
        // user, such as a sandboxed one, can neither read, write nor execute it.
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;GA;;;{user})S:(ML;;NRNWNX;;;ME)", 1, out var descriptor, 0))
        {
            throw new IOException("the pipe's access list could not be made", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        SafePipeHandle? handle = null;

        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor, Inherit = 0 };
            handle = CreateNamedPipeW(Path, _outbound | _overlapped | (first ? _firstInstance : 0), _rejectRemoteClients, _unlimitedInstances, 0, 0, 0, ref attributes);

            if (handle.IsInvalid)
            {
                throw new IOException(
                    first ? "the pipe could not be made, or its name is taken" : "another instance of the pipe could not be made",
                    new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            var stream = new NamedPipeServerStream(PipeDirection.Out, isAsync: true, isConnected: false, handle);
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
