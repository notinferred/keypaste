using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A production item asked for by itself, through a real vault: its tag changes nothing of how a read of its value is decided.</summary>
[Trait("Level", "Integration")]
public sealed class ProductionItemTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly CancellationToken _token = CancellationToken.None;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-production-item-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task A_production_item_is_decided_as_any_other()
    {
        using var vault = Seeded();
        using var fixture = new ApproverFixture();
        var source = new VaultCredentialSource(() => vault);
        var handler = new ApproverHandler(source, new VaultEntryNameLister(() => vault), fixture.Gate, fixture.Rules);
        fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var first = await handler.RequestAsync(Request("services/Database"), "conn-1", _token);
        var second = await handler.RequestAsync(Request("services/Database"), "conn-1", _token);

        fixture.Rules.Rules = TestRules.Open.Letting(FieldType.Secret);
        var third = await handler.RequestAsync(Request("services/Database"), "conn-1", _token);

        Assert.Equal([AuditMethod.Prompt, AuditMethod.Prompt, AuditMethod.Allowed], [first.Method, second.Method, third.Method]);
        Assert.Equal(2, fixture.Channel.Asked);
    }

    private Vault Seeded()
    {
        var vault = ClaimedVault.Create(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx"), _master);
        Add(vault, "services", "Database", "env:billing:prod");
        vault.Save();
        return vault;
    }

    private static void Add(Vault vault, string group, string title, params string[] tags)
    {
        vault.AddEntry(new VaultEntry { GroupPath = group, Title = title, Password = title + "-password" });

        foreach (var tag in tags)
        {
            vault.AddTag(new EntryName(group, title), tag);
        }
    }

    private static CredentialRequest Request(string entry) => new()
    {
        Entry = entry,
        Field = "password",
        Reason = "deploy billing",
        Exposure = ["services/**"],
        ClientName = "claude-code",
        ClientLabel = ApproverFixture.Agent,
    };
}
