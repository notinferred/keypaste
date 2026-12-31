using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Projects;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An AI tool set up without a name sees what all agents see, within what its own setup line shows, and asks for each thing they get without asking; a named one is held to the person's sentences alone.</summary>
[Trait("Level", "Integration")]
public sealed class UnnamedAgentTests : IDisposable
{
    private readonly ApproverFixture _fixture = new();

    public UnnamedAgentTests()
    {
        _fixture.Rules.Rules = TestRules.Open;
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
    }

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(null, "env/**", false)]
    [InlineData(null, "tag:env:billing", false)]
    [InlineData(null, "**", true)]
    [InlineData(null, EntryExposure.DefaultGlob, true)]
    [InlineData(null, null, true)]
    [InlineData(ApproverFixture.Agent, "env/**", true)]
    public async Task Only_a_line_that_shows_less_limits_a_tool_without_a_name(string? label, string? pattern, bool isSeen)
    {
        IReadOnlyList<string> line = pattern is null ? [] : [pattern];
        _fixture.Source.Tagged[new EntryName("personal", "bank")] = ["env:home"];

        var listed = await _fixture.Handler.ListAsync(new NamesRequest(line) { ClientLabel = label }, "conn-1", TestContext.Current.CancellationToken);
        var found = await _fixture.Handler.FindAsync(new FindRequest(line, "bank", null, null, null) { ClientLabel = label }, "conn-1", TestContext.Current.CancellationToken);
        var asked = await _fixture.Handler.RequestAsync(Bank(line, label), "conn-1", TestContext.Current.CancellationToken);

        // Without a name it is told none, and asks for what it names itself.
        Assert.Equal((label is not null, false), (listed.Names.Any(entry => entry.Name.Title == "bank"), listed.Complete));
        Assert.Equal(label is not null, found.Found.Count > 0);
        Assert.Equal(isSeen ? AuditMethod.Prompt : AuditMethod.OutOfScope, asked.Method);
        Assert.Equal(isSeen ? 1 : 0, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task Its_line_shows_nothing_that_all_agents_may_not_see()
    {
        _fixture.Rules.Rules = TestRules.Open.Viewing("env/**");

        Assert.Equal(AuditMethod.OutOfScope, (await _fixture.Handler.RequestAsync(Bank(["personal/**"], null), "conn-1", TestContext.Current.CancellationToken)).Method);
    }

    [Theory]
    [InlineData(ApprovalAnswer.Denied, AuditDecision.Denied, null)]
    [InlineData(ApprovalAnswer.ApprovedOnce, AuditDecision.Granted, ApproverFixture.Sentinel)]
    public async Task A_tool_set_to_never_is_asked_about_when_it_asks_without_its_name(ApprovalAnswer answer, AuditDecision decision, string? value)
    {
        _fixture.Rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Allow).Saying(AccessActions.Read, AccessRule.Block, agent: ApproverFixture.Agent);
        _fixture.Channel.Answer = answer;

        var named = await _fixture.Handler.RequestAsync(Bank([], ApproverFixture.Agent), "conn-1", TestContext.Current.CancellationToken);
        Assert.Equal((AuditMethod.Blocked, 0), (named.Method, _fixture.Channel.Asked));

        var unnamed = await _fixture.Handler.RequestAsync(Bank([], null), "conn-2", TestContext.Current.CancellationToken);
        Assert.Equal((decision, AuditMethod.Prompt, value), (unnamed.Decision, unnamed.Method, unnamed.Value));
        Assert.Equal(1, _fixture.Channel.Asked);
    }

    /// <summary>What a tool calls itself is its own word: a connected agent's name in it gets nothing that agent has, and a yes to one name isn't kept for the next.</summary>
    [Fact]
    public async Task A_name_a_tool_gives_itself_brings_no_permission_and_leaves_none()
    {
        _fixture.Rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Allow, agent: ApproverFixture.Agent);
        var named = await _fixture.Handler.RequestAsync(Bank([], ApproverFixture.Agent) with { ClientName = "anything" }, "conn-1", TestContext.Current.CancellationToken);
        Assert.Equal((AuditDecision.Granted, 0), (named.Decision, _fixture.Channel.Asked));

        foreach (var (name, asked) in new[] { ("first-tool", 1), (ApproverFixture.Agent, 2), ("first-tool", 3), (null, 4) })
        {
            var reply = await _fixture.Handler.RequestAsync(Bank([], null) with { ClientName = name }, "conn-2", TestContext.Current.CancellationToken);
            Assert.Equal((AuditMethod.Prompt, asked), (reply.Method, _fixture.Channel.Asked));
        }
    }

    [Fact]
    public async Task Allowing_it_once_answers_that_request_alone()
    {
        _fixture.Rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Allow);

        for (var asked = 1; asked <= 2; asked++)
        {
            var reply = await _fixture.Handler.RequestAsync(Bank([], null), "conn-1", TestContext.Current.CancellationToken);
            Assert.Equal((AuditMethod.Prompt, ApproverFixture.Sentinel, asked), (reply.Method, reply.Value, _fixture.Channel.Asked));
        }
    }

    [Fact]
    public async Task What_all_agents_are_never_given_is_refused_without_asking()
    {
        _fixture.Rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Block);

        var reply = await _fixture.Handler.RequestAsync(Bank([], null), "conn-1", TestContext.Current.CancellationToken);

        Assert.Equal((AuditMethod.Blocked, null, 0), (reply.Method, reply.Value, _fixture.Channel.Asked));
    }

    [Theory]
    [InlineData(AskedFor.Command, AccessActions.Use)]
    [InlineData(AskedFor.Read, AccessActions.Read)]
    [InlineData(AskedFor.Save, AccessActions.Save)]
    [InlineData(AskedFor.Trash, AccessActions.Edit)]
    [InlineData(AskedFor.DeleteForever, AccessActions.DeleteForever)]
    public void What_all_agents_get_without_asking_it_asks_for(AskedFor asked, AccessActions actions)
    {
        var bank = new EntryName("personal", "bank").WithId();
        var field = RequestSubject.OfField("password");
        _fixture.Rules.Rules = TestRules.Open.Saying(actions, AccessRule.Allow);

        Assert.Equal(AccessRule.Allow, _fixture.Handler.Decide(Access(ApproverFixture.Agent), asked, bank, field, hasValue: false).Rule);
        Assert.Equal(AccessRule.Ask, _fixture.Handler.Decide(Access(null), asked, bank, field, hasValue: false).Rule);
    }

    [Fact]
    public void A_search_shows_it_no_value_all_agents_read_without_asking()
    {
        var bank = new EntryName("personal", "bank").WithId();
        _fixture.Rules.Rules = TestRules.Open.Saying(AccessActions.Read, AccessRule.Allow);

        Assert.True(_fixture.Handler.Shown(Access(ApproverFixture.Agent))(bank, "username"));
        Assert.False(_fixture.Handler.Shown(Access(null))(bank, "username"));
    }

    [Theory]
    [InlineData(null, AccessRule.Ask)]
    [InlineData(AccessRule.Allow, AccessRule.Ask)]
    [InlineData(AccessRule.Ask, AccessRule.Ask)]
    [InlineData(AccessRule.Block, AccessRule.Block)]
    public void A_key_marked_not_secret_is_asked_about_unless_it_is_refused(AccessRule? set, AccessRule given)
    {
        using VaultOnDisk on = new(_fixture);
        on.Set("PORT", "3000");
        on.Set("HOST", "localhost");
        NotSecretKeys.Mark(on.Vault, "acme", "PORT");
        _fixture.Rules.Rules = set is { } rule ? TestRules.Open.Saying(AccessActions.Read, rule) : TestRules.Open;

        Assert.Equal(given, Read("PORT"));
        Assert.Equal(set == AccessRule.Block ? AccessRule.Block : AccessRule.Ask, Read("HOST"));

        AccessRule Read(string key) => on.Handler.Decide(Access(null, on.Handler), AskedFor.Read, EnvStore.VariableItem("acme", key), key).Rule;
    }

    /// <summary>A link is decided at both its ends, so a mark on the key that links frees nothing of the item it leads to.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_linked_key_is_asked_about_though_both_its_items_are_allowed_to_all_agents(bool isMarked)
    {
        using VaultOnDisk on = new(_fixture);
        EntryName login = new("work", "Acme");
        on.Vault.AddEntry(new VaultEntry { GroupPath = login.GroupPath, Title = login.Title, Password = "made-up" });
        ProjectTableEdit.Apply(on.Vault, "acme", [new ProjectTableChange(ProjectTableChangeKind.UseLogin, "TOKEN", "dev", Login: new ProjectLogin(login with { Uuid = on.Vault.EntryUuid(login) }, "password"))]);

        if (isMarked)
        {
            NotSecretKeys.Mark(on.Vault, "acme", "TOKEN");
        }

        on.Vault.Save();
        var key = EnvStore.VariableItem("acme", "TOKEN");
        on.Handler.Follow(key, "TOKEN", out var source, out var refusal);
        Assert.Null(refusal);
        Assert.NotNull(source);
        _fixture.Rules.Rules = TestRules.Open.Saying(AccessActions.Read | AccessActions.Use, AccessRule.Allow);

        foreach (var asked in new[] { AskedFor.Read, AskedFor.Command })
        {
            Assert.Equal(AccessRule.Allow, on.Handler.DecideReference(Access(ApproverFixture.Agent, on.Handler), asked, key, "TOKEN", source).Rule);
            Assert.Equal(AccessRule.Ask, on.Handler.DecideReference(Access(null, on.Handler), asked, key, "TOKEN", source).Rule);
        }
    }

    private AgentAccess Access(string? label, ApproverHandler? handler = null)
    {
        Assert.True((handler ?? _fixture.Handler).TryAccess(label, [], out var access, out _));
        return access;
    }

    /// <summary>A real vault behind the same person and rules.</summary>
    private sealed class VaultOnDisk : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-unnamed-").FullName;

        internal VaultOnDisk(ApproverFixture fixture)
        {
            Vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), "correct horse battery staple");
            Handler = new ApproverHandler(new VaultCredentialSource(() => Vault), new VaultEntryNameLister(() => Vault), fixture.Gate, fixture.Rules);
        }

        internal Vault Vault { get; }

        internal ApproverHandler Handler { get; }

        internal void Set(string key, string value) => ProjectTableEdit.Apply(Vault, "acme", [new ProjectTableChange(ProjectTableChangeKind.SetValue, key, "dev", value)]);

        public void Dispose()
        {
            Vault.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static CredentialRequest Bank(IReadOnlyList<string> line, string? label) => new()
    {
        Entry = "personal/bank",
        Field = "password",
        Reason = "deploy billing to staging",
        Exposure = line,
        ClientName = "claude-code",
        ClientLabel = label,
    };
}
