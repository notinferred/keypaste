using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The tags a tag picker offers: every tag the vault's items carry, each once, and none of keypaste's own records.</summary>
[Trait("Level", "Integration")]
public sealed class TagsInUseTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-tags-in-use-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Every_tag_an_item_carries_is_listed_once_in_order_but_a_malformed_project_tag_and_reserved_groups_are_not()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), "correct horse battery staple");
        vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work" });
        vault.AddEntry(new VaultEntry { Title = "gmail" });
        vault.AddEntry(new VaultEntry { Title = "record", GroupPath = ReservedGroups.Agents });
        vault.AddTag(new EntryName("Work", "github"), "work");
        vault.AddTag(new EntryName("Work", "github"), "env:billing:prod");
        vault.AddTag(new EntryName(string.Empty, "gmail"), "work");
        vault.AddTag(new EntryName(string.Empty, "gmail"), "Personal");
        vault.AddTag(new EntryName(string.Empty, "gmail"), "Env:billing:qa");
        vault.AddTag(new EntryName(ReservedGroups.Agents, "record"), "secret-label");

        Assert.Equal(["Personal", "env:billing:prod", "work"], TagsInUse.Of(vault));
    }
}
