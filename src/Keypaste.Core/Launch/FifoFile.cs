using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Core.Launch;

/// <summary>
/// A file served on macOS as a FIFO, mode 0600, in a folder of its own, mode 0700, made fresh for the run; each open of the FIFO is
/// given the whole content, from memory, until disposed.
/// </summary>
/// <remarks>
/// <para>
/// macOS has no in-memory file a path opens: a shared-memory object has no path, and <c>/dev/fd/N</c> on a pipe gives every opener
/// the one stream and a mode ssh refuses. A FIFO's content passes through the kernel and never reaches the disk; only its name does.
/// </para>
/// <para>
/// Once a reader opens it, a new FIFO is renamed into its place before the content is written, since a FIFO a writer opens again
/// before its reader saw the end gives that reader the content twice. So readers that open it one after another each read it whole;
/// two that open it at the same moment share one stream, and a reader cannot
/// seek in it or learn its size. <c>DllImport</c> for the reason <c>PipeCaller</c> gives, and <c>open</c> is declared without its
/// variadic mode, which a FIFO's open never takes, since arm64 macOS passes variadic arguments differently.
/// </para>
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed class FifoFile : IServedFile
{
    private const int _readOnly = 0x0;
    private const int _writeOnly = 0x1;
    private const int _nonBlocking = 0x4;
    private const int _interrupted = 4;
    private const uint _ownerOnly = 0x1C0;
    private const uint _ownerReadWrite = 0x180;
    private static readonly TimeSpan _stopGrace = TimeSpan.FromSeconds(2);

    private readonly byte[] _content;
    private readonly string _folder;
    private readonly Thread _serving;
    private volatile bool _stopping;

    /// <summary>Makes the folder and the FIFO and starts serving it.</summary>
    /// <param name="name">The FIFO's name in its folder, a variable's name.</param>
    /// <param name="content">The content, which this copies.</param>
    /// <exception cref="IOException">The folder or the FIFO could not be made.</exception>
    internal FifoFile(string name, byte[] content)
    {
        _content = [.. content];
        _folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "keypaste-run-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        Path = System.IO.Path.Combine(_folder, name);

        // mkdir refuses a name already there, so the folder is this run's alone.
        if (MakeDirectory(Nul(_folder), _ownerOnly) != 0)
        {
            Array.Clear(_content);
            throw Failed("mkdir");
        }

        if (MakeFifo(Nul(Path), _ownerReadWrite) != 0)
        {
            var failed = Failed("mkfifo");
            Remove();
            Array.Clear(_content);
            throw failed;
        }

        _serving = new Thread(Serve) { IsBackground = true, Name = "keypaste file variable" };
        _serving.Start();
    }

    /// <inheritdoc/>
    public string Path { get; }

    /// <summary>The folder the FIFO is in, which disposing removes.</summary>
    internal string Folder => _folder;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;

        // A writer waiting for a reader is released by this one, and then sees it is stopping.
        var waking = Open(Nul(Path), _readOnly | _nonBlocking);
        _serving.Join(_stopGrace);

        if (waking >= 0)
        {
            _ = Close(waking);
        }

        Remove();
        Array.Clear(_content);
    }

    private void Serve()
    {
        while (!_stopping)
        {
            var descriptor = Open(Nul(Path), _writeOnly);

            if (descriptor < 0)
            {
                if (Marshal.GetLastPInvokeError() == _interrupted)
                {
                    continue;
                }

                return;
            }

            if (_stopping)
            {
                _ = Close(descriptor);
                return;
            }

            // The next opener gets a FIFO of its own, so this reader alone reads this one, and reads its end.
            var renewed = Renew();
            WriteAll(descriptor);
            _ = Close(descriptor);

            if (!renewed)
            {
                return;
            }
        }
    }

    /// <summary>Puts a new FIFO in the served one's place, by a rename, so the path is never missing.</summary>
    private bool Renew()
    {
        var next = Nul(System.IO.Path.Combine(_folder, ".next"));
        _ = Unlink(next);
        return MakeFifo(next, _ownerReadWrite) == 0 && Rename(next, Nul(Path)) == 0;
    }

    // A reader that closes early ends its own copy: the runtime ignores SIGPIPE, so the write fails and the next open is served.
    private void WriteAll(int descriptor)
    {
        var written = 0;

        while (written < _content.Length)
        {
            var count = Write(descriptor, ref _content[written], _content.Length - written);

            if (count < 0 && Marshal.GetLastPInvokeError() == _interrupted)
            {
                continue;
            }

            if (count <= 0)
            {
                return;
            }

            written += (int)count;
        }
    }

    private void Remove()
    {
        _ = Unlink(Nul(System.IO.Path.Combine(_folder, ".next")));
        _ = Unlink(Nul(Path));
        _ = RemoveDirectory(Nul(_folder));
    }

    private static byte[] Nul(string path) => Encoding.UTF8.GetBytes(path + "\0");

    private static IOException Failed(string call) => new(Invariant($"{call} failed with error {Marshal.GetLastPInvokeError()}"));

    [DllImport("libc", EntryPoint = "mkdir", ExactSpelling = true, SetLastError = true)]
    private static extern int MakeDirectory(byte[] nulTerminatedPath, uint mode);

    [DllImport("libc", EntryPoint = "mkfifo", ExactSpelling = true, SetLastError = true)]
    private static extern int MakeFifo(byte[] nulTerminatedPath, uint mode);

    [DllImport("libc", EntryPoint = "open", ExactSpelling = true, SetLastError = true)]
    private static extern int Open(byte[] nulTerminatedPath, int flags);

    [DllImport("libc", EntryPoint = "write", ExactSpelling = true, SetLastError = true)]
    private static extern nint Write(int descriptor, ref byte buffer, nint count);

    [DllImport("libc", EntryPoint = "close", ExactSpelling = true, SetLastError = true)]
    private static extern int Close(int descriptor);

    [DllImport("libc", EntryPoint = "unlink", ExactSpelling = true, SetLastError = true)]
    private static extern int Unlink(byte[] nulTerminatedPath);

    [DllImport("libc", EntryPoint = "rename", ExactSpelling = true, SetLastError = true)]
    private static extern int Rename(byte[] nulTerminatedFrom, byte[] nulTerminatedTo);

    [DllImport("libc", EntryPoint = "rmdir", ExactSpelling = true, SetLastError = true)]
    private static extern int RemoveDirectory(byte[] nulTerminatedPath);
}
