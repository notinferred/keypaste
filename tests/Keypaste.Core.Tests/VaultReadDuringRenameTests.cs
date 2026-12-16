using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault is read while a save's rename still holds its name: on Windows that rename keeps a handle with delete access on the
/// file it moved, and keeps it writing while a write-through rename flushes, which a reader that does not share both is refused for.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultReadDuringRenameTests : IDisposable
{
    private const string _password = "read-during-rename-master-pw";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-read-during-rename-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Every_read_of_a_vault_passes_a_rename_still_holding_its_name()
    {
        var path = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(path, _password))
        {
            vault.AddEntry(new VaultEntry { Title = "github", Password = "gh-secret" });
            vault.Save();
        }

        // Delete-on-close asks for delete access, as the rename's own handle has; the write access is its flush's.
        using var renaming = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose);

        var header = KdbxHeader.Read(path);
        Assert.Equal(4, header.FormatMajorVersion);

        // It answers false for a file it could not read, so it is compared with what the header says.
        var older = KdbxHeader.IsOlderThan41(path);
        Assert.True(older == (header.FormatMinorVersion == 0), $"KDBX 4.{header.FormatMinorVersion} read as older than 4.1: {older}");
        Assert.NotNull(SourceSnapshot.Digest(path));

        using var opened = ClaimedVault.Open(path, _password);
        Assert.Equal("gh-secret", opened.Find("github")?.Password);
    }
}
