using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A field typed Private key or Passkey, whose release form is never, gives an agent nothing, whatever the answer or rule.</summary>
[Trait("Level", "Integration")]
public sealed class NeverReleasedTypesTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _key = "-----BEGIN PRIVATE KEY-----\nSENTINEL-NEVER-RELEASED\n-----END PRIVATE KEY-----";

    private static readonly EntryName _server = new(string.Empty, "Server");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-never-released-").FullName;
    private readonly Vault _vault;

    public NeverReleasedTypesTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        _vault.CreateEntry(
            new VaultEntry { Title = _server.Title, Password = "SENTINEL-NEVER-PASSWORD" },
            [
                new FieldWrite("DEPLOY_KEY", _key, Type: FieldType.PrivateKey),
                new FieldWrite("WEBAUTHN", _key, Type: FieldType.Passkey),
            ],
            []);
        _vault.Save();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("DEPLOY_KEY")]
    [InlineData("WEBAUTHN")]
    public void The_source_refuses_the_field(string field)
    {
        var read = new VaultCredentialSource(() => _vault).TryRead(_server, field, out var released, out var failure, out _);

        using (released)
        {
            Assert.False(read);
            Assert.Null(released);
            Assert.Equal(CredentialFailure.NoSuchField, failure);
        }
    }

    [Theory]
    [InlineData("DEPLOY_KEY")]
    [InlineData("WEBAUTHN")]
    public async Task An_approved_request_and_custom_fields_allowed_release_nothing(string field)
    {
        foreach (var rules in new[] { AgentRules.Defaults, AgentRules.Defaults.Allowing(FieldCategory.CustomField, confirmed: true) })
        {
            var channel = new FakeChannel { Answer = ApprovalAnswer.ApprovedOnce };
            using var gate = new ApprovalGate(channel, new ManualClock(), ApprovalLimits.Default);
            List<string> narration = [];
            var handler = new ApproverHandler(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), gate, new FakeAgentRules { Rules = rules }, narration.Add);

            var reply = await handler.RequestAsync(Request(field), "conn-1", Token);

            Assert.Equal(AuditDecision.Denied, reply.Decision);
            Assert.Null(reply.Value);
            Assert.All(narration, line => Assert.DoesNotContain("SENTINEL-NEVER-RELEASED", line, StringComparison.Ordinal));
        }
    }

    private static CredentialRequest Request(string field) => new()
    {
        Entry = _server.Title,
        Field = field,
        Reason = "deploy the release",
        Exposure = ["**"],
        ClientName = "claude-code",
        ClientLabel = "claude-code",
    };
}
