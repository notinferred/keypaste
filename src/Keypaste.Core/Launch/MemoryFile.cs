using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Launch;

/// <summary>
/// A file served on Linux as a memfd: anonymous memory that reads like a regular file, any number of times, with seeking and a size.
/// </summary>
/// <remarks>
/// <para>
/// It is set to 0400 before it is sealed, since a memfd starts at 0777 and ssh ignores a key any other user could read, and sealed
/// against writing, shrinking and growing. Its path names this process, <c>/proc/&lt;pid&gt;/fd/N</c>, not <c>/proc/self</c>,
/// so a tool that closes the descriptors it inherited, as ssh does, still opens it while this process outlives the run.
/// </para>
/// <para>
/// <c>DllImport</c> for the reason <c>PipeCaller</c> gives. <c>fcntl</c> is declared with its one argument, which Linux passes as
/// it passes a fixed one on x64 and arm64.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed class MemoryFile : IServedFile
{
    private const uint _closeOnExec = 0x1;
    private const uint _allowSealing = 0x2;
    private const int _addSeals = 1033;
    private const int _sealSeal = 0x1;
    private const int _sealShrink = 0x2;
    private const int _sealGrow = 0x4;
    private const int _sealWrite = 0x8;
    private const uint _ownerReadOnly = 0x100;

    private readonly SafeFileHandle _handle;

    /// <summary>Writes the content into a new memfd and seals it.</summary>
    /// <param name="content">The content, which the caller zeroes.</param>
    /// <exception cref="IOException">The memfd could not be made, written, set read-only or sealed.</exception>
    internal MemoryFile(byte[] content)
    {
        // Close-on-exec, so no child inherits it, another run's or a background one's; the path through this process reaches it.
        var descriptor = MemfdCreate("keypaste-file\0"u8.ToArray(), _closeOnExec | _allowSealing);

        if (descriptor < 0)
        {
            throw Failed("memfd_create");
        }

        _handle = new SafeFileHandle(descriptor, ownsHandle: true);

        try
        {
            RandomAccess.Write(_handle, content, 0);

            if (FChmod(descriptor, _ownerReadOnly) != 0)
            {
                throw Failed("fchmod");
            }

            if (Fcntl(descriptor, _addSeals, _sealWrite | _sealShrink | _sealGrow | _sealSeal) != 0)
            {
                throw Failed("sealing");
            }

            Path = Invariant($"/proc/{Environment.ProcessId}/fd/{descriptor}");
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public string Path { get; }

    /// <inheritdoc/>
    public void Dispose() => _handle.Dispose();

    private static IOException Failed(string call) => new(Invariant($"{call} failed with error {Marshal.GetLastPInvokeError()}"));

    [DllImport("libc", EntryPoint = "memfd_create", ExactSpelling = true, SetLastError = true)]
    private static extern int MemfdCreate(byte[] nulTerminatedName, uint flags);

    [DllImport("libc", EntryPoint = "fchmod", ExactSpelling = true, SetLastError = true)]
    private static extern int FChmod(int descriptor, uint mode);

    [DllImport("libc", EntryPoint = "fcntl", ExactSpelling = true, SetLastError = true)]
    private static extern int Fcntl(int descriptor, int command, int argument);
}
