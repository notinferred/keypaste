using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.AutoType;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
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
    private static readonly EntryName _variables = new("work", "acme-api variables");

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

            // A project's variables, each linking to a field of Stripe, so nothing is copied.
            created.CreateEntry(
                new VaultEntry { GroupPath = _variables.GroupPath, Title = _variables.Title, Password = FieldReferences.To(stripe, "password") },
                [
                    new FieldWrite("STRIPE_KEY", FieldReferences.To(stripe, "Secret key"), Protect: false, FieldType.Reference),
                    new FieldWrite("STRIPE_CODE", FieldReferences.To(stripe, "GITHUB_2FA"), Protect: false, FieldType.Reference),
                    new FieldWrite("SIGNING_KEY", FieldReferences.To(stripe, "DEPLOY_KEY"), Protect: false, FieldType.Reference),
                    new FieldWrite("DEPLOY_URL", "https://{S:STRIPE_KEY}@deploy.example", Protect: false, FieldType.Secret),
                    new FieldWrite("DATABASE_URL", "postgres://u:{PASSWORD}@db", Protect: false, FieldType.Secret),
                ],
                ["env:acme-api:dev"]);

            // Untyped, as another KeePass app writes them: the value alone makes a reference.
            Assert.True(created.SetFields(_demo,
            [
                new FieldWrite("CHAIN", FieldReferences.To(demo, "STRIPE_KEY"), Protect: false),
                new FieldWrite("BY_TITLE", "{REF:P@T:Stripe}", Protect: false),
                new FieldWrite("BY_PATH", "kp:///work/Stripe#Secret%20key", Protect: false),
                new FieldWrite("THROUGH_PATH", FieldReferences.To(demo, "BY_PATH"), Protect: false),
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
        Assert.Equal([("demo", "password"), ("Stripe", "password")], _channel.LastAsk!.Keys.Select(key => (key.Title, key.Field.Name)));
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
        Assert.Equal([("demo", "CHAIN"), ("demo", "STRIPE_KEY"), ("Stripe", "Secret key")], _channel.LastAsk!.Keys.Select(key => (key.Title, key.Field.Name)));
        Assert.All(_log.Lines()[^2..], line => Assert.EndsWith("[reference to work/Stripe › Secret key; secret: the value]", line.GetProperty("reason").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_sources_rule_decides_and_its_release_form_holds()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        _rules.Rules = TestRules.Open.Letting(FieldType.Text);
        var region = await RequestAsync("work/demo", "REGION");
        var code = await RequestAsync("work/demo", "CODE");
        var signing = await RequestAsync("work/demo", "SIGNING");
        _rules.Rules = TestRules.Open.Saying(FieldType.Secret, AccessRule.Block);
        var blocked = await RequestAsync("work/demo", "STRIPE_KEY");

        Assert.Equal((AuditMethod.Allowed, "eu-west-1"), (region.Method, region.Value));
        Assert.Equal(AuditMethod.Prompt, code.Method);
        Assert.Matches("^[0-9]{6}$", code.Value);
        Assert.Equal((NothingGiven.Method, null), (signing.Method, signing.Value));
        Assert.Equal("blocked", _log.LastMethod);
        Assert.Equal((AuditMethod.OutOfScope, null), (blocked.Method, blocked.Value));
        Assert.Equal(1, _channel.Asked);
        Assert.DoesNotContain(_setupKey, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(_privateKey, _log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MISSING", "is a reference to an item the vault no longer has")]
    [InlineData("LOOP_A", "is a reference that leads back to itself")]
    [InlineData("BY_TITLE", "is a reference keypaste doesn't follow")]
    [InlineData("BY_PATH", "is a reference keypaste doesn't follow")]
    [InlineData("THROUGH_PATH", "is a reference keypaste doesn't follow")]
    public async Task A_reference_that_leads_nowhere_is_refused_unasked_and_never_released_as_its_text(string field, string why)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("work/demo", field);

        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(NothingGiven.Reason, reply.Reason);
        Assert.Equal(0, _channel.Asked);
        var source = new VaultCredentialSource(() => _vault, _clock);
        Assert.True(source.TryFollow(_demo, field, out _, out var refusal, out _));
        Assert.Contains(why, refusal, StringComparison.Ordinal);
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
        Assert.Equal((AuditMethod.OutOfScope, null), (eleven.Method, eleven.Value));
    }

    [Fact]
    public async Task The_agent_must_see_the_source_too()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        _rules.Rules = TestRules.Open.Viewing("work/demo");
        var reply = await RequestAsync("work/demo", "STRIPE_KEY");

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

    /// <summary>A text that names an item by path alone, as keypaste 1.0.2 kept one, neither gives that item's value nor leaves as its text.</summary>
    [Fact]
    public async Task A_reference_without_its_items_ID_gives_nothing_to_a_run_a_share_auto_type_or_a_browser()
    {
        const string text = "kp:///work/Stripe#password";
        var earlier = new EntryName("work", "earlier");
        _vault.AddEntry(new VaultEntry { GroupPath = earlier.GroupPath, Title = earlier.Title, Username = "me", Password = text });
        Assert.True(_vault.SetFields(earlier, [new FieldWrite("API_KEY", text)]));
        Assert.True(_vault.AddTag(earlier, "env:earlier:dev"));
        _vault.Save();

        var run = EnvResolution.Resolve(_vault, "earlier", "dev", _clock);
        var named = Resolve("KEY=kp:///work/earlier#API_KEY\n");
        Assert.Equal(SavedRead.Current, _vault.ReadSavedLogin(_vault.EntryUuid(earlier)!, out var login));
        using var plan = _vault.PlanAutoType(earlier, string.Empty, _clock)!;

        Assert.NotEqual(EnvOutcome.Resolved, run.Outcome);
        Assert.Contains("doesn't follow", Assert.Single(run.Problems).Reason, StringComparison.Ordinal);
        Assert.Contains("doesn't follow", Assert.Single(named.Problems).Reason, StringComparison.Ordinal);
        Assert.Empty(run.Variables);
        Assert.Empty(named.Variables);
        Assert.Null(login!.Password.Value);
        Assert.Contains("doesn't follow", login.Password.Refusal, StringComparison.Ordinal);
        Assert.Contains("doesn't follow", plan.Refusal, StringComparison.Ordinal);
        Assert.Empty(plan.Steps);
        Assert.All(["password", "API_KEY"], field => Assert.Contains("doesn't follow", ShareService.Unshareable(_vault, earlier, ShareContents.OfWord(field)), StringComparison.Ordinal));

        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        foreach (var field in new[] { "password", "API_KEY" })
        {
            var reply = await RequestAsync("work/earlier", field);
            Assert.Equal((AuditMethod.OutOfScope, null), (reply.Method, reply.Value));
        }

        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>
    /// The vault's format leaves some control characters out of a value it keeps as plain text. A text is judged as it would read back, one
    /// that would change isn't taken as plain text, and a protected value comes back as it was given.
    /// </summary>
    [Theory]
    [InlineData("{RE\u0001F:P@I:<id>}")]
    [InlineData("kp:/\u0001//work/Stripe?id=<id>#password")]
    public void A_text_that_would_read_back_as_a_reference_is_judged_as_one_and_never_becomes_one(string written)
    {
        var value = written.Replace("<id>", _vault.EntryUuid(_stripe), StringComparison.Ordinal);

        Assert.False(FieldReferences.IsReference(value));
        Assert.True(KeePassPlaceholders.StandsForAnotherValue(value));

        Assert.True(_vault.SetFields(_demo, [new FieldWrite("KEPT", value, Protect: true)]));
        _vault.Save();
        Assert.Equal(value, Kept("KEPT"));

        Assert.Throws<VaultException>(() => _vault.SetFields(_demo, [new FieldWrite("PLAIN", value, Protect: false)]));
        _vault.Save();
        Assert.Null(Kept("PLAIN"));

        string? Kept(string field)
        {
            using var reopened = Vault.OpenReadOnly(VaultPath, EnvStoreTests.MasterPassword);
            return reopened.ReadField(_demo, field);
        }
    }

    /// <summary>What Copy reference puts on the clipboard works wherever a person may paste a reference: a field, a project's variable, a share and a run.</summary>
    [Fact]
    public void A_copied_reference_works_in_a_field_a_variable_a_share_and_a_run()
    {
        var copied = KpReferences.ForEntry(_stripe with { Uuid = _vault.EntryUuid(_stripe) })!;
        SetFields field = new(_demo, [new FieldWrite("PASTED", copied)]);

        Assert.True(field.TryValidate(out var reason), reason);
        Assert.True(_vault.SetFields(_demo, field.Fields));
        Assert.Null(new EnvStore(_vault).Set("pasted", "dev", "API_KEY", copied).Refusal);
        _vault.Save();

        Assert.Equal(_password, _vault.FollowReference(_demo, "PASTED")!.Value);
        Assert.Equal(_password, Assert.Single(EnvResolution.Resolve(_vault, "pasted", "dev", _clock).Variables).Value);
        Assert.Equal(_stripe, ShareTarget.Resolve(_vault, copied, out _));
        Assert.Equal(_password, Assert.Single(Resolve($"KEY={copied}\n").Variables).Value);
    }

    [Theory]
    [InlineData("kp:///work/Stripe#STRIPE_KEY")]
    [InlineData("kp://acme-api/dev/STRIPE_KEY")]
    public void An_edit_or_a_project_variable_given_a_reference_without_its_items_ID_is_refused(string text)
    {
        Assert.False(new SetFields(_demo, [new FieldWrite("LINK", text)]).TryValidate(out var reason));
        Assert.Contains("without its item's ID", reason, StringComparison.Ordinal);

        var plan = new EnvStore(_vault).Plan("acme-api", "dev", [new("LINK", text)]);
        Assert.Contains("without its item's ID", plan.Refusal, StringComparison.Ordinal);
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

    [Fact]
    public void A_run_injects_a_variables_source_a_one_time_codes_current_code_and_never_a_private_key()
    {
        var all = EnvResolution.Resolve(_vault, "acme-api", "dev", _clock);
        var picked = EnvResolution.Resolve(_vault, "acme-api", "dev", ["STRIPE_KEY", "STRIPE_CODE"], _clock);
        var listed = EnvResolution.ListFilled(_vault, "acme-api", "dev", _clock, out var refused);

        Assert.True(picked.Outcome == EnvOutcome.Resolved, string.Join("; ", picked.Problems.Select(problem => problem.Reason)));
        Assert.Equal(_secretKey, picked.Variables.Single(variable => variable.Key == "STRIPE_KEY").Value);
        Assert.Matches("^[0-9]{6}$", picked.Variables.Single(variable => variable.Key == "STRIPE_CODE").Value);
        Assert.Equal(EnvOutcome.Unusable, all.Outcome);
        Assert.Contains(all.Problems, problem => problem.Key == "SIGNING_KEY" && problem.Reason.Contains("reference to work/Stripe › DEPLOY_KEY, which is a private key", StringComparison.Ordinal));
        Assert.Equal(
            [("DATABASE_URL", EnvProblemKind.Placeholder), ("DEPLOY_URL", EnvProblemKind.Placeholder), ("SIGNING_KEY", EnvProblemKind.Reference)],
            refused.Select(problem => (problem.Key, problem.Kind)).OrderBy(problem => problem.Key, StringComparer.Ordinal));
        Assert.DoesNotContain(listed.Variables, variable => variable.Value.Contains(_setupKey, StringComparison.Ordinal) || variable.Value.Contains(_privateKey, StringComparison.Ordinal) || variable.Value.Contains("{REF:", StringComparison.Ordinal) || variable.Value.StartsWith("kp://", StringComparison.Ordinal));
    }

    [Fact]
    public void A_kp_reference_and_a_placeholder_naming_a_reference_give_its_source()
    {
        var found = Resolve("A=kp:///work/acme-api%20variables#STRIPE_KEY\nB=kp:///work/acme-api%20variables#STRIPE_CODE\n");
        var key = Resolve("C=kp:///work/acme-api%20variables#SIGNING_KEY\n");

        Assert.True(found.Outcome == EnvOutcome.Resolved, string.Join("; ", found.Problems.Select(problem => problem.Reason)));
        Assert.Equal(_secretKey, found.Variables.Single(variable => variable.Key == "A").Value);
        Assert.Matches("^[0-9]{6}$", found.Variables.Single(variable => variable.Key == "B").Value);
        Assert.Contains(key.Problems, problem => problem.Key == "C" && problem.Reason.Contains("private key", StringComparison.Ordinal));
        Assert.Equal(_secretKey, _vault.FillPlaceholders(_variables, "{S:STRIPE_KEY}")!.Value);
        Assert.Null(_vault.FillPlaceholders(_variables, "{S:SIGNING_KEY}")!.Value);
        Assert.Null(_vault.FillPlaceholders(_demo, "{S:MISSING}")!.Value);
    }

    /// <summary>
    /// A placeholder inside a value never reaches another item through a reference on an agent's or a run's path, which is decided by the
    /// item it names: the value is refused, whatever the bridge reaches, and only the person's own copy follows it.
    /// </summary>
    [Theory]
    [InlineData("DEPLOY_URL")]
    [InlineData("DATABASE_URL")]
    public async Task A_placeholder_reaching_another_item_through_a_reference_is_refused_to_agents_and_runs(string field)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _rules.Rules = TestRules.Open;

        var reply = await RequestAsync("work/acme-api variables", field, ["work/acme-api variables"]);
        var run = await RunAsync([field]);
        var resolved = EnvResolution.Resolve(_vault, "acme-api", "dev", [field], _clock);

        Assert.Null(reply.Value);
        Assert.Empty(run.Set.Variables);
        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.DoesNotContain(_secretKey, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(_password, _log.Text(), StringComparison.Ordinal);
        Assert.Equal("https://" + _secretKey + "@deploy.example", _vault.FillPlaceholders(_variables, "https://{S:STRIPE_KEY}@deploy.example")!.Value);
    }

    [Fact]
    public async Task An_agents_run_is_decided_by_each_source_and_its_line_names_both_fields()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _rules.Rules = TestRules.Open;

        var run = await RunAsync(["STRIPE_KEY", "STRIPE_CODE"]);
        var signing = await RunAsync(["SIGNING_KEY"]);

        Assert.Equal((EnvOutcome.Resolved, AuditMethod.Prompt), (run.Set.Outcome, run.Method));
        Assert.Equal(_secretKey, run.Set.Variables.Single(variable => variable.Key == "STRIPE_KEY").Value);
        var reason = _log.Lines().Single(line => line.GetProperty("decision").GetString() == "granted").GetProperty("reason").GetString();
        Assert.Contains("STRIPE_KEY → work/Stripe › Secret key secret: the value", reason, StringComparison.Ordinal);
        Assert.Contains("STRIPE_CODE → work/Stripe › GITHUB_2FA one-time code: current code only", reason, StringComparison.Ordinal);
        Assert.Equal([("STRIPE_KEY", "STRIPE_KEY"), ("Secret key", "Secret key"), ("STRIPE_CODE", "STRIPE_CODE"), ("GITHUB_2FA", "GITHUB_2FA")], _channel.LastAsk!.Keys.Select(key => (key.Name, key.Field.Name)));
        Assert.Contains("reference to work/Stripe › DEPLOY_KEY, which is a private key", _log.LastReason, StringComparison.Ordinal);
        Assert.Empty(signing.Set.Variables);
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>What is said of an environment holds for a variable whose value is a reference, whatever is said of its source.</summary>
    [Theory]
    [InlineData(AccessRule.Block, AuditMethod.OutOfScope, 0)]
    [InlineData(AccessRule.Ask, AuditMethod.Prompt, 1)]
    public async Task What_is_said_of_an_environment_holds_for_a_variable_that_is_a_reference(AccessRule said, AuditMethod expected, int asked)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _rules.Rules = TestRules.Open
            .Saying(AccessActions.Read | AccessActions.Use, AccessRule.Allow)
            .Saying(AccessActions.Read | AccessActions.Use, said, new AccessPlace { Stages = StageKind.Development }, agent: _agent);

        var run = await RunAsync(["STRIPE_KEY"]);
        var askedByRun = _channel.Asked;
        var read = await RequestAsync("work/acme-api variables", "STRIPE_KEY");

        Assert.Equal((expected, asked), (run.Method, askedByRun));
        Assert.Equal((expected, asked * 2), (read.Method, _channel.Asked));
    }

    /// <summary>
    /// What is said of an environment is no yes for an item outside it, so a run with a key that links to one asks each time, whichever of its
    /// other keys it uses, and offers no Always allow. A run without that key doesn't ask, nor any once the linked field is said to need no question.
    /// </summary>
    [Fact]
    public async Task A_yes_for_an_environment_still_asks_about_a_key_that_links_out_of_it()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.True(_vault.SetFields(_variables, [new FieldWrite("PLAIN_KEY", "plain", Protect: true, FieldType.Secret)]));
        _vault.Save();
        _rules.Rules = TestRules.Open.Saying(AccessActions.Use, AccessRule.Allow, new AccessPlace { Stages = StageKind.Development }, agent: _agent);

        var plain = await RunAsync(["PLAIN_KEY"]);
        var askedByPlain = _channel.Asked;
        var first = await RunAsync(["PLAIN_KEY", "STRIPE_KEY"]);
        var second = await RunAsync(["PLAIN_KEY", "STRIPE_KEY"]);

        Assert.Equal((AuditMethod.Allowed, 0), (plain.Method, askedByPlain));
        Assert.Equal((AuditMethod.Prompt, AuditMethod.Prompt, 2), (first.Method, second.Method, _channel.Asked));
        Assert.Empty(AgentYes.Sizes(_channel.LastAsk!, _channel.Questions[^1].Access, _clock.GetUtcNow()));

        _rules.Rules = _rules.Rules.SayingIn(_vault, AccessActions.Use, AccessRule.Allow, new AccessPlace { Item = _vault.EntryUuid(_stripe)!.ToLowerInvariant(), Field = "Secret key" }, _agent);

        Assert.Equal((AuditMethod.Allowed, 2), ((await RunAsync(["PLAIN_KEY", "STRIPE_KEY"])).Method, _channel.Asked));
    }

    /// <summary>A reference to a reference is decided as each of them, so a never on the one in between holds.</summary>
    [Fact]
    public async Task What_is_said_of_a_reference_holds_for_one_that_leads_through_it()
    {
        _rules.Rules = TestRules.Open
            .SayingIn(_vault, AccessActions.Read, AccessRule.Allow, new AccessPlace())
            .SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Item = _vault.EntryUuid(_demo)!.ToLowerInvariant(), Field = "STRIPE_KEY" });

        var through = await RequestAsync("work/demo", "CHAIN");
        var beside = await RequestAsync("work/demo", "password");

        Assert.Equal((NothingGiven.Method, null), (through.Method, through.Value));
        Assert.Equal("blocked", _log.Lines()[^2].GetProperty("method").GetString());
        Assert.Equal((AuditMethod.Allowed, _password), (beside.Method, beside.Value));
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>A yes to a field that is a reference gives several items' fields, so it is for this one time.</summary>
    [Fact]
    public async Task A_yes_to_a_reference_is_for_one_time()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var first = await RequestAsync("work/demo", "CHAIN");
        var again = await RequestAsync("work/demo", "CHAIN");

        Assert.Equal((_secretKey, _secretKey, 2), (first.Value, again.Value, _channel.Asked));
        Assert.All(_channel.Questions, question => Assert.Empty(AgentYes.Sizes(question.Ask, question.Access, _clock.GetUtcNow())));
    }

    private async ValueTask<RunReply> RunAsync(IReadOnlyList<string> keys)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);

        return await _authority.ReleaseRunAsync(
            new RunRequest
            {
                Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
                Command = ["npm", "run", "deploy"],
                Directory = _directory,
                Project = "acme-api",
                Keys = keys,
                Reason = "deploy the app",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = _agent,
                Vault = VaultPath,
                Session = attached.Session!,
            },
            connection,
            Token);
    }

    [Fact]
    public void A_share_seals_a_references_source_and_refuses_one_that_never_leaves_as_stored()
    {
        Assert.Null(ShareService.Unshareable(_vault, _variables, ShareContents.OfWord("STRIPE_KEY")));
        Assert.Contains("reference to work/Stripe › GITHUB_2FA, which is a one-time code", ShareService.Unshareable(_vault, _variables, ShareContents.OfWord("STRIPE_CODE")), StringComparison.Ordinal);
        Assert.Contains("reference to work/Stripe › DEPLOY_KEY, which is a private key", ShareService.Unshareable(_vault, _variables, ShareContents.OfWord("SIGNING_KEY")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_that_leads_nowhere_says_which_item_or_field_it_ends_short_of()
    {
        var stripe = _stripe with { Uuid = _vault.EntryUuid(_stripe) };
        var link = new EntryName("work", "Links");
        _vault.AddEntry(new VaultEntry { GroupPath = link.GroupPath, Title = link.Title });
        var own = link with { Uuid = _vault.EntryUuid(link) };
        List<FieldWrite> links =
        [
            new("GONE", _missing),
            new("NO_FIELD", FieldReferences.To(stripe, "Old key")),
            new("THROUGH", FieldReferences.To(own, "NO_FIELD")),
            new("LOOP", FieldReferences.To(own, "LOOP")),
            new("BY_PATH", "kp:///work/Stripe#Secret%20key"),
            new("SEARCH", "{REF:P@T:Stripe}"),
            new("WORKS", FieldReferences.To(stripe, "Secret key")),
        ];
        links.AddRange(Enumerable.Range(0, FieldReferences.MaximumDepth + 1).Select(step => new FieldWrite($"STEP_{step}", FieldReferences.To(own, $"STEP_{step + 1}"))));
        links.Add(new FieldWrite($"STEP_{FieldReferences.MaximumDepth + 1}", "end"));
        Assert.True(_vault.SetFields(link, links));

        FollowedReference Follow(string field) => _vault.FollowReference(link, field)!;

        Assert.Equal((ReferenceProblem.ItemGone, new ReferenceTarget("00000000000000000000000000000000", "password")), (Follow("GONE").Problem, Follow("GONE").Missing));
        Assert.All(["NO_FIELD", "THROUGH"], field =>
            Assert.Equal((ReferenceProblem.FieldGone, new ReferenceTarget(stripe.Uuid!, "Old key"), stripe), (Follow(field).Problem, Follow(field).Missing, Follow(field).Lacking)));
        Assert.Equal(
            [ReferenceProblem.Loop, ReferenceProblem.NotFollowed, ReferenceProblem.NotFollowed, ReferenceProblem.TooLong, ReferenceProblem.None],
            new[] { "LOOP", "BY_PATH", "SEARCH", "STEP_0", "WORKS" }.Select(field => Follow(field).Problem));
        Assert.All(["LOOP", "BY_PATH", "SEARCH", "STEP_0", "WORKS"], field => Assert.Null(Follow(field).Missing));
    }

    private EnvResolved Resolve(string text)
    {
        var document = ReferenceDocuments.Of(text);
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
