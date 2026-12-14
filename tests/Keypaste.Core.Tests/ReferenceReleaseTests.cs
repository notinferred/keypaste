using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AutoType;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A Reference gives its source's value under the source's type and rule, as one credential whose prompt and log line name both fields;
/// one that leads nowhere is refused and never released as its text. A real vault, the owner's own authority and log, and only the person faked.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ReferenceReleaseTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _password = "SENTINEL-REF-PASSWORD";
    private const string _secretKey = "SENTINEL-REF-SECRET-KEY";
    private const string _privateKey = "SENTINEL-REF-PRIVATE-KEY";
    private const string _setupKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private const string _missing = "{REF:P@I:00000000000000000000000000000000}";

    private static readonly EntryName _stripe = new("work", "Stripe");
    private static readonly EntryName _demo = new("work", "demo");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-reference-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;

    public ReferenceReleaseTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            Assert.Equal(GroupOutcome.Created, created.CreateGroup(string.Empty, "work", out _));
            created.CreateEntry(
                new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title, Username = "acct_1", Password = _password, Url = "https://dashboard.stripe.com" },
                [
                    new FieldWrite("Secret key", _secretKey, Protect: true, FieldType.Secret),
                    new FieldWrite("GITHUB_2FA", _setupKey, Protect: true, FieldType.OneTimeCode),
                    new FieldWrite("DEPLOY_KEY", _privateKey, Protect: true, FieldType.PrivateKey),
                    new FieldWrite("Region", "eu-west-1", Protect: false, FieldType.Text),
                ],
                []);
            var stripe = _stripe with { Uuid = created.EntryUuid(_stripe) };
            created.CreateEntry(
                new VaultEntry { GroupPath = _demo.GroupPath, Title = _demo.Title, Username = "{REF:U@I:" + stripe.Uuid + "}", Password = FieldReferences.To(stripe, "password") },
                [
                    new FieldWrite("STRIPE_KEY", FieldReferences.To(stripe, "Secret key"), Protect: false, FieldType.Reference),
                    new FieldWrite("CODE", FieldReferences.To(stripe, "GITHUB_2FA"), Protect: false, FieldType.Reference),
                    new FieldWrite("SIGNING", FieldReferences.To(stripe, "DEPLOY_KEY"), Protect: false, FieldType.Reference),
                    new FieldWrite("REGION", FieldReferences.To(stripe, "Region"), Protect: false, FieldType.Reference),
                    new FieldWrite("MISSING", _missing, Protect: false, FieldType.Reference),
                ],
                []);
            var demo = _demo with { Uuid = created.EntryUuid(_demo) };

            // Untyped, as another KeePass app writes them: the value alone makes a reference.
            Assert.True(created.SetFields(_demo,
            [
                new FieldWrite("CHAIN", FieldReferences.To(demo, "STRIPE_KEY"), Protect: false),
                new FieldWrite("BY_TITLE", "{REF:P@T:Stripe}", Protect: false),
                new FieldWrite("LOOP_A", FieldReferences.To(demo, "LOOP_B"), Protect: false),
                new FieldWrite("LOOP_B", FieldReferences.To(demo, "LOOP_A"), Protect: false),
            ]));

            // Twelve items, each one's NEXT a reference to the next one's, the last one's a value.
            for (var i = 11; i >= 0; i--)
            {
                var link = new EntryName("deep", $"d{i}");
                created.AddEntry(new VaultEntry { GroupPath = link.GroupPath, Title = link.Title });
                var next = new EntryName("deep", $"d{i + 1}");
                Assert.True(created.SetFields(link, [new FieldWrite("NEXT", i == 11 ? "SENTINEL-REF-END" : FieldReferences.To(next with { Uuid = created.EntryUuid(next) }, "NEXT"), Protect: false)]));
            }

            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules),
            () => _log.Log,
            new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, _clock),
            clock: _clock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_KeePass_reference_in_a_standard_field_gives_its_sources_value_as_one_asked_credential_naming_both()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("work/demo", "password");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, _password), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(1, _channel.Asked);
        Assert.Equal(("demo", "password → work/Stripe › password"), (_channel.LastPrompt!.ItemTitle, _channel.LastPrompt.Field));
        var line = _log.Lines()[^1];
        Assert.Equal("work/demo", line.GetProperty("args").GetProperty("entry").GetString());
        Assert.Equal("password", line.GetProperty("args").GetProperty("field").GetString());
        Assert.EndsWith("[reference to work/Stripe › password; secret: the value]", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kp_reference_to_a_custom_field_gives_its_value_and_names_both_fields()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("work/demo", "STRIPE_KEY");
        var chained = await RequestAsync("work/demo", "CHAIN");

        Assert.Equal((_secretKey, _secretKey), (reply.Value, chained.Value));
        Assert.Equal("CHAIN → work/Stripe › Secret key", _channel.LastPrompt!.Field);
        Assert.All(_log.Lines()[^2..], line => Assert.EndsWith("[reference to work/Stripe › Secret key; secret: the value]", line.GetProperty("reason").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_sources_rule_decides_and_its_release_form_holds()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var region = await RequestAsync("work/demo", "REGION");
        var code = await RequestAsync("work/demo", "CODE");
        var signing = await RequestAsync("work/demo", "SIGNING");
        _rules.Rules = AgentRules.Defaults.Ruling(FieldType.Secret, AccessRule.Block);
        var blocked = await RequestAsync("work/demo", "STRIPE_KEY");

        Assert.Equal((AuditMethod.Allowed, "eu-west-1"), (region.Method, region.Value));
        Assert.Equal(AuditMethod.Prompt, code.Method);
        Assert.Matches("^[0-9]{6}$", code.Value);
        Assert.Equal((AuditMethod.Blocked, null), (signing.Method, signing.Value));
        Assert.Equal((AuditMethod.Blocked, null), (blocked.Method, blocked.Value));
        Assert.Equal(1, _channel.Asked);
        Assert.DoesNotContain(_setupKey, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(_privateKey, _log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MISSING", "is a reference to an item the vault no longer has")]
    [InlineData("LOOP_A", "is a reference that leads back to itself")]
    [InlineData("BY_TITLE", "is a reference keypaste doesn't follow")]
    public async Task A_reference_that_leads_nowhere_is_refused_unasked_and_never_released_as_its_text(string field, string why)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("work/demo", field);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Unfillable, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Contains(why, reply.Reason, StringComparison.Ordinal);
        Assert.Equal(0, _channel.Asked);
        var source = new VaultCredentialSource(() => _vault, _clock);
        Assert.False(source.TryRead(_demo, field, ReleaseForm.Value, out _, out var failure, out _));
        Assert.Equal(CredentialFailure.Unfilled, failure);
    }

    [Fact]
    public async Task A_chain_is_followed_ten_references_deep_and_no_further()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var ten = await RequestAsync("deep/d1", "NEXT");
        var eleven = await RequestAsync("deep/d0", "NEXT");

        Assert.Equal("SENTINEL-REF-END", ten.Value);
        Assert.Equal((AuditMethod.Unfillable, null), (eleven.Method, eleven.Value));
        Assert.Contains("more than 10 references", eleven.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_bridge_must_reach_the_source_too()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("work/demo", "STRIPE_KEY", ["work/demo"]);

        Assert.Equal((AuditMethod.OutOfScope, null), (reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
    }

    [Fact]
    public void Browser_fill_and_auto_type_follow_a_KeePass_reference_to_its_sources_value()
    {
        Assert.Equal(SavedRead.Current, _vault.ReadSavedLogin(_vault.EntryUuid(_demo)!, out var login));
        Assert.Equal(("acct_1", _password), (login!.Username.Value, login.Password.Value));

        using var plan = _vault.PlanAutoType(_demo, string.Empty, _clock)!;

        Assert.Null(plan.Refusal);
        Assert.Equal(["acct_1", _password], plan.Steps.OfType<AutoTypeText>().Select(step => step.Text));
    }

    [Fact]
    public void Browser_fill_and_auto_type_refuse_a_reference_to_what_never_leaves_as_stored()
    {
        var stripe = _stripe with { Uuid = _vault.EntryUuid(_stripe) };
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "signer", Username = "me", Password = FieldReferences.To(stripe, "DEPLOY_KEY") });
        _vault.Save();
        var signer = new EntryName("work", "signer");

        Assert.Equal(SavedRead.Current, _vault.ReadSavedLogin(_vault.EntryUuid(signer)!, out var login));
        using var plan = _vault.PlanAutoType(signer, string.Empty, _clock)!;

        Assert.Null(login!.Password.Value);
        Assert.Contains("private key", login.Password.Refusal, StringComparison.Ordinal);
        Assert.Contains("its password holds a reference to work/Stripe › DEPLOY_KEY", plan.Refusal, StringComparison.Ordinal);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public void A_reference_replaced_by_a_plain_value_is_guessed_again_safe_first()
    {
        Assert.True(_vault.SetFields(_demo, [new FieldWrite("STRIPE_KEY", "sk-pasted-elsewhere")]));

        var field = _vault.Fields(_demo)!.Single(held => held.Name == "STRIPE_KEY");

        Assert.Equal((FieldType.Secret, true), (field.Type, field.IsTypeGuessed));
        Assert.Equal(FieldType.Reference, _vault.Fields(_demo)!.Single(held => held.Name == "CODE").Type);
    }

    [Fact]
    public void A_run_reference_with_the_items_UUID_finds_it_after_a_rename()
    {
        var found = Resolve($"PW=kp:///work/old-name?id={_vault.EntryUuid(_stripe)}\n");
        var gone = Resolve("GONE=kp:///work/Stripe?id=00000000000000000000000000000000\n");

        Assert.True(found.Outcome == EnvOutcome.Resolved, string.Join("; ", found.Problems.Select(problem => problem.Reason)));
        Assert.Equal(_password, Assert.Single(found.Variables).Value);
        Assert.Contains(gone.Problems, problem => problem.Key == "GONE" && problem.Reason.Contains("names no item", StringComparison.Ordinal));
    }

    private EnvResolved Resolve(string text)
    {
        Assert.True(EnvReferenceFile.TryParse(System.Text.Encoding.UTF8.GetBytes(text), out var document));
        return EnvReferenceResolution.Resolve(_vault, document, _clock);
    }

    private async ValueTask<CredentialReply> RequestAsync(string entry, string field, IReadOnlyList<string>? exposure = null)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.RequestAsync(
            new CredentialRequest
            {
                Entry = entry,
                Field = field,
                Reason = "deploy the app",
                Exposure = exposure ?? ["**"],
                ClientName = "Claude Code",
                ClientLabel = _agent,
                Vault = VaultPath,
                Session = attached.Session!,
            },
            connection,
            Token);
    }
}
