using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A vault's groups as folders: one level deep, nested ones named by their path, keypaste's and projects' groups left out.</summary>
[Trait("Level", "Integration")]
public sealed class VaultFoldersTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-folders-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Nested_groups_show_as_one_folder_per_path_with_their_own_counts_and_reserved_groups_do_not()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work/AWS", Title = "console" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work/AWS", Title = "billing" });
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = "STRIPE_KEY" });
        vault.AddEntry(new VaultEntry { Title = "wiki" });
        vault.CreateGroup(string.Empty, "Personal", out _);

        var folders = VaultFolders.Read(vault);

        Assert.Equal(
            [new VaultFolder("Personal", "Personal", 0), new VaultFolder("Work", "Work", 1), new VaultFolder("Work/AWS", "Work / AWS", 2)],
            folders);
        Assert.Equal(["Work", "Work/AWS"], VaultFolders.Beneath(folders, "Work").Select(folder => folder.GroupPath));
    }

    [Fact]
    public void Keypastes_own_groups_and_the_env_group_are_not_folders()
    {
        Assert.False(VaultFolders.IsFolder(string.Empty));
        Assert.False(VaultFolders.IsFolder(".keypaste/agents"));
        Assert.False(VaultFolders.IsFolder("env"));
        Assert.False(VaultFolders.IsFolder("env/billing"));
        Assert.True(VaultFolders.IsFolder("environment"));
        Assert.True(VaultFolders.IsFolder("Work/env"));
    }

    [Fact]
    public void A_folders_name_scrubs_each_part_and_its_leaf_is_its_own_name()
    {
        Assert.Equal("Work / AWS", VaultFolders.NameOf("Work/AWS"));
        Assert.Equal("AWS", VaultFolders.LeafOf("Work/AWS"));
        Assert.Equal("Work", VaultFolders.LeafOf("Work"));
        Assert.DoesNotContain('‮', VaultFolders.NameOf("Work/‮evil"));
    }
}
