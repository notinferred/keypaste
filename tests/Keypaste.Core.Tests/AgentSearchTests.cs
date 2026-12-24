using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a search over a real vault gives an agent first.</summary>
[Trait("Level", "Integration")]
public sealed class AgentSearchTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-agent-search-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;

    public AgentSearchTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = "Aardvark", Title = "GITHUB_TOKEN", Password = "titled" });
        _vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "Deploy", Password = "deploy" });
        Assert.True(_vault.SetFields(new EntryName("Work", "Deploy"), [new FieldWrite("GITHUB_TOKEN", "token")]));
        _vault.Save();
    }

    public void Dispose()
    {
        _vault.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>The item holding the variable is first, above one titled with it.</summary>
    [Fact]
    public async Task The_item_with_a_field_of_exactly_the_name_searched_for_is_first()
    {
        var handler = new Approval.ApproverHandler(new Approval.VaultCredentialSource(() => _vault), new Approval.VaultEntryNameLister(() => _vault), _fixture.Gate, _fixture.Rules);

        var found = await handler.FindAsync(new FindRequest(["**"], "GITHUB_TOKEN", null, null, null), "conn-1", TestContext.Current.CancellationToken);

        Assert.Equal(["Deploy", "GITHUB_TOKEN"], found.Found.Select(item => item.Entry.Listing.Name.Title));
    }
}
