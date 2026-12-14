using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A custom field typed One-time code, under a name no TOTP is read from, meets an agent as its current code and never as
/// its setup key, whatever the rule.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TypedOneTimeCodeReleaseTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _field = "GITHUB_2FA";

    // RFC 6238 Appendix B's SHA-1 seed in base32, whose 6-digit code at 1111111109 s is 081804, with 1 s left.
    private const string _setupKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private const string _code = "081804";

    private static readonly EntryName _github = new(string.Empty, "GitHub");
    private static readonly DateTimeOffset _at09 = DateTimeOffset.FromUnixTimeSeconds(1111111109);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-typed-otp-").FullName;
    private readonly Vault _vault;

    public TypedOneTimeCodeReleaseTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        _vault.CreateEntry(
            new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "SENTINEL-TYPED-OTP-PASSWORD" },
            [new FieldWrite(_field, _setupKey, Type: FieldType.OneTimeCode)],
            []);
        _vault.Save();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void The_source_reads_the_current_code_never_the_setup_key()
    {
        var source = new VaultCredentialSource(() => _vault, new ManualClock(_at09));

        var read = source.TryRead(_github, _field, out var released, out var failure, out _);

        using (released)
        {
            Assert.True(read);
            Assert.Equal(CredentialFailure.None, failure);
            Assert.Equal(_code, released!.Value.ToString());
            Assert.Equal(TimeSpan.FromSeconds(1), released.CurrentFor);
        }
    }

    [Fact]
    public async Task An_asked_request_releases_the_current_code_never_the_setup_key()
    {
        using var approver = new Approver(_vault);
        approver.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await approver.Handler.RequestAsync(Request(), "conn-1", Token);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (reply.Decision, reply.Method));
        Assert.Equal(_code, reply.Value);
        Assert.All(approver.Narration, line => Assert.DoesNotContain(_setupKey, line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Custom_fields_allowed_release_the_current_code_unasked_never_the_setup_key()
    {
        using var approver = new Approver(_vault, AgentRules.Defaults.Allowing(FieldCategory.CustomField, confirmed: true));

        var reply = await approver.Handler.RequestAsync(Request(), "conn-1", Token);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (reply.Decision, reply.Method));
        Assert.Equal(_code, reply.Value);
        Assert.Equal(0, approver.Channel.Asked);
    }

    private static CredentialRequest Request() => new()
    {
        Entry = _github.Title,
        Field = _field,
        Reason = "sign in to finish the deploy",
        Exposure = ["**"],
        ClientName = "claude-code",
        ClientLabel = "claude-code",
    };

    /// <summary>A real handler and source over the real vault on one clock at 1111111109 s, with only the person faked.</summary>
    private sealed class Approver : IDisposable
    {
        internal Approver(Vault vault, AgentRules? rules = null)
        {
            Rules.Rules = rules ?? AgentRules.Defaults;
            Gate = new ApprovalGate(Channel, Clock, ApprovalLimits.Default);
            Handler = new ApproverHandler(
                new VaultCredentialSource(() => vault, Clock),
                new VaultEntryNameLister(() => vault),
                Gate,
                Rules,
                Narration.Add);
        }

        internal FakeAgentRules Rules { get; } = new();

        internal FakeChannel Channel { get; } = new();

        internal ManualClock Clock { get; } = new(_at09);

        internal ApprovalGate Gate { get; }

        internal ApproverHandler Handler { get; }

        internal List<string> Narration { get; } = [];

        public void Dispose()
        {
            Gate.Dispose();
        }
    }
}
