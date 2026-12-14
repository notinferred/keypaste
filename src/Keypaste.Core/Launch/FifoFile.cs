using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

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
/// two that open it at the same moment share one stream, and a reader cannot seek in it or learn its size. Each reader is written to
/// on a thread of its own, and one that reads nothing for <see cref="Stall"/> is given up on, so it holds neither the next reader nor
/// the end of the run.
/// </para>
/// <para>
/// <c>DllImport</c> for the reason <c>PipeCaller</c> gives, and <c>open</c> is declared without its variadic mode, which a FIFO's
/// open never takes, since arm64 macOS passes variadic arguments differently.
/// </para>
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed partial class FifoFile : IServedFile
{
    private const string _prefix = "keypaste-run-";
    private const int _readOnly = 0x0;
    private const int _writeOnly = 0x1;
    private const int _nonBlocking = 0x4;
    private const int _interrupted = 4;
    private const int _chunk = 4096;
    private const uint _ownerOnly = 0x1C0;
    private const uint _ownerReadWrite = 0x180;
    private static readonly TimeSpan _stopGrace = TimeSpan.FromSeconds(2);
    private static readonly Lazy<bool> _staleRemoved = new(RemoveStale);

    private readonly byte[] _content;
    private readonly string _folder;
    private readonly Thread _serving;
    private readonly ConcurrentDictionary<Reader, byte> _readers = new();
    private readonly Timer _watch;
    private volatile bool _stopping;
    private volatile string? _failure;

    /// <summary>Makes the folder and the FIFO and starts serving it.</summary>
    /// <param name="name">The FIFO's name in its folder, a variable's name.</param>
    /// <param name="content">The content, which this copies.</param>
    /// <exception cref="IOException">The folder or the FIFO could not be made.</exception>
    internal FifoFile(string name, byte[] content)
    {
        _ = _staleRemoved.Value;
        _content = [.. content];

        // The process is named, so a folder a killed run left is told from one a live run serves.
        _folder = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            string.Create(CultureInfo.InvariantCulture, $"{_prefix}{Environment.ProcessId}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}"));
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

        _watch = new Timer(_ => Watch(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        _serving = new Thread(Serve) { IsBackground = true, Name = "keypaste file variable" };
        _serving.Start();
    }

    /// <summary>How long a reader may read nothing before it is given up on.</summary>
    internal static TimeSpan Stall { get; set; } = TimeSpan.FromSeconds(10);

    /// <inheritdoc/>
    public string Path { get; }

    /// <inheritdoc/>
    public string? Failure => _failure;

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

        // A reader still being written to is given up on now; the watch drains it until its writer ends.
        var until = Stopwatch.StartNew();

        while (!_readers.IsEmpty && until.Elapsed < _stopGrace)
        {
            Watch();
            Thread.Sleep(10);
        }

        _watch.Dispose();
        Remove();

        if (_readers.IsEmpty)
        {
            Array.Clear(_content);
        }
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

                _failure = string.Create(CultureInfo.InvariantCulture, $"stopped being served: open failed with error {Marshal.GetLastPInvokeError()}");
                _ = Unlink(Nul(Path));
                return;
            }

            if (_stopping)
            {
                _ = Close(descriptor);
                return;
            }

            // keypaste's own reader of this FIFO, opened before the rename so it is this one, lets a reader that stalls be given up on.
            var reader = new Reader(descriptor, Open(Nul(Path), _readOnly | _nonBlocking));
            _readers[reader] = 0;

            // The next opener gets a FIFO of its own, so this reader alone reads this one, and reads its end.
            var renewed = Renew();

            if (!renewed)
            {
                // Said, and the path removed, so the run's next open fails at once rather than waiting for a writer that never comes.
                _failure = string.Create(CultureInfo.InvariantCulture, $"stopped being served after a read: the next FIFO could not be made (error {Marshal.GetLastPInvokeError()})");
                _ = Unlink(Nul(Path));
            }

            new Thread(() => Write(reader)) { IsBackground = true, Name = "keypaste file variable reader" }.Start();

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

    // A reader that closes early ends its own copy: the runtime ignores SIGPIPE, so the write fails.
    private void Write(Reader reader)
    {
        try
        {
            var written = 0;

            while (written < _content.Length)
            {
                var count = WriteBytes(reader.Writer, ref _content[written], Math.Min(_chunk, _content.Length - written));

                if (count < 0 && Marshal.GetLastPInvokeError() == _interrupted)
                {
                    continue;
                }

                if (count <= 0)
                {
                    return;
                }

                written += (int)count;
                reader.Progressed();
            }
        }
        finally
        {
            _ = Close(reader.Writer);
            _readers.TryRemove(reader, out _);

            if (reader.Own >= 0)
            {
                _ = Close(reader.Own);
            }
        }
    }

    /// <summary>Drains each reader that read nothing for <see cref="Stall"/>, or every one once stopping, so its writer finishes.</summary>
    private void Watch()
    {
        foreach (var reader in _readers.Keys)
        {
            if ((_stopping || reader.Idle > Stall) && reader.Own >= 0)
            {
                var scratch = new byte[_chunk];

                while (ReadBytes(reader.Own, scratch, scratch.Length) > 0)
                {
                }
            }
        }
    }

    private void Remove()
    {
        _ = Unlink(Nul(System.IO.Path.Combine(_folder, ".next")));
        _ = Unlink(Nul(Path));
        _ = RemoveDirectory(Nul(_folder));
    }

    /// <summary>Removes each run folder a keypaste process that no longer runs left, such as one killed while it served.</summary>
    internal static bool RemoveStale()
    {
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(System.IO.Path.GetTempPath(), _prefix + "*"))
            {
                if (RunFolder().Match(System.IO.Path.GetFileName(folder)) is { Success: true } match
                    && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var owner)
                    && owner != Environment.ProcessId
                    && !IsRunning(owner))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be removed now is tried again by the next process that serves a file.
        }

        return true;
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [GeneratedRegex("^keypaste-run-([0-9]+)-[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex RunFolder();

    private static byte[] Nul(string path) => Encoding.UTF8.GetBytes(path + "\0");

    private static IOException Failed(string call) => new(Invariant($"{call} failed with error {Marshal.GetLastPInvokeError()}"));

    /// <summary>One reader's FIFO: the end written to and keypaste's own reader of it.</summary>
    private sealed class Reader(int writer, int own)
    {
        private long _progress = Stopwatch.GetTimestamp();

        internal int Writer { get; } = writer;

        internal int Own { get; } = own;

        internal TimeSpan Idle => Stopwatch.GetElapsedTime(Interlocked.Read(ref _progress));

        internal void Progressed() => Interlocked.Exchange(ref _progress, Stopwatch.GetTimestamp());
    }

    [DllImport("libc", EntryPoint = "mkdir", ExactSpelling = true, SetLastError = true)]
    private static extern int MakeDirectory(byte[] nulTerminatedPath, uint mode);

    [DllImport("libc", EntryPoint = "mkfifo", ExactSpelling = true, SetLastError = true)]
    private static extern int MakeFifo(byte[] nulTerminatedPath, uint mode);

    [DllImport("libc", EntryPoint = "open", ExactSpelling = true, SetLastError = true)]
    private static extern int Open(byte[] nulTerminatedPath, int flags);

    [DllImport("libc", EntryPoint = "write", ExactSpelling = true, SetLastError = true)]
    private static extern nint WriteBytes(int descriptor, ref byte buffer, nint count);

    [DllImport("libc", EntryPoint = "read", ExactSpelling = true, SetLastError = true)]
    private static extern nint ReadBytes(int descriptor, [Out] byte[] buffer, nint count);

    [DllImport("libc", EntryPoint = "close", ExactSpelling = true, SetLastError = true)]
    private static extern int Close(int descriptor);

    [DllImport("libc", EntryPoint = "unlink", ExactSpelling = true, SetLastError = true)]
    private static extern int Unlink(byte[] nulTerminatedPath);

    [DllImport("libc", EntryPoint = "rename", ExactSpelling = true, SetLastError = true)]
    private static extern int Rename(byte[] nulTerminatedFrom, byte[] nulTerminatedTo);

    [DllImport("libc", EntryPoint = "rmdir", ExactSpelling = true, SetLastError = true)]
    private static extern int RemoveDirectory(byte[] nulTerminatedPath);
}
