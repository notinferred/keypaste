using Keypaste.Messages.Requests;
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

    private Approval.ApproverHandler Handler() => new(new Approval.VaultCredentialSource(() => _vault), new Approval.VaultEntryNameLister(() => _vault), _fixture.Gate, _fixture.Rules);

    /// <summary>The best match may be the last item of a large vault, and the count is of all of them.</summary>
    [Fact]
    public async Task A_search_reads_every_item_of_a_large_vault()
    {
        for (var n = 0; n < 5_000; n++)
        {
            _vault.AddEntry(new VaultEntry { GroupPath = "Bulk", Title = $"Service {n:0000}", Password = "p" });
        }

        _vault.AddEntry(new VaultEntry { GroupPath = "Zoo", Title = "Service last", Password = "p" });
        Assert.True(_vault.SetFields(new EntryName("Zoo", "Service last"), [new FieldWrite("LAST_TOKEN", "token")]));
        _vault.Save();
        var handler = Handler();
        FindRequest Asking(string text) => new(["**"], text, null, null, null) { ClientLabel = ApproverFixture.Agent, Limit = AccessIndex.MaximumShown };

        var variable = await handler.FindAsync(Asking("LAST_TOKEN"), "conn-1", TestContext.Current.CancellationToken);
        var all = await handler.FindAsync(Asking("service"), "conn-1", TestContext.Current.CancellationToken);
        var tail = await handler.FindAsync(
            Asking("service") with { Skip = 5_000, After = EntryHandle.For(new EntryName("Bulk", "Service 4999") { Uuid = _vault.EntryUuid(new EntryName("Bulk", "Service 4999")) }) },
            "conn-1",
            TestContext.Current.CancellationToken);

        Assert.Equal("Service last", Assert.Single(variable.Found).Entry.Listing.Name.Title);
        Assert.Equal((5_001, 5), (all.Matched, all.Found.Count));
        Assert.Equal((5_001, 5_000, true), (tail.Matched, tail.Passed, tail.Complete));
        Assert.Equal("Service last", Assert.Single(tail.Found).Entry.Listing.Name.Title);
    }

    /// <summary>A variable that holds nothing is named as such, and asking for it is refused before a person is.</summary>
    [Fact]
    public async Task A_variable_without_a_value_is_found_and_never_put_to_a_person()
    {
        Assert.True(_vault.SetFields(new EntryName("Work", "Deploy"), [new FieldWrite("SPARE_TOKEN", string.Empty)]));
        _vault.Save();
        var handler = Handler();

        var found = Assert.Single((await handler.FindAsync(new FindRequest(["**"], "SPARE_TOKEN", null, null, null) { ClientLabel = ApproverFixture.Agent }, "conn-1", TestContext.Current.CancellationToken)).Found);
        var asked = await handler.RequestAsync(
            new CredentialRequest { Entry = EntryHandle.For(found.Entry.Listing.Name), Field = "SPARE_TOKEN", Reason = "deploy", Exposure = ["**"], ClientLabel = ApproverFixture.Agent },
            "conn-1",
            TestContext.Current.CancellationToken);

        Assert.Equal(["SPARE_TOKEN"], found.Entry.Listing.WithoutValue);
        Assert.DoesNotContain("SPARE_TOKEN", found.Entry.Listing.Fields);
        Assert.Equal(AuditMethod.InvalidRequest, asked.Method);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>The item holding the variable is first, above one titled with it.</summary>
    [Fact]
    public async Task The_item_with_a_field_of_exactly_the_name_searched_for_is_first()
    {
        var found = await Handler().FindAsync(new FindRequest(["**"], "GITHUB_TOKEN", null, null, null) { ClientLabel = ApproverFixture.Agent }, "conn-1", TestContext.Current.CancellationToken);

        Assert.Equal(["Deploy", "GITHUB_TOKEN"], found.Found.Select(item => item.Entry.Listing.Name.Title));
    }
}
