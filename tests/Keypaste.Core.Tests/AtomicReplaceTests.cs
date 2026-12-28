using KeePassLib.Serialization;
using Keypaste.Core.Internal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A save that fails at its last step leaves the vault it was replacing at the vault's path.
/// </summary>
/// <remarks>
/// Upstream KeePassLib deleted the vault and then renamed the new file to its name, so a failure or
/// a crash between the two left nothing at the path. keypaste moves the new file over the vault in one
/// rename (KEYPASTE_ATOMIC_REPLACE), and its own saves take nothing of KeePassLib's but a Windows transaction,
/// which replaces the vault or leaves it.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class AtomicReplaceTests : IDisposable
{
    private const string _windowsTransacts =
        "Windows commits through Transactional NTFS where it can, which this test does not reach.";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-atomic-replace-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_commit_whose_move_fails_leaves_the_vault_in_place()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip(_windowsTransacts);
        }

        var path = Path.Combine(_directory, "vault.kdbx");
        File.WriteAllBytes(path, [1, 2, 3]);

        using (var transaction = new FileTransactionEx(IOConnectionInfo.FromPath(path), true))
        {
            using (var written = transaction.OpenWrite())
            {
                written.Write([4, 5, 6]);
            }

            // Nothing is left to move, so the commit's last step fails.
            File.Delete(path + ".tmp");

            Assert.ThrowsAny<IOException>(transaction.CommitWrite);
        }

        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
    }

    /// <summary>A vault that is gone as a transaction commits is an error: nothing was replaced, and the new file would carry another folder's access rules.</summary>
    [Fact]
    public void A_transaction_whose_vault_is_gone_is_an_error() => Alone(() =>
    {
        var path = Path.Combine(_directory, "gone.kdbx");
        File.WriteAllBytes(path, [1, 2, 3]);
        using var transaction = Written(path);
        File.Delete(path);

        Assert.Throws<FileNotFoundException>(() => transaction.CommitTransaction(() => { }));

        Assert.False(File.Exists(path));
    });

    /// <summary>A transaction Windows refuses leaves the vault as it was and nothing it wrote, and one its caller refuses does too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refused_transaction_leaves_the_vault_and_no_file_of_its_own(bool byItsCaller) => Alone(() =>
    {
        var path = Path.Combine(_directory, "refused.kdbx");
        File.WriteAllBytes(path, [1, 2, 3]);
        File.WriteAllBytes(path + ".tmp", [7]);
        string? written = null;
        using var transaction = Written(path, file => written = file);

        if (byItsCaller)
        {
            Assert.Throws<InvalidDataException>(() => transaction.CommitTransaction(() => throw new InvalidDataException()));
        }
        else
        {
            // Another program's handle that shares no deletion keeps the file from being moved.
            using var held = new FileStream(written!, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.False(transaction.CommitTransaction(() => { }));
        }

        transaction.Dispose();
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Equal([7], File.ReadAllBytes(path + ".tmp"));
        Assert.False(File.Exists(written));
    });

    // Two transacted files made at once in one folder can refuse each other their short name, so a save's gate is held meanwhile, as every save does.
    private static void Alone(Action test) => KeePassInterop.WhileNoSaveReplaces(() =>
    {
        test();
        return true;
    });

    private static FileTransactionEx Written(string path, Action<string>? told = null)
    {
        FileTransactionEx transaction = new(IOConnectionInfo.FromPath(path), true);

        if (!transaction.IsTransactedMove)
        {
            transaction.Dispose();
            Assert.Skip("Only Windows makes a transaction, where the volume has them.");
        }

        using var written = (FileStream)transaction.OpenWrite();
        written.Write([4, 5, 6]);
        told?.Invoke(written.Name);
        return transaction;
    }

    [Fact]
    public void A_transaction_handed_a_symbolic_link_writes_through_it_and_keeps_the_link()
    {
        var target = Path.Combine(_directory, "vault.kdbx");
        File.WriteAllBytes(target, [1, 2, 3]);
        var link = VaultSaveTests.Link(Path.Combine(_directory, "link.kdbx"), target);

        using (var transaction = new FileTransactionEx(IOConnectionInfo.FromPath(link), true))
        {
            using (var written = transaction.OpenWrite())
            {
                written.Write([4, 5, 6]);
            }

            transaction.CommitWrite();
        }

        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Equal([4, 5, 6], File.ReadAllBytes(target));
    }

    [Fact]
    public void A_commit_replaces_the_vault_with_what_was_written()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip(_windowsTransacts);
        }

        var path = Path.Combine(_directory, "vault.kdbx");
        File.WriteAllBytes(path, [1, 2, 3]);

        using (var transaction = new FileTransactionEx(IOConnectionInfo.FromPath(path), true))
        {
            using (var written = transaction.OpenWrite())
            {
                written.Write([4, 5, 6]);
            }

            transaction.CommitWrite();
        }

        Assert.Equal([4, 5, 6], File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".tmp"));
    }
}
