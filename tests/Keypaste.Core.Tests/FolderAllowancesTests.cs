using Keypaste.Core.Agents;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The one Yes per folder (T-76): it holds only while its seal under the vault's key, this home and the vault's count holds; an edited,
/// copied or put-back file counts as no Yes, and a moved folder asks again.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FolderAllowancesTests : IDisposable
{
    private const string _projectId = "p4qz9kab";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-folders-").FullName;
    private readonly Vault _vault;
    private readonly FolderAllowances _allows;

    public FolderAllowancesTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        _vault.Save();
        Directory.CreateDirectory(Folder("myapp"));
        Directory.CreateDirectory(Folder("copy"));
        _allows = AllowsIn(_directory);
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_yes_is_kept_for_that_folder_and_project_with_its_verified_copy()
    {
        Assert.False(_allows.Allows(Folder("myapp"), _projectId));

        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, "[myapp id=p4qz9kab]", Now, out var problem), problem);

        Assert.True(_allows.Allows(Folder("myapp"), _projectId));
        Assert.True(AllowsIn(_directory).Allows(Folder("myapp") + Path.DirectorySeparatorChar, _projectId));
        Assert.Equal("[myapp id=p4qz9kab]", _allows.Of(Folder("myapp"))!.VerifiedCopy);
        Assert.False(_allows.Allows(Folder("myapp"), "zzzz9999"));
        Assert.Null(_allows.Ignored);
    }

    [Fact]
    public void A_copied_or_moved_folder_is_not_allowed_and_names_the_folder_that_is()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);

        Assert.False(_allows.Allows(Folder("copy"), _projectId));
        Assert.Equal(PathIdentity.Canonical(Folder("myapp")), _allows.AllowedElsewhere(Folder("copy"), _projectId));
    }

    [Fact]
    public void A_file_edited_outside_keypaste_counts_as_no_yes_and_says_so()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);
        var text = File.ReadAllText(_allows.Path);
        File.WriteAllText(_allows.Path, text.Replace("myapp", "copy", StringComparison.Ordinal));

        Assert.False(_allows.Allows(Folder("copy"), _projectId));
        Assert.False(_allows.Allows(Folder("myapp"), _projectId));
        Assert.Equal(FolderAllowances.IgnoredText, _allows.Ignored);
    }

    [Fact]
    public void A_file_put_back_from_before_a_removal_counts_as_no_yes()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);
        var before = File.ReadAllBytes(_allows.Path);
        Assert.True(_allows.TryRemove(Folder("myapp"), out problem), problem);

        File.WriteAllBytes(_allows.Path, before);

        Assert.False(_allows.Allows(Folder("myapp"), _projectId));
    }

    [Fact]
    public void A_file_copied_from_another_home_counts_as_no_yes_here()
    {
        var other = Path.Combine(_directory, "other-home");
        var there = AllowsIn(other);
        Assert.True(there.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);

        Directory.CreateDirectory(Path.GetDirectoryName(_allows.Path)!);
        File.Copy(there.Path, _allows.Path);

        Assert.False(_allows.Allows(Folder("myapp"), _projectId));
    }

    [Fact]
    public void Keeping_a_newer_copy_reseals_without_counting_and_the_yes_stands()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, "first", Now, out var problem), problem);
        Assert.True(_allows.TryKeepCopy(Folder("myapp"), "second", Now, out problem), problem);

        Assert.True(_allows.Allows(Folder("myapp"), _projectId));
        Assert.Equal("second", _allows.Of(Folder("myapp"))!.VerifiedCopy);
        Assert.Equal(Now, _allows.Of(Folder("myapp"))!.VerifiedAt);
        Assert.False(_allows.TryKeepCopy(Folder("copy"), "third", Now, out _));
    }

    [Fact]
    public void Nothing_is_allowed_while_the_vault_is_locked()
    {
        Assert.True(_allows.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out var problem), problem);
        var locked = new FolderAllowances(_allows.Path, AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, VaultPath)), () => null, _ => AgentSave.Saved);

        Assert.False(locked.Allows(Folder("myapp"), _projectId));
        Assert.False(locked.TryAllow(Folder("myapp"), _projectId, string.Empty, Now, out problem));
        Assert.Equal("the vault is locked", problem);
    }

    private static DateTimeOffset Now => new(2026, 12, 3, 10, 14, 0, TimeSpan.Zero);

    private string Folder(string name) => Path.Combine(_directory, "code", name);

    private FolderAllowances AllowsIn(string home) => FolderAllowances.For(home, VaultIdentity.Of(home, VaultPath), () => _vault, edit =>
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    });
}
