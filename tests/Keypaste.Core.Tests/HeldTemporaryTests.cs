using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Keypaste.Core.Internal;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Another program that opens a save's temporary file to delete or move it. Windows does so to the open file whatever its name is by
/// then, so it could take the vault the file has become.
/// </summary>
[Trait("Level", "Integration")]
public sealed class HeldTemporaryTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-held-temporary-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Every way a save replaces the vault, with every act of the other program at every moment.</summary>
    public static TheoryData<bool, bool, bool, Moment> Cases()
    {
        TheoryData<bool, bool, bool, Moment> cases = [];

        foreach (var kind in Enumerable.Range(0, 8))
        {
            foreach (var when in Enum.GetValues<Moment>())
            {
                cases.Add((kind & 1) != 0, (kind & 2) != 0, (kind & 4) != 0, when);
            }
        }

        return cases;
    }

    /// <summary>Whether the save makes a transaction or a plain rename, whether the vault is there or was taken meanwhile, and whenever the other program tries, the saved vault stays at its path.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_another_program_opens_before_the_rename_is_never_the_vault_after_it(bool longPath, bool vaultGone, bool moves, Moment when)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Other systems delete and move by name, not the open file.");
        }

        // A path too long for a transaction is replaced by a plain rename.
        var home = Path.Combine(_directory, longPath ? Path.Combine(new string('a', 100), new string('b', 100), new string('c', 60)) : "short");
        Directory.CreateDirectory(home);
        var path = Path.Combine(home, "vault.kdbx");
        var taken = Path.Combine(home, "taken.kdbx");

        using (var made = ClaimedVault.Create(path, _master))
        {
            made.AddEntry(new VaultEntry { Title = "before", Password = "p" });
            made.Save();
        }

        using var vault = ClaimedVault.Open(path, _master);
        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });
        string? written = null;
        var tried = 0;
        List<(string Name, SafeFileHandle Handle)> held = [];

        void Hold(Moment now)
        {
            tried += now == when ? 1 : 0;

            foreach (var name in now == when ? new[] { written!, path + KeePassInterop.StrandedTemporarySuffix }.Distinct() : [])
            {
                // Closed below, once the other program has done with it what it opened it for.
#pragma warning disable CA2000
                if (Opened(name) is { } opened)
                {
                    // The transaction's own file may be opened, and Windows then refuses the transaction; the file beside the vault never.
                    Assert.NotEqual(path + KeePassInterop.StrandedTemporarySuffix, name);
                    held.Add((name, opened));
                }
#pragma warning restore CA2000
            }
        }

        vault.WhileWriting = file =>
        {
            written = file;

            if (vaultGone && File.Exists(path))
            {
                File.Move(path, Path.Combine(home, "gone.kdbx"));
            }

            Hold(Moment.WhileWritten);
        };
        vault.WhenWritten = () => Hold(Moment.OnceWritten);
        vault.BeforeLastLook = () => Hold(Moment.AtTheLastLook);

        vault.SaveWaiting(_ => { });

        foreach (var (name, opened) in held)
        {
            using (opened)
            {
                // A refused transaction's file is gone by now, and with it what the other program could do.
                Assert.True((moves ? Moved(opened, taken) : Deleted(opened)) || !File.Exists(name), "the other program's act was refused");
            }
        }

        Assert.True(tried > 0 || (vaultGone && when == Moment.AtTheLastLook), "the other program never tried");
        Assert.True(File.Exists(path), $"the vault is gone; the other program had {held.Count} handles");
        using var saved = ClaimedVault.Open(path, _master);
        Assert.NotNull(saved.Find("mine"));
        Assert.Empty(Directory.GetFiles(home, "*.tmp"));
    }

    /// <summary>What another program opens of a restore's file before the rename is never the restored vault after it.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_restored_vault_stays_whatever_another_program_opened_before(bool moves, bool atTheLastLook)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Other systems delete and move by name, not the open file.");
        }

        var path = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.Save();
            vault.AddEntry(new VaultEntry { Title = "after", Password = "p" });
            vault.Save();
        }

        var backup = VaultBackups.List(path)[0];
        var chosen = File.ReadAllBytes(backup.Path);
        string? staged = null;
        SafeFileHandle? opened = null;

        ClaimedVault.Restore(
            VaultBackups.Inspect(path, backup, _master),
            beforeReplacing: file =>
            {
                staged = file;
                opened = atTheLastLook ? null : Opened(file);
            },
            waitBetweenAttempts: _ => { },
            beforeLastLook: () => opened ??= Opened(staged!));

        using (opened)
        {
            if (opened is not null)
            {
                _ = moves ? Moved(opened, Path.Combine(_directory, "taken.kdbx")) : Deleted(opened);
            }
        }

        Assert.True(File.Exists(path), $"the vault is gone; the other program had {(opened is null ? "no handle" : "a handle")}");
        Assert.Equal(chosen, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>The new file is hidden, encrypted and dated as the one it replaced, whichever way the save replaces it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_save_keeps_what_the_old_file_was(bool longPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows files are hidden, encrypted by the system and dated apart from their contents.");
            return;
        }

        var home = Path.Combine(_directory, longPath ? Path.Combine(new string('a', 100), new string('b', 100), new string('c', 60)) : "short");
        Directory.CreateDirectory(home);
        var path = Path.Combine(home, "vault.kdbx");

        using (var made = ClaimedVault.Create(path, _master))
        {
            made.Save();
        }

        var encrypted = IsEncrypted(path);
        var created = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetCreationTimeUtc(path, created);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        using var vault = ClaimedVault.Open(path, _master);
        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });

        vault.Save();

        var after = File.GetAttributes(path);
        Assert.True(after.HasFlag(FileAttributes.Hidden));
        Assert.Equal(encrypted, after.HasFlag(FileAttributes.Encrypted));
        Assert.Equal(created, File.GetCreationTimeUtc(path));
    }

    /// <summary>No other program can delete or move the file until it is renamed, while one that only reads still can.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pending_file_shares_reading_alone_until_it_is_renamed(bool renames)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Other systems delete and move by name, not the open file.");
        }

        var path = Path.Combine(_directory, "pending.tmp");
        var target = Path.Combine(_directory, "target.kdbx");
        File.WriteAllBytes(target, [9]);

        using (var pending = PendingFile.Write(path, [1, 2, 3]))
        {
            using (var opened = Opened(path))
            {
                Assert.Null(opened);
            }

            Assert.Throws<IOException>(() => File.Delete(path));
            Assert.Equal([1, 2, 3], VaultFiles.ReadAllBytes(path));

            if (renames)
            {
                Assert.True(pending.MoveTo(target, overwrite: true));
            }
        }

        Assert.False(File.Exists(path));
        Assert.Equal(renames ? [1, 2, 3] : [9], File.ReadAllBytes(target));
    }

    /// <summary>A file system that can't rename through a handle is asked by name; any other refusal leaves the file held, for the next try, and the target as it was.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(50, true)]
    [InlineData(87, true)]
    [InlineData(5, false)]
    [InlineData(32, false)]
    [InlineData(6800, false)]
    public void Only_a_file_system_without_a_rename_by_handle_is_asked_by_name(int error, bool byName)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Other systems rename by name alone.");
        }

        var path = Path.Combine(_directory, "pending.tmp");
        var target = Path.Combine(_directory, "target.kdbx");
        File.WriteAllBytes(target, [9]);
        using var pending = PendingFile.Write(path, [1, 2, 3]);
        pending.RefusedWith = error;

        if (byName)
        {
            Assert.True(pending.MoveTo(target, overwrite: true));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
            return;
        }

        Assert.ThrowsAny<Exception>(() => pending.MoveTo(target, overwrite: true));

        Assert.True(pending.IsHeld);

        using (var opened = Opened(path))
        {
            Assert.Null(opened);
        }

        Assert.Equal([9], File.ReadAllBytes(target));

        pending.RefusedWith = null;
        Assert.True(pending.MoveTo(target, overwrite: true));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
    }

    /// <summary>Windows can rename the file and then report an error. Closing the handle must leave the vault where it is.</summary>
    [Fact]
    public void A_rename_told_as_refused_that_was_made_keeps_the_vault()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows renames through the open handle.");
        }

        var target = Path.Combine(_directory, "vault.kdbx");
        File.WriteAllBytes(target, [9]);
        VaultPlacement placement = new(target, [1, 2, 3]);

        using (var pending = placement.Write(target + ".tmp"))
        {
            // Make the rename on the very handle whose call then reports an I/O error.
            var held = (SafeFileHandle)typeof(PendingFile).GetField("_held", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pending)!;
            Assert.True(Moved(held, target, overwrite: true));
            pending.RefusedWith = 1117;

            Assert.Throws<IOException>(() => placement.Put(pending, target, overwrite: true));
            Assert.True(placement.IsThereAfterAll());
        }

        Assert.Equal(placement.Bytes, File.ReadAllBytes(target));
    }

    /// <summary>A vault another program has open is replaced by neither rename, so nothing that saved by name fails through the handle.</summary>
    [Theory]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)]
    [InlineData(FileShare.Read)]
    public void A_file_another_program_has_open_is_replaced_by_neither_rename(FileShare share)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Other systems replace an open file.");
        }

        var target = Path.Combine(_directory, "target.kdbx");
        var named = Path.Combine(_directory, "named.tmp");
        File.WriteAllBytes(target, [9]);
        File.WriteAllBytes(named, [4]);
        using var pending = PendingFile.Write(Path.Combine(_directory, "pending.tmp"), [1, 2, 3]);

        using (new FileStream(target, FileMode.Open, FileAccess.Read, share))
        {
            var byHandle = Assert.ThrowsAny<Exception>(() => pending.MoveTo(target, overwrite: true));
            var byName = Assert.ThrowsAny<Exception>(() => VaultFiles.Move(named, target, overwrite: true));
            Assert.Equal(byName.HResult, byHandle.HResult);
        }

        Assert.True(pending.MoveTo(target, overwrite: true));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
    }

    /// <summary>Whatever ends a rename, the file is closed and gone with its owner, so the next save can use the name.</summary>
    [Fact]
    public void A_rename_that_throws_leaves_no_open_file()
    {
        var path = Path.Combine(_directory, "pending.tmp");

        using (var pending = PendingFile.Write(path, [1, 2, 3]))
        {
            Assert.ThrowsAny<ArgumentException>(() => pending.MoveTo("nul\0name", overwrite: true));
        }

        Assert.False(File.Exists(path));
        PendingFile.Write(path, [4]).Dispose();
    }

    /// <summary>What the other program does in these tests does take a file that was renamed by its name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_opened_before_its_rename_by_name_goes_with_the_other_program(bool moves)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Other systems delete and move by name, not the open file.");
        }

        var path = Path.Combine(_directory, "named.tmp");
        var target = Path.Combine(_directory, "target.kdbx");
        File.WriteAllBytes(path, [1, 2, 3]);

        using (var opened = Opened(path)!)
        {
            VaultFiles.Move(path, target, overwrite: true);
            Assert.True(File.Exists(target));
            Assert.True(moves ? Moved(opened, Path.Combine(_directory, "taken.kdbx")) : Deleted(opened));
        }

        Assert.False(File.Exists(target));
    }

    /// <summary>While one program goes on reading the vault and another waits for the temporary file, no save told as saved is gone after.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_vault_told_saved_stays_beside_a_busy_reader_and_a_program_that_keeps_asking(bool reads)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Other systems delete and move by name, not the open file.");
        }

        var home = Directory.CreateDirectory(Path.Combine(_directory, new string('a', 100), new string('b', 100), new string('c', 60))).FullName;
        var path = Path.Combine(home, "vault.kdbx");

        using (var made = ClaimedVault.Create(path, _master))
        {
            made.Save();
        }

        using var vault = ClaimedVault.Open(path, _master);
        var (told, asked, got) = (0, 0, 0);

        for (var round = 0; round < 200; round++)
        {
            vault.AddEntry(new VaultEntry { Title = $"entry {round}", Password = "p" });
            using var ended = new CancellationTokenSource();
            SafeFileHandle? caught = null;
            var reader = new Thread(() =>
            {
                while (reads && !ended.IsCancellationRequested)
                {
                    try
                    {
                        VaultFiles.OpenRead(path).Dispose();
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            });
            var asker = new Thread(() =>
            {
                while (caught is null && !ended.IsCancellationRequested)
                {
                    caught = Opened(path + KeePassInterop.StrandedTemporarySuffix);
                    Interlocked.Increment(ref asked);
                }
            });
            reader.Start();
            asker.Start();

            var refused = Record.Exception(() => vault.SaveWaiting(_ => { }));
            ended.Cancel();
            reader.Join();
            asker.Join();
            told += refused is null ? 1 : 0;

            using (caught)
            {
                if (caught is not null)
                {
                    got++;
                    Deleted(caught);
                }
            }

            Assert.True(File.Exists(path), $"round {round}: the vault is gone, told {(refused is null ? "saved" : refused.Message)}");
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"told saved {told} of 200, asked {asked} times, got the file {got} times");
        Assert.True(told > 0);
        Assert.True(asked > 200);
        Assert.Equal(0, got);
    }

    /// <summary>A transaction Windows refused leaves no file of its own as the same bytes are written beside the vault, so a disk with room for one copy is enough.</summary>
    [Fact]
    public void A_refused_transactions_file_is_gone_before_the_next_is_written()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows makes a transaction.");
        }

        var path = Path.Combine(_directory, "vault.kdbx");

        using (var made = ClaimedVault.Create(path, _master))
        {
            made.Save();
        }

        using var vault = ClaimedVault.Open(path, _master);
        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });
        List<string> written = [];
        SafeFileHandle? opened = null;
        bool? left = null;
        vault.WhileWriting = file =>
        {
            written.Add(file);
            left = written.Count == 2 ? File.Exists(written[0]) : left;
        };
        vault.WhenWritten = () => opened ??= Opened(written[0]);

        vault.SaveWaiting(_ => { });
        opened?.Dispose();

        if (written.Count == 1)
        {
            Assert.Skip("This volume makes no transactions, or this Windows did not refuse one.");
        }

        Assert.False(left);
        using var saved = Vault.OpenReadOnly(path, _master);
        Assert.NotNull(saved.Find("mine"));
    }

    /// <summary>When the other program tries to open the file.</summary>
    public enum Moment
    {
        /// <summary>While the save still writes it.</summary>
        WhileWritten,

        /// <summary>Once it is written, before the save replaces the vault.</summary>
        OnceWritten,

        /// <summary>At the save's last look, directly before the rename.</summary>
        AtTheLastLook,
    }

    private const uint _delete = 0x10000;
    private const uint _shareAll = 7;
    private const uint _openExisting = 3;
    private const int _renameInformation = 3;
    private const int _dispositionInformation = 4;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsEncrypted(string path)
    {
        try
        {
            File.Encrypt(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Some editions and file systems have no encryption of their own.
            return false;
        }
    }

    private static SafeFileHandle? Opened(string path)
    {
        var opened = CreateFile(VaultFiles.ForWindows(Path.GetFullPath(path)), _delete, _shareAll, 0, _openExisting, 0, 0);

        if (!opened.IsInvalid)
        {
            return opened;
        }

        opened.Dispose();
        return null;
    }

    private static bool Deleted(SafeFileHandle opened) => SetFileInformationByHandle(opened, _dispositionInformation, [1], 1);

    private static bool Moved(SafeFileHandle opened, string destination, bool overwrite = false)
    {
        var name = Encoding.Unicode.GetBytes(VaultFiles.ForWindows(Path.GetFullPath(destination)));
        var length = 2 * nint.Size;
        var information = new byte[length + sizeof(int) + name.Length + sizeof(char)];
        information[0] = overwrite ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(information.AsSpan(length), name.Length);
        name.CopyTo(information, length + sizeof(int));
        return SetFileInformationByHandle(opened, _renameInformation, information, (uint)information.Length);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] information, uint size);
}
