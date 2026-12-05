using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// keypaste's own groups are left out of every whole-vault read unless a caller asks for them, so no
/// front end has to filter them.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultReservedReadTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-reserved-read-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Reads_leave_out_keypastes_own_groups_by_default()
    {
        using var vault = Seeded();

        Assert.Equal(["Work/github"], vault.ReadEntries().Select(entry => entry.Path));
        Assert.Equal(["Work"], vault.ReadGroupPaths());
        Assert.Equal([new EntryName("Work", "github")], vault.Search(string.Empty).Select(match => match.Name));
        Assert.Empty(vault.Search("record"));
    }

    [Fact]
    public void Reads_include_keypastes_own_groups_when_asked()
    {
        using var vault = Seeded();

        Assert.Equal(3, vault.ReadEntries(includeReserved: true).Count);
        Assert.Contains(ReservedGroups.Tokens, vault.ReadGroupPaths(includeReserved: true));
        Assert.Contains(".Keypaste/shares", vault.ReadGroupPaths(includeReserved: true));
        Assert.Equal(2, vault.Search("record", includeReserved: true).Count);
    }

    /// <summary>
    /// 1.0.1 removed scoped tokens, but a vault 1.0.0 minted one in still opens and saves with the record whole, since a computer
    /// still on 1.0.0 may verify it (SECURITY law 14): nothing reads it any more, and nothing drops it.
    /// </summary>
    [Fact]
    public void A_scoped_token_record_from_1_0_0_stays_whole_through_open_edit_and_save()
    {
        var path = Path.Combine(_directory, "token.kdbx");
        var record = new VaultEntry
        {
            GroupPath = ReservedGroups.Tokens,
            Title = "t7d2e",
            Username = "ci-staging",
            Password = "verifier-bytes-in-base64",
            Notes = """{"v":1,"scopes":["read:acme-api/staging/*"],"created":"2026-11-01T00:00:00Z","expires":"2026-12-01T00:00:00Z","allowProd":false}""",
        };
        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "pw" });
            vault.AddEntry(record);
            vault.Save();
        }

        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.UpdateEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "changed" });
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, _master);
        var kept = Assert.Single(reopened.ReadEntries(includeReserved: true), entry => entry.GroupPath == ReservedGroups.Tokens);
        Assert.Equal(
            (record.Title, record.Username, record.Password, record.Notes),
            (kept.Title, kept.Username, kept.Password, kept.Notes));
        Assert.Equal("changed", reopened.Find(new EntryName("Work", "github"))!.Password);
    }

    private Vault Seeded()
    {
        var vault = ClaimedVault.Create(Path.Combine(_directory, "reserved.kdbx"), _master);
        vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "pw" });
        vault.AddEntry(new VaultEntry { Title = "token record", GroupPath = ReservedGroups.Tokens, Password = "verifier" });
        vault.AddEntry(new VaultEntry { Title = "share record", GroupPath = ".Keypaste/shares", Password = "revoke" });
        return vault;
    }
}
