using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Internal;

/// <summary>A file written in full beside the vault, until it is renamed onto it.</summary>
/// <remarks>
/// Windows renames and deletes the file a program has open, whatever it is called by then. A program that opened this one under its first
/// name could so take the vault away after the rename. The handle that writes it is therefore kept, shares neither writing nor
/// deletion, and makes the rename itself. Other systems act on a name, so there it is closed and renamed by its name.
/// </remarks>
internal sealed class PendingFile : IDisposable
{
    private const uint _readWriteDelete = 0x80000000 | 0x40000000 | 0x10000;
    private const uint _readAttributesAndDelete = 0x80 | 0x10000;
    private const uint _openReparsePoint = 0x200000;
    private const uint _shareRead = 1;
    private const uint _shareAll = 7;
    private const uint _openExisting = 3;
    private const uint _createNew = 1;
    private const uint _writeThrough = 0x80000000;
    private const uint _normal = 0x80;
    private const uint _encrypted = 0x4000;
    private const int _renameInformation = 3;
    private const int _dispositionInformation = 4;

    private SafeFileHandle? _held;
    private bool _renamed;

    private PendingFile(string path, SafeFileHandle? held) => (Path, _held) = (path, held);

    /// <summary>Where it is until it is renamed.</summary>
    internal string Path { get; }

    /// <summary>The file as it was once written, which its rename leaves as it is; null when the system would not say.</summary>
    internal VaultFiles.Sighting? Own { get; private set; }

    /// <summary>Whether the handle that wrote the file is still open, so no other program can move, delete or change it.</summary>
    internal bool IsHeld => _held is not null;

    /// <summary>The Windows error a rename through the handle is refused with, so a test can stand in for a file system.</summary>
    internal int? RefusedWith { get; set; }

    /// <summary>Writes a new file and flushes it, removing an unfinished one when it can still be identified.</summary>
    /// <param name="path">The file to create.</param>
    /// <param name="bytes">Its contents.</param>
    /// <param name="properties">What the vault's file has apart from its contents, given to this one before it takes its place; null to leave it as made.</param>
    /// <param name="beforeFlush">Called with <paramref name="path"/> after the bytes and before the flush, so a test can fail the write as a full disk does.</param>
    /// <exception cref="IOException">The file exists or could not be written.</exception>
    internal static PendingFile Write(string path, byte[] bytes, KeptProperties? properties = null, Action<string>? beforeFlush = null)
    {
        // The pending file owns the handle and closes it.
#pragma warning disable CA2000
        var pending = new PendingFile(path, OperatingSystem.IsWindows() ? Held(path, properties?.IsEncrypted ?? false) : null);
#pragma warning restore CA2000

        try
        {
            if (pending._held is { } held)
            {
                RandomAccess.Write(held, bytes, fileOffset: 0);
                properties?.GiveTo(path, held);
                beforeFlush?.Invoke(path);
                RandomAccess.FlushToDisk(held);
                pending.Own = VaultFiles.Sighting.Of(path);
            }
            else
            {
                pending.Own = VaultFiles.WriteNew(path, bytes, beforeFlush, properties);
            }

            return pending;
        }
        catch
        {
            if (pending.IsHeld)
            {
                // No rename has been tried yet and the handle still holds the name.
                pending.Own = VaultFiles.Sighting.Of(path);
            }

            pending.Dispose();
            throw;
        }
    }

    /// <summary>Renames the file and flushes the rename to disk. Even an error can follow a rename that was made.</summary>
    /// <param name="destination">Its new path, in the same folder.</param>
    /// <param name="overwrite">Whether it replaces a file there.</param>
    /// <returns>Whether the rename is on disk, as <see cref="VaultFiles.Move"/> says.</returns>
    /// <exception cref="IOException">The rename was refused, with <see cref="VaultFiles.Move"/>'s errors.</exception>
    internal bool MoveTo(string destination, bool overwrite)
    {
        if (OperatingSystem.IsWindows() && _held is { } held)
        {
            switch (RefusedWith ?? RenameByHandle(held, destination, overwrite))
            {
                case 0:
                    _renamed = true;
                    Release();
                    return true;

                // Only a file system without a rename through a handle is asked by name. The rename may already have taken that name away.
                case 1 or 50 or 87 or 120 or 124:
                    if (Own is { Number: not 0 } own && !own.IsAt(Path))
                    {
                        throw new FileNotFoundException(null, Path);
                    }

                    Release();
                    break;

                case var refused:
                    throw VaultFiles.Refused(refused, Path, destination);
            }
        }

        var flushed = VaultFiles.Move(Path, destination, overwrite);
        _renamed = true;
        return flushed;
    }

