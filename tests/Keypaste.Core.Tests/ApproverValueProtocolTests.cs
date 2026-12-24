using System.Text;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A request for a value end to end: a real vault, the owner's own authority and log, and only the person faked. A value the person
/// types never reaches the agent's reply or the log; Use once waits for one run of the same agent, project and stage; a save, a link
/// and another stage's value are written and found by reference; a denial is final for that name until the vault locks; values held
/// under other names are suggested to the person alone, and the agent's reply is the same whether or not one is.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ApproverValueProtocolTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _typed = "SENTINEL-TYPED-VALUE-91c2";
    private const string _held = "SENTINEL-HELD-DEV-VALUE";
    private const string _agent = "claude-code";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-value-request-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new() { Rules = AgentRules.Defaults with { EveryAgentRuns = true } };
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly ApproverHandler _handler;
    private readonly SessionAuthority _authority;

    public ApproverValueProtocolTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        ProjectVariables.Set(_vault, "acme", "dev", "DATABASE_URL", "postgres://dev");
        ProjectVariables.Set(_vault, "acme", "staging", "DATABASE_URL", "postgres://staging");
        ProjectVariables.Set(_vault, "acme", "prod", "DATABASE_URL", "postgres://prod");
        ProjectVariables.Set(_vault, "acme", "dev", "SHARED_KEY", _held);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "Stripe (test)" });
        Assert.True(_vault.SetFields(new EntryName("work", "Stripe (test)"), [new FieldWrite("STRIPE_KEY", "SENTINEL-LINKED-VALUE")]));
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _handler = new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            _handler,
            () => _log.Log,
            new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, _clock),
            clock: _clock,
            values: new SessionValues(_gate, Write, _clock, narrate: null),
            saver: new SessionSaver(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, Write, _clock, narrate: null));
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
    public async Task A_value_typed_with_use_once_reaches_the_agent_s_next_run_and_never_the_reply_or_the_log()
    {
        Typing(ValueAction.UseOnce);

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.UseOnce, true), (reply.Decision, reply.Outcome, reply.Recorded));
        Assert.Null(reply.Value);
        Assert.DoesNotContain(_typed, Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
        var prompt = Assert.Single(_channel.ValuePrompts);
        Assert.Equal((ValueRequester.Agent, "acme", "dev", "STRIPE_KEY", UseOnceOffer.Offered), (prompt.Requester, prompt.Project, prompt.Stage, prompt.Variable, prompt.UseOnce));

        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var run = await RunAsync(["STRIPE_KEY"]);
        var again = await RunAsync(["STRIPE_KEY"]);

        Assert.Equal(EnvOutcome.Resolved, run.Set.Outcome);
        Assert.Equal(_typed, Assert.Single(run.Set.Variables).Value);
        Assert.Contains(_channel.LastRunPrompt!.Variables, variable => variable.Entry == RunPromptVariable.TypedForThisRun);
        Assert.NotEqual(EnvOutcome.Resolved, again.Set.Outcome);
        Assert.Null(Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "STRIPE_KEY"), "STRIPE_KEY")));

        var value = _log.Lines().First(line => line.GetProperty("tool").GetString() == AuditTools.Value);
        Assert.Equal(ValueRequestRules.TypedByThePerson, value.GetProperty("origin").GetString());
        Assert.Equal("agent", value.GetProperty("actor").GetString());
        LogHoldsNo(_typed);
    }

    /// <summary>A typed value goes to one judgement of one run: overtaken by another program's save, that run is refused and the value is gone.</summary>
    [Fact]
    public async Task A_run_that_took_a_typed_value_when_another_program_saves_is_judged_once()
    {
        Typing(ValueAction.UseOnce);
        await AskAsync("acme", "dev", "STRIPE_KEY");
        _rules.NextRead = () => ForeignEdit.InFile(VaultPath, _master, database => database.RootGroup.Notes = "saved elsewhere");

        var run = await RunAsync(["STRIPE_KEY", "DATABASE_URL"]).WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal((AuditMethod.VaultChanged, 0), (run.Method, run.Set.Variables.Count));
        Assert.Empty(_authority.Line.WaitingForReload);
        LogHoldsNo(_typed);
    }

    [Fact]
    public async Task A_use_once_value_waits_only_for_its_window_and_only_for_its_agent()
    {
        Typing(ValueAction.UseOnce);
        await AskAsync("acme", "dev", "STRIPE_KEY");
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var otherAgent = await RunAsync(["STRIPE_KEY"], label: "codex");
        _clock.Advance(ValueRequestRules.OneUseWindow + TimeSpan.FromSeconds(1));
        var late = await RunAsync(["STRIPE_KEY"]);

        Assert.NotEqual(EnvOutcome.Resolved, otherAgent.Set.Outcome);
        Assert.NotEqual(EnvOutcome.Resolved, late.Set.Outcome);
    }

    [Fact]
    public async Task Use_once_is_not_offered_to_an_agent_that_may_not_run_commands()
    {
        _rules.Rules = AgentRules.Defaults;
        _channel.Answer = ApprovalAnswer.Denied;

        await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal(UseOnceOffer.RunOff, Assert.Single(_channel.ValuePrompts).UseOnce);
    }

    [Fact]
    public async Task Use_once_is_not_offered_through_a_bridge_started_without_allow_run_even_when_the_agent_may_run()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        await AskAsync("acme", "dev", "STRIPE_KEY", allowRun: false);

        Assert.Equal(UseOnceOffer.RunOff, Assert.Single(_channel.ValuePrompts).UseOnce);
    }

    [Fact]
    public async Task A_saved_value_is_found_by_its_reference_and_its_line_names_the_person_as_its_origin()
    {
        Typing(ValueAction.Save, target: 0);

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.Saved), (reply.Decision, reply.Outcome));
        Assert.StartsWith("kp://acme/STRIPE_KEY?id=", reply.Reference, StringComparison.Ordinal);
        Assert.Equal(_typed, Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "STRIPE_KEY"), "STRIPE_KEY")));
        Assert.DoesNotContain(_typed, Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
        Assert.Equal(ValueRequestRules.TypedByThePerson, Assert.Single(_log.Lines()).GetProperty("origin").GetString());
        LogHoldsNo(_typed);
    }

    /// <summary>S-0024: two items sharing a folder and title refused every request for a missing value, whatever it named.</summary>
    [Theory]
    [InlineData("work")]
    [InlineData("env/acme")]
    public async Task Two_items_sharing_a_name_never_stop_a_request_for_another_value(string group)
    {
        foreach (var user in new[] { "alice", "bob" })
        {
            _vault.AddEntry(new VaultEntry { GroupPath = group, Title = "Mail", Username = user });
            var item = _vault.ReadEntries().Single(entry => entry.Username == user);
            var name = EntryName.Of(item) with { Uuid = item.Uuid };

            // Outside the project they could be linked for the value; inside it they are places to save it.
            if (group == "work")
            {
                Assert.True(_vault.SetFields(name, [new FieldWrite("STRIPE_KEY", "SENTINEL-TWIN-" + user)]));
            }
            else
            {
                _vault.AddTag(name, "env:acme:dev");
            }
        }

        _vault.Save();
        Typing(ValueAction.Save, target: 0);

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.Saved), (reply.Decision, reply.Outcome));
        var prompt = Assert.Single(_channel.ValuePrompts);
        Assert.Equal(["Stripe (test)"], prompt.LinkTargets.Select(target => target.Title));
        Assert.DoesNotContain(prompt.SaveTargets, target => target.Title == "Mail");
        LogHoldsNo("SENTINEL-TWIN");
    }

    [Fact]
    public async Task A_link_puts_an_item_that_holds_the_variable_in_the_stage_without_typing()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.AnswerValue = prompt => (ValueAction.Link, null, prompt.LinkTargets.ToList().FindIndex(target => target.Title == "Stripe (test)"));

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.Linked), (reply.Decision, reply.Outcome));
        Assert.Equal("SENTINEL-LINKED-VALUE", Reopened(vault => EnvResolution.List(vault, "acme", "dev").Variables.Single(variable => variable.Key == "STRIPE_KEY").Value));
    }

    [Fact]
    public async Task A_stage_lacking_a_variable_another_stage_holds_is_offered_that_value_and_a_click_saves_it_for_the_stage()
    {
        _channel.ReuseAnswer = new StageReuseAnswer(ApprovalAnswer.ApprovedOnce, StageReuseChoice.Reuse);

        var reply = await AskAsync("acme", "staging", "SHARED_KEY");

        var offer = Assert.Single(_channel.ReuseOffers);
        Assert.Equal(("dev", "staging"), (offer.FromStage, offer.Asked.Stage));
        Assert.Empty(_channel.ValuePrompts);
        Assert.Equal((AuditDecision.Granted, ValueOutcome.Reused), (reply.Decision, reply.Outcome));
        Assert.Equal(_held, Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "SHARED_KEY"), "SHARED_KEY")));
        Assert.Equal(ValueRequestRules.FromAnotherStage, Assert.Single(_log.Lines()).GetProperty("origin").GetString());
        LogHoldsNo(_held);
    }

    [Fact]
    public async Task Enter_another_value_opens_the_value_prompt_after_the_offer()
    {
        _channel.ReuseAnswer = new StageReuseAnswer(ApprovalAnswer.ApprovedOnce, StageReuseChoice.EnterAnother);
        Typing(ValueAction.Save, target: 0);

        var reply = await AskAsync("acme", "staging", "SHARED_KEY");

        Assert.Single(_channel.ReuseOffers);
        Assert.Single(_channel.ValuePrompts);
        Assert.Equal(_typed, Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "SHARED_KEY"), "SHARED_KEY")));
        Assert.Equal(ValueOutcome.Saved, reply.Outcome);
    }

    [Fact]
    public async Task A_protected_stage_is_never_offered_another_stage_s_value()
    {
        _channel.ReuseAnswer = new StageReuseAnswer(ApprovalAnswer.ApprovedOnce, StageReuseChoice.Reuse);
        _channel.Answer = ApprovalAnswer.Denied;

        await AskAsync("acme", "prod", "SHARED_KEY");

        Assert.Empty(_channel.ReuseOffers);
        Assert.True(Assert.Single(_channel.ValuePrompts).Protected);
        Assert.Null(Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "SHARED_KEY"), "SHARED_KEY")));
    }

    [Fact]
    public async Task A_protected_stage_s_value_is_never_offered_to_another_stage()
    {
        // The variable only prod holds: dev lacks it, and prod's value must not leak down as an offer.
        ProjectVariables.Set(_vault, "acme", "prod", "PROD_ONLY_KEY", "SENTINEL-PROD-VALUE");
        _vault.Save();
        _channel.ReuseAnswer = new StageReuseAnswer(ApprovalAnswer.ApprovedOnce, StageReuseChoice.Reuse);
        _channel.Answer = ApprovalAnswer.Denied;

        await AskAsync("acme", "dev", "PROD_ONLY_KEY");

        Assert.Empty(_channel.ReuseOffers);
        Assert.Single(_channel.ValuePrompts);
        Assert.Null(Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "PROD_ONLY_KEY"), "PROD_ONLY_KEY")));
    }

    [Fact]
    public async Task A_variable_naming_a_site_the_vault_holds_a_login_for_suggests_that_login_first_and_the_agent_s_words_name_none()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "Personal", Title = "Stripe", Url = "https://dashboard.stripe.com/login", Password = "SENTINEL-LOGIN-PASSWORD" });
        _vault.Save();
        _channel.Answer = ApprovalAnswer.Denied;

        await AskAsync("acme", "dev", "STRIPE_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        await AskAsync("acme", "dev", "SIGNING_KEY", reason: "the deploy script signs with the key from dashboard.stripe.com");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        await AskAsync("acme", "dev", "OTHER_KEY");

        Assert.Equal(["dashboard.stripe.com", null, null], _channel.ValuePrompts.Select(prompt => prompt.Suggestions.Count > 0 ? prompt.Suggestions[0].Login : null));
        Assert.Equal(("Personal/Stripe", "password"), (_channel.ValuePrompts[0].Suggestions[0].Path, _channel.ValuePrompts[0].Suggestions[0].Field));
        Assert.Equal(_vault.EntryUuid(new EntryName("Personal", "Stripe")), _channel.ValuePrompts[0].Suggestions[0].Item);
        Assert.Equal("work/Stripe (test)", _channel.ValuePrompts[0].Suggestions[1].Path);
        Assert.Empty(_channel.ValuePrompts[1].Suggestions);
        Assert.Empty(_channel.ValuePrompts[2].Suggestions);
    }

    [Fact]
    public async Task A_variable_is_suggested_the_field_of_an_item_its_name_names_never_a_protected_stage_s_and_at_most_three()
    {
        AddGitHub();
        ProjectVariables.Set(_vault, "acme", "prod", "GITHUB_TOKEN", "SENTINEL-PROD-TOKEN");
        foreach (var other in new[] { "GitHub (old)", "GitHub (bot)", "GitHub (ci)" })
        {
            _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = other });
            Assert.True(_vault.SetFields(new EntryName("work", other), [new FieldWrite("token", "SENTINEL-OTHER-TOKEN")]));
        }

        _vault.Save();
        _channel.Answer = ApprovalAnswer.Denied;

        await AskAsync("acme", "dev", "GITHUB_TOKEN");

        var suggestions = Assert.Single(_channel.ValuePrompts).Suggestions;
        Assert.Equal(ExistingValues.MaximumShown, suggestions.Count);
        Assert.Equal(("work/GitHub", "token", "GitHub", "work"), (suggestions[0].Path, suggestions[0].Field, suggestions[0].Title, suggestions[0].Place));
        Assert.DoesNotContain(suggestions, suggestion => suggestion.Path.Contains("prod", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_agent_s_reply_is_the_same_whether_or_not_the_vault_holds_a_likely_match()
    {
        // T-77: a suggestion is the person's alone; nothing in the reply, refused or used once, tells the agent one was found.
        _channel.Answer = ApprovalAnswer.Denied;
        var deniedWithout = await AskAsync("acme", "dev", "GITHUB_TOKEN", label: "codex");
        Typing(ValueAction.UseOnce);
        var onceWithout = await AskAsync("acme", "dev", "GITHUB_TOKEN", label: "cursor");

        AddGitHub();
        _channel.Answer = ApprovalAnswer.Denied;
        var deniedWith = await AskAsync("acme", "dev", "GITHUB_TOKEN", label: "gemini");
        Typing(ValueAction.UseOnce);
        var onceWith = await AskAsync("acme", "dev", "GITHUB_TOKEN", label: "windsurf");

        Assert.Equal([0, 0, 1, 1], _channel.ValuePrompts.Select(prompt => prompt.Suggestions.Count));
        Assert.Equal(ApproverProtocol.Encode(deniedWithout), ApproverProtocol.Encode(deniedWith));
        Assert.Equal(ApproverProtocol.Encode(onceWithout), ApproverProtocol.Encode(onceWith));
        Assert.Equal(AuditDecision.Denied, deniedWith.Decision);
        Assert.Equal(ValueOutcome.UseOnce, onceWith.Outcome);
        LogHoldsNo(_gitHubToken);
    }

    [Fact]
    public async Task Use_this_gives_the_agent_the_suggested_value_once_as_an_approved_read_and_copies_nothing()
    {
        AddGitHub();
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.AnswerValue = _ => (ValueAction.UseExisting, null, 0);
        var item = _vault.EntryUuid(new EntryName("work", "GitHub"));

        var used = await AskAsync("acme", "dev", "GITHUB_TOKEN");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, ValueOutcome.Released, _gitHubToken), (used.Decision, used.Method, used.Outcome, used.Value));
        Assert.Null(Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "GITHUB_TOKEN"), "GITHUB_TOKEN")));

        // SECURITY.md law 3: the value line names the variable asked and the item by ID; the release line names the field given.
        var value = Assert.Single(_log.Lines(), line => line.GetProperty("tool").GetString() == AuditTools.Value);
        Assert.Equal(ValueRequestRules.HeldUnderAnotherName, value.GetProperty("origin").GetString());
        Assert.Equal(("GITHUB_TOKEN", item), (value.GetProperty("args").GetProperty("field").GetString(), value.GetProperty("args").GetProperty("item").GetString()));
        var released = Assert.Single(_log.Lines(), line => line.GetProperty("tool").GetString() == AuditTools.Credential);
        Assert.Equal(("token", item, "granted"), (released.GetProperty("args").GetProperty("field").GetString(), released.GetProperty("args").GetProperty("item").GetString(), released.GetProperty("decision").GetString()));
        LogHoldsNo(_gitHubToken);

        _channel.Answer = ApprovalAnswer.Denied;
        await AskAsync("acme", "dev", "GITHUB_TOKEN", label: "codex");
        Assert.Single(_channel.ValuePrompts[^1].Suggestions);
    }

    [Fact]
    public async Task Use_this_is_checked_again_after_the_answer_and_a_block_set_meanwhile_releases_nothing()
    {
        AddGitHub();
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.AnswerValue = _ => (ValueAction.UseExisting, null, 0);
        _channel.WhileAsking = () => _rules.Rules = _rules.Rules.Ruling(FieldType.Secret, AccessRule.Block);

        var used = await AskAsync("acme", "dev", "GITHUB_TOKEN");

        Assert.Equal((AuditDecision.Denied, AuditMethod.Blocked, null), (used.Decision, used.Method, used.Value));
        Assert.Equal("denied", Assert.Single(_log.Lines(), line => line.GetProperty("tool").GetString() == AuditTools.Value).GetProperty("decision").GetString());
        LogHoldsNo(_gitHubToken);
    }

    [Fact]
    public async Task Use_this_releases_by_the_item_s_ID_and_refuses_a_value_the_file_does_not_hold_yet()
    {
        AddGitHub();
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.AnswerValue = _ => (ValueAction.UseExisting, null, 0);

        // A change not saved yet is not what the file holds, so a release refuses it, as any release does.
        _channel.WhileAsking = () => Assert.True(_vault.SetFields(new EntryName("work", "GitHub"), [new FieldWrite("token", "SENTINEL-UNSAVED")]));

        var used = await AskAsync("acme", "dev", "GITHUB_TOKEN");

        Assert.Equal(AuditDecision.Denied, used.Decision);
        Assert.Null(used.Value);
        LogHoldsNo("SENTINEL-UNSAVED");
    }

    [Fact]
    public void A_TOTP_seed_a_passkey_s_field_and_the_request_words_are_never_offered()
    {
        // Every path, an agent's, a run's, the hook's and the terminal's, finds suggestions through ExistingValues.Matching, which offers
        // only what this allows; keypaste itself can't write these fields, which KeePassXC keeps, so a vault from KeePassXC holds them.
        Assert.All(
            new[] { "otp", "TOTP Seed", "TOTP Settings", "TimeOtp-Secret-Base32", "HmacOtp-Secret", "KPEX_PASSKEY_PRIVATE_KEY_PEM", "KPEX_PASSKEY_USERNAME", CredentialFields.Totp, CredentialFields.Attachment },
            field => Assert.False(ExistingValues.IsOffered(field), $"{field} was offered"));
        Assert.All(new[] { "password", "token", "api key", "GITHUB_TOKEN" }, field => Assert.True(ExistingValues.IsOffered(field), $"{field} was not offered"));
    }

    [Fact]
    public async Task A_blocked_category_and_an_item_the_bridge_can_t_see_are_never_suggested()
    {
        _channel.Answer = ApprovalAnswer.Denied;
        AddToken(new EntryName("work", "GitHub (ci)"), _gitHubToken);
        _rules.Rules = _rules.Rules.Ruling(FieldType.Secret, AccessRule.Block);
        await AskAsync("acme", "dev", "GITHUB_TOKEN", label: "d");
        _rules.Rules = AgentRules.Defaults with { EveryAgentRuns = true };
        await AskAsync("acme", "dev", "GITHUB_TOKEN", label: "e", exposure: ["env/**"]);

        Assert.All(_channel.ValuePrompts, prompt => Assert.Empty(prompt.Suggestions));
    }

    [Fact]
    public async Task A_run_s_Use_this_goes_into_that_run_alone_and_copies_nothing()
    {
        var gitHub = new EntryName("work", "GitHub");
        _vault.AddEntry(new VaultEntry { GroupPath = gitHub.GroupPath, Title = gitHub.Title, Url = "https://github.com" });
        Assert.True(_vault.SetFields(gitHub, [new FieldWrite("api key", _gitHubToken)]));
        _vault.Save();
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.AnswerValue = prompt => (ValueAction.UseExisting, null, 0);

        var reply = await ReleaseEnvAsync(["npm", "run", "seed"], _directory, "GITHUB_KEY");

        var suggestion = Assert.Single(Assert.Single(_channel.ValuePrompts).Suggestions);
        Assert.Equal("api key", suggestion.Field);
        Assert.Equal(_gitHubToken, Assert.Single(reply.Set.Variables, variable => variable.Key == "GITHUB_KEY").Value);
        Assert.Null(Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "GITHUB_KEY"), "GITHUB_KEY")));
        Assert.Equal(_vault.EntryUuid(gitHub), Assert.Single(_log.Lines(), line => line.GetProperty("tool").GetString() == AuditTools.Value).GetProperty("args").GetProperty("item").GetString());
        LogHoldsNo(_gitHubToken);
    }

    [Fact]
    public async Task Let_it_ask_again_ends_a_denial_for_that_agent_and_name_only()
    {
        _channel.Answer = ApprovalAnswer.Denied;
        var denied = await AskAsync("acme", "dev", "STRIPE_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        await AskAsync("acme", "dev", "OTHER_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));

        Assert.False(_authority.LetAskAgain("another-unlock", "agent", _agent, "acme/dev", "STRIPE_KEY"));
        Assert.False(_authority.LetAskAgain(denied.Session!, "agent", "codex", "acme/dev", "STRIPE_KEY"));
        Assert.True(_authority.LetAskAgain(denied.Session!, "agent", _agent, "acme/dev", "STRIPE_KEY"));
        var asked = await AskAsync("acme", "dev", "STRIPE_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        var still = await AskAsync("acme", "dev", "OTHER_KEY");

        Assert.Equal(AuditMethod.Prompt, asked.Method);
        Assert.Equal(AuditMethod.NameDenied, still.Method);
        Assert.Equal(3, _channel.ValuePrompts.Count);
        var cleared = Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Contains("let claude-code ask again for STRIPE_KEY", cleared.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal("person", cleared.GetProperty("actor").GetString());
        Assert.Equal(_agent, cleared.GetProperty("args").GetProperty("agent").GetString());
        Assert.False(cleared.GetProperty("client").TryGetProperty("label", out _));
    }

    [Fact]
    public async Task A_run_s_denial_holds_for_every_run_until_the_vault_locks_whatever_its_command_and_folder()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        var first = await ReleaseEnvAsync(["npm", "run", "seed"], _directory);
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        var second = await ReleaseEnvAsync(["sh", "-c", "env"], Path.GetTempPath());

        Assert.NotEqual(EnvOutcome.Resolved, first.Set.Outcome);
        Assert.NotEqual(EnvOutcome.Resolved, second.Set.Outcome);
        Assert.Single(_channel.ValuePrompts);
        Assert.Contains(_log.Lines(), line => line.GetProperty("method").GetString() == "name-denied");
        Assert.True(_authority.LetAskAgain(_lifetime.Id, "run", string.Empty, "acme/dev", "STRIPE_KEY"));
    }

    [Fact]
    public async Task Let_it_ask_again_follows_the_requester_the_line_records_never_the_name_a_client_gives_itself()
    {
        // An agent with no name, calling itself what a run is called, on one connection.
        var unnamed = $"conn-{Guid.NewGuid():N}";
        _channel.Answer = ApprovalAnswer.Denied;
        await AskAsync("acme", "dev", "STRIPE_KEY", label: null, client: SessionAuthority.RunnerClient, connection: unnamed);
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        await ReleaseEnvAsync(["npm", "run", "seed"], _directory);
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        await AskAsync("acme", "dev", "STRIPE_KEY", label: null, client: SessionAuthority.RunnerClient, connection: unnamed);

        var line = Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "name-denied");
        Assert.Equal("agent", line.GetProperty("requester").GetString());
        Assert.False(line.TryGetProperty("requester_label", out _));
        Assert.True(_authority.LetAskAgain(_lifetime.Id, line.GetProperty("requester").GetString()!, string.Empty, "acme/dev", "STRIPE_KEY"));

        var run = await ReleaseEnvAsync(["npm", "run", "seed"], _directory);
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        var agent = await AskAsync("acme", "dev", "STRIPE_KEY", label: null, client: SessionAuthority.RunnerClient, connection: unnamed);

        Assert.NotEqual(EnvOutcome.Resolved, run.Set.Outcome);
        Assert.Equal(AuditMethod.Prompt, agent.Method);
        Assert.Equal(3, _channel.ValuePrompts.Count);
        Assert.Contains("let an agent without a name ask again", Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed").GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_value_typed_for_an_agent_is_asked_every_time_it_asks_again_whatever_an_always_allow_or_a_rule_says()
    {
        Typing(ValueAction.Save, target: 0);
        await AskAsync("acme", "dev", "STRIPE_KEY");
        AllowUnasked("STRIPE_KEY");
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var asked = _channel.Asked;

        var again = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, _typed), (again.Decision, again.Method, again.Value));
        Assert.Equal(asked + 1, _channel.Asked);
        var prompt = _channel.LastPrompt!;
        Assert.Equal((_agent, "Claude Code", DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)), (prompt.TypedFor?.Agent, prompt.TypedFor?.Client, prompt.TypedFor?.On));
        Assert.False(prompt.OffersAlways);
        LogHoldsNo(_typed);
    }

    [Fact]
    public async Task A_value_typed_into_an_agent_s_save_request_is_asked_every_time_that_agent_asks_whatever_an_always_allow_or_a_rule_says()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.SaveValue = _typed;
        var saved = await SaveAsync(new SaveRequest { Project = "acme", Environment = "dev", Key = "STRIPE_KEY", Reason = "store the new key", Exposure = ["**"] });
        Assert.Equal(AuditDecision.Granted, saved.Decision);
        AllowUnasked("STRIPE_KEY");
        var asked = _channel.Asked;

        var again = await AskAsync("acme", "dev", "STRIPE_KEY");
        var other = await AskAsync("acme", "dev", "STRIPE_KEY", label: "codex");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, _typed), (again.Decision, again.Method, again.Value));
        Assert.Equal(_agent, _channel.LastPrompt!.TypedFor?.Agent);
        Assert.False(_channel.LastPrompt.OffersAlways);
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (other.Decision, other.Method));
        Assert.Equal(asked + 1, _channel.Asked);
        LogHoldsNo(_typed);
    }

    [Fact]
    public async Task A_value_typed_into_a_save_request_for_an_item_s_field_is_marked_for_that_agent()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.SaveValue = _typed;

        var saved = await SaveAsync(new SaveRequest { Item = "work/Stripe (test)", Field = "SIGNING_SECRET", Reason = "store the webhook secret", Exposure = ["**"] });

        Assert.Equal(AuditDecision.Granted, saved.Decision);
        Assert.Equal(_agent, Reopened(vault => vault.TypedFor(new EntryName("work", "Stripe (test)"), "SIGNING_SECRET"))?.Agent);
    }

    [Fact]
    public async Task A_value_typed_for_one_agent_follows_the_rules_for_another()
    {
        Typing(ValueAction.Save, target: 0);
        await AskAsync("acme", "dev", "STRIPE_KEY");
        AllowUnasked("STRIPE_KEY");
        var asked = _channel.Asked;

        var other = await AskAsync("acme", "dev", "STRIPE_KEY", label: "codex");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, _typed), (other.Decision, other.Method, other.Value));
        Assert.Equal(asked, _channel.Asked);
    }

    [Fact]
    public async Task A_value_typed_for_an_agent_follows_the_rules_once_the_person_changes_it()
    {
        Typing(ValueAction.Save, target: 0);
        await AskAsync("acme", "dev", "STRIPE_KEY");
        Assert.True(_vault.SetFields(EnvStore.VariableItem("acme", "STRIPE_KEY"), [new FieldWrite("STRIPE_KEY", "SENTINEL-CHANGED-VALUE")]));
        _vault.Save();
        AllowUnasked("STRIPE_KEY");
        var asked = _channel.Asked;

        var again = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, "SENTINEL-CHANGED-VALUE"), (again.Decision, again.Method, again.Value));
        Assert.Equal(asked, _channel.Asked);
    }

    [Fact]
    public async Task A_run_s_refusal_holds_the_next_run_s_question_back_a_minute_whatever_its_command_folder_and_name()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        await ReleaseEnvAsync(["npm", "run", "seed"], _directory);
        var again = await ReleaseEnvAsync(["sh", "-c", "env"], Path.GetTempPath(), "OTHER_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        await ReleaseEnvAsync(["sh", "-c", "env"], Path.GetTempPath(), "OTHER_KEY");

        Assert.NotEqual(EnvOutcome.Resolved, again.Set.Outcome);
        Assert.Equal(["STRIPE_KEY", "OTHER_KEY"], _channel.ValuePrompts.Select(prompt => prompt.Variable));
    }

    [Fact]
    public async Task A_denied_name_is_refused_unasked_until_the_vault_locks_and_the_refusal_is_recorded()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        var denied = await AskAsync("acme", "dev", "STRIPE_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        var again = await AskAsync("acme", "dev", "STRIPE_KEY");
        var other = await AskAsync("acme", "dev", "OTHER_KEY");

        Assert.Equal((AuditDecision.Denied, ValueOutcome.None), (denied.Decision, denied.Outcome));
        Assert.Equal(AuditMethod.NameDenied, again.Method);
        Assert.Contains(ValueRequestRules.DeniedUntilLock, again.Reason, StringComparison.Ordinal);
        Assert.Equal(2, _channel.ValuePrompts.Count);
        Assert.Equal(AuditMethod.Prompt, other.Method);
        Assert.Contains(_log.Lines(), line => line.GetProperty("method").GetString() == "name-denied");
    }

    [Fact]
    public async Task A_blocked_project_variable_category_refuses_without_a_prompt()
    {
        _rules.Rules = AgentRules.Defaults.Ruling(FieldType.Secret, AccessRule.Block);

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Denied, AuditMethod.Blocked), (reply.Decision, reply.Method));
        Assert.Empty(_channel.ValuePrompts);
        Assert.Equal(0, _channel.Asked);
    }

    [Fact]
    public async Task A_value_the_vault_holds_is_asked_and_released_as_a_request_for_its_field()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await AskAsync("acme", "dev", "SHARED_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.Released, _held), (reply.Decision, reply.Outcome, reply.Value));
        Assert.Empty(_channel.ValuePrompts);
        Assert.NotNull(_channel.LastPrompt);
        Assert.Equal(AuditTools.Credential, Assert.Single(_log.Lines()).GetProperty("tool").GetString());
    }

    [Fact]
    public async Task A_run_missing_a_variable_opens_the_same_prompt_and_use_once_goes_into_that_run_alone()
    {
        Typing(ValueAction.UseOnce);

        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath), connection, Token);
        var reply = await _authority.ReleaseEnvAsync(
            new EnvRequest("acme", ["npm", "run", "seed"], _directory) { Vault = VaultPath, Session = attached.Session!, Keys = ["DATABASE_URL", "STRIPE_KEY"] },
            connection,
            Token);

        var prompt = Assert.Single(_channel.ValuePrompts);
        Assert.Equal((ValueRequester.Run, "npm run seed"), (prompt.Requester, prompt.Command));
        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal(_typed, reply.Set.Variables.Single(variable => variable.Key == "STRIPE_KEY").Value);
        Assert.Null(Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "STRIPE_KEY"), "STRIPE_KEY")));
        Assert.Equal("terminal", Assert.Single(_log.Lines(), line => line.GetProperty("tool").GetString() == AuditTools.Value).GetProperty("actor").GetString());
        LogHoldsNo(_typed);
    }

    [Fact]
    public void A_value_request_and_reply_survive_the_wire_and_only_a_released_reply_carries_a_value()
    {
        var request = new ValueRequest { Project = "acme", Stage = "dev", Variable = "STRIPE_KEY", VariableId = "abcdefgh", Reason = "why", Exposure = ["**"], ClientLabel = _agent, AllowRun = true, Vault = "/v", Session = "s" };
        var released = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "r") { Outcome = ValueOutcome.Released, Value = _held, Recorded = true };
        var saved = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "r") { Outcome = ValueOutcome.Saved, Value = _typed, Reference = "kp://acme/STRIPE_KEY?id=abcdefgh", Recorded = true };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out ValueRequest? decoded));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(released), out ValueReply? releasedBack));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(saved), out ValueReply? savedBack));

        Assert.Equal((request.Where, request.Named, request.VariableId, true), (decoded.Where, decoded.Named, decoded.VariableId, decoded.AllowRun));
        Assert.Equal(ApproverMessageKind.Value, ApproverProtocol.KindOf(ApproverProtocol.Encode(request)));
        Assert.Equal(_held, releasedBack.Value);
        Assert.Null(savedBack.Value);
        Assert.Equal(saved.Reference, savedBack.Reference);
        Assert.DoesNotContain(_typed, Encoding.UTF8.GetString(ApproverProtocol.Encode(saved)), StringComparison.Ordinal);
    }

    private const string _gitHubToken = "SENTINEL-GITHUB-TOKEN";

    private void AddGitHub() => AddToken(new EntryName("work", "GitHub"), _gitHubToken);

    private void AddToken(EntryName item, string token)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title, Url = "https://github.com" });
        Assert.True(_vault.SetFields(item, [new FieldWrite("token", token)]));
        _vault.Save();
    }

    private void Typing(ValueAction action, int? target = null)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.AnswerValue = _ => (action, _typed, target);
    }

    // Both ways a field is released unasked: an Allow rule for project variables, and an Always allow held until the vault locks.
    private void AllowUnasked(string field)
    {
        _rules.Rules = _rules.Rules.Allowing(FieldType.Secret);
        var item = _vault.EntryUuid(EnvStore.VariableItem("acme", field))!;
        Assert.Null(_handler.Hold(new UntilLockedAnswer(_agent, item, field), "acme/dev"));
    }

    private void LogHoldsNo(string value)
    {
        Assert.DoesNotContain(value, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(value, File.ReadAllText(_log.Path), StringComparison.Ordinal);
    }

    private AgentSave Write(SessionLifetime asked, Func<Vault, bool> apply)
    {
        if (!ReferenceEquals(asked, _lifetime) || !_lifetime.IsLive)
        {
            return new AgentSave(AgentSaveOutcome.Locked, "the vault is locked");
        }

        return OwnersWrite.To(_vault, apply);
    }

    private T Reopened<T>(Func<Vault, T> read)
    {
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        return read(reopened);
    }

    private async Task<ValueReply> AskAsync(
        string project,
        string stage,
        string variable,
        bool allowRun = true,
        string reason = "seed the database",
        string? label = _agent,
        string client = "Claude Code",
        string? connection = null,
        IReadOnlyList<string>? exposure = null)
    {
        connection ??= $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient(client, "2.1.0", label) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.RequestValueAsync(
            new ValueRequest { Project = project, Stage = stage, Variable = variable, Reason = reason, Exposure = exposure ?? ["**"], ClientName = client, ClientLabel = label, AllowRun = allowRun, Vault = VaultPath, Session = attached.Session! },
            connection,
            Token);
    }

    private async Task<SaveReply> SaveAsync(SaveRequest request)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.SaveAsync(request with { ClientName = "Claude Code", ClientLabel = _agent, Vault = VaultPath, Session = attached.Session! }, connection, Token);
    }

    private async Task<EnvReply> ReleaseEnvAsync(IReadOnlyList<string> command, string directory, string key = "STRIPE_KEY")
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath), connection, Token);

        return await _authority.ReleaseEnvAsync(
            new EnvRequest("acme", command, directory) { Vault = VaultPath, Session = attached.Session!, Keys = [key] },
            connection,
            Token);
    }

    private async Task<RunReply> RunAsync(IReadOnlyList<string> keys, string label = _agent)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", label) }, connection, Token);

        return await _authority.ReleaseRunAsync(
            new RunRequest
            {
                Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
                Command = ["npm", "run", "seed"],
                Directory = _directory,
                Project = "acme",
                Keys = keys,
                Reason = "seed the database",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = label,
                Vault = VaultPath,
                Session = attached.Session!,
            },
            connection,
            Token);
    }
}