    /// <summary>Closes the file and removes only a file still identifiable as ours at its temporary name.</summary>
    public void Dispose()
    {
        if (_renamed)
        {
            Release();
            return;
        }

        _renamed = true;

        if (OperatingSystem.IsWindows() && _held is { } held && Own is not { Number: 0 })
        {
            // The handle can be the vault's by now, even when the rename reported an error. While it is held nobody else can move the file, so
            // the name is looked at first, and the file goes before any program can open it.
            if (Own is { } own && own.IsAt(Path))
            {
                _ = SetFileInformationByHandle(held, _dispositionInformation, [1], 1);
            }

            Release();
            return;
        }

        Release();
        VaultFiles.Discard(Path, Own);
    }

    /// <summary>Opens the temporary name itself, without following a link, and holds it against a rename through the identity check and deletion.</summary>
    [SupportedOSPlatform("windows")]
    internal static void Discard(string path, VaultFiles.Sighting own)
    {
        using var file = CreateFile(
            VaultFiles.ForWindows(System.IO.Path.GetFullPath(path)), _readAttributesAndDelete, share: 0, security: 0, _openExisting, _openReparsePoint, template: 0);

        if (own.IsSameFile(VaultFiles.IdentityOf(file)))
        {
            _ = SetFileInformationByHandle(file, _dispositionInformation, [1], 1);
        }
    }

    private void Release()
    {
        _held?.Dispose();
        _held = null;
    }

    /// <summary>A handle that only asks what a file is, which no other program's handle can refuse; invalid when there is none.</summary>
    [SupportedOSPlatform("windows")]
    internal static SafeFileHandle Seen(string path) =>
        CreateFile(VaultFiles.ForWindows(System.IO.Path.GetFullPath(path)), access: 0, _shareAll, security: 0, _openExisting, _openReparsePoint, template: 0);

    /// <summary>A new file only this handle can write, rename or delete, or null where the file system has no such handle.</summary>
    /// <exception cref="IOException">The file could not be made: another is there, or the folder refuses it.</exception>
    [SupportedOSPlatform("windows")]
    private static SafeFileHandle? Held(string path, bool encrypted)
    {
        var held = CreateFile(
            VaultFiles.ForWindows(System.IO.Path.GetFullPath(path)), _readWriteDelete, _shareRead, security: 0, _createNew, _writeThrough | (encrypted ? _encrypted : _normal), template: 0);

        if (!held.IsInvalid)
        {
            return held;
        }

        var refused = Marshal.GetLastPInvokeError();
        held.Dispose();

        // A vault Windows can't encrypt again is still saved, as KDBX encrypts it either way.
        return encrypted ? Held(path, encrypted: false)
            : refused is 1 or 50 or 87 or 120 or 124 ? null
            : throw VaultFiles.Refused(refused, path, path);
    }

    /// <summary>Renames an open file through its handle.</summary>
    /// <returns>0, or the system's error.</returns>
    [SupportedOSPlatform("windows")]
    private static int RenameByHandle(SafeFileHandle held, string destination, bool overwrite)
    {
        // FILE_RENAME_INFO: whether it replaces, a folder's handle that stays empty, the name's length in bytes, the name.
        var name = Encoding.Unicode.GetBytes(VaultFiles.ForWindows(System.IO.Path.GetFullPath(destination)));
        var length = 2 * nint.Size;
        var information = new byte[length + sizeof(int) + name.Length + sizeof(char)];
        information[0] = overwrite ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(information.AsSpan(length), name.Length);
        name.CopyTo(information, length + sizeof(int));
        return SetFileInformationByHandle(held, _renameInformation, information, (uint)information.Length) ? 0 : Marshal.GetLastPInvokeError();
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] information, uint size);
}
