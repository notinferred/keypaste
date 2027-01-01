using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.SiteIcons;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault's rules on the request path: the owner follows them only while the seal its vault's key wrote for this home
/// holds; anything else leaves every value asked and every run off, and the file as it is.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SealedAgentRulesTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _password = "SENTINEL-SEALED-PASSWORD";
    private const string _site = "https://github.com:443";
    private const string _fill = $"\n[[fill]]\npairing = \"work laptop\"\npaired = \"2026-11-01T09:30:00Z\"\norigin = \"{_site}\"\nitem = \"0123456789abcdef0123456789abcdef\"\n";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-sealed-rules-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly AgentRulesFile _file;
    private readonly SealedAgentRules _rules;
    private readonly SessionAuthority _authority;

    public SealedAgentRulesTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = _password });
        Assert.True(_vault.AddTag(new EntryName("work", "github"), "env:shop"));
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _file = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, VaultPath));
        _rules = Sealer(_file, _vault, _lifetime.RulesWrite);

        var handler = new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules);
        _authority = new SessionAuthority(VaultIdentity.Of(_directory, VaultPath), () => _lifetime, handler, () => _log.Log, clock: _clock);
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
    public async Task A_sealed_Allow_releases_unasked()
    {
        Assert.True(_rules.TryChange(rules => TestRules.Connected(rules).Letting(FieldType.Secret), out var problem), problem);

        var reply = await RequestAsync();

        Assert.Equal((AuditMethod.Allowed, _password), (reply.Method, reply.Value));
        Assert.Null(_rules.Ignored);
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>A change somebody asked for that could not be saved is told once, and the types keypaste records by itself are not.</summary>
    [Fact]
    public void Only_a_change_somebody_asked_for_is_told_as_not_kept()
    {
        var told = 0;
        var rules = new SealedAgentRules(_file, () => _vault, new RulesWrite(), _ => new AgentSave(AgentSaveOutcome.Refused, "the vault was locked"), notKept: () => told++);
        Assert.True(rules.TryRead(out _, out _));
        _ = _vault.Types.Effective("0b1c", "token", FieldType.Secret);
        Assert.True(SealedAgentRules.HoldsSeenTypes(_vault));

        Assert.False(rules.TryRecordSeen(out _));
        Assert.Equal(0, told);

        Assert.False(rules.TryChange(held => held.Connecting(_agent), out _));
        Assert.Equal(1, told);
    }

    /// <summary>A never for a field holds under the name the field is given, at once and in the file after the next change, and a yes doesn't follow.</summary>
    [Fact]
    public void A_never_follows_its_fields_rename_and_a_yes_does_not()
    {
        var item = new EntryName("work", "github");
        _vault.SetFields(item, [new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text), new FieldWrite("Code", "x1", Protect: true, Type: FieldType.Secret)]);
        var id = _vault.EntryUuid(item)!;
        Assert.True(_rules.TryChange(
            rules => (rules with { Sentences = rules.Sentences.Reading() }).SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Item = id, Field = "Region" }, _agent)
                .SayingIn(_vault, AccessActions.Read, AccessRule.Allow, new AccessPlace { Item = id, Field = "Code" }, _agent),
            out var problem), problem);
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Of("Region"), Of("Code")));

        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Region", "Area"), new FieldEdit("Code", "Word")] });
        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Area", "Zone")] });

        Assert.Equal(AccessRule.Block, Of("Zone"));
        Assert.NotEqual(AccessRule.Allow, Of("Word"));
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out problem), problem);
        Assert.Equal(AccessRule.Block, Of("Zone"));

        AccessRule Of(string field)
        {
            Assert.True(_rules.TryRead(out var now, out var why), why);
            return LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, VaultPath), now.Sentences).Request(Who.Agent(_agent), AccessActions.Read, id, field, new RuledType(FieldType.Text))!.Decide(default).Answer;
        }
    }

    /// <summary>A rename leaves nothing for the lock to write.</summary>
    [Fact]
    public void A_rename_writes_nothing()
    {
        var item = new EntryName("work", "github");
        _vault.SetFields(item, [new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text)]);
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        var before = File.ReadAllText(_file.Path);

        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Region", "Zone")] });

        Assert.True(_rules.TryRecordSeen(out problem), problem);
        Assert.False(SealedAgentRules.HoldsSeenTypes(_vault));
        Assert.Equal(before, File.ReadAllText(_file.Path));
    }

    /// <summary>
    /// An Allow and an agent written into the file by hand, with or without the old seal, are ignored and the file is left as it is. The agent
    /// connected in the vault reads nothing, as a newly connected one does, and the one written in gets nothing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hand_edited_Allow_is_ignored_and_the_connected_agent_reads_nothing(bool keepsTheSeal)
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        Assert.True(_file.TryReadFile(out var sealedRead, out problem), problem);
        Assert.True(_file.TryWrite(sealedRead.Rules.Letting(FieldType.Secret).Connecting("cursor"), keepsTheSeal ? sealedRead.Seal : null, out problem), problem);
        var edited = File.ReadAllText(_file.Path);

        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var first = await RequestAsync();
        var second = await RequestAsync();
        var written = await RequestAsync("cursor");

        Assert.Equal((NothingGiven.Method, NothingGiven.Method, AuditMethod.NotConnected), (first.Method, second.Method, written.Method));
        Assert.Equal((null, null), (first.Value, written.Value));
        Assert.Equal(0, _channel.Asked);
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        AsksAsNewlyConnected(_rules, _agent);
        Assert.Equal(edited, File.ReadAllText(_file.Path));
    }

    /// <summary>
    /// Under an older copy of the vault, the agents connected since still ask, every never holds and no answer allows. A card's Always allow
    /// gives that request its value, isn't kept, and says why.
    /// </summary>
    [Fact]
    public async Task An_older_copy_of_the_vault_asks_every_time_and_keeps_no_Always_allow()
    {
        Assert.True(_rules.TryChange(rules => rules, out var problem), problem);
        var olderPath = Path.Combine(_directory, "older.kdbx");
        File.Copy(VaultPath, olderPath);
        Assert.True(_rules.TryChange(rules => TestRules.Connected(rules).Letting(FieldType.Secret).Saying(FieldType.Note, AccessRule.Block), out problem), problem);
        var written = File.ReadAllText(_file.Path);
        using var older = ClaimedVault.Open(olderPath, EnvStoreTests.MasterPassword);
        var rules = Sealer(_file, older);
        var handler = new ApproverHandler(new VaultCredentialSource(() => older, _clock), new VaultEntryNameLister(() => older), _gate, new ReadingRules(rules));
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var first = await handler.RequestAsync(Request(), "conn-1", Token);
        var second = await handler.RequestAsync(Request(), "conn-1", Token);
        var never = await handler.RequestAsync(Request() with { Field = "notes" }, "conn-1", Token);

        Assert.Equal((_password, _password), (first.Value, second.Value));
        Assert.Equal((AuditMethod.Prompt, AuditMethod.Prompt, AuditMethod.InvalidRequest), (first.Method, second.Method, never.Method));
        Assert.Equal(2, _channel.Asked);
        Assert.Contains($"could not keep Always allow: {SealedAgentRules.NewerText}", first.Reason, StringComparison.Ordinal);
        Assert.NotNull(rules.Ignored);
        Assert.Equal(written, File.ReadAllText(_file.Path));
    }

    /// <summary>
    /// The first vault's file, put where a copy's would be, holds its seal there. The copy refuses what it refuses, and asks for what it
    /// allows: the file says whose vault it is for.
    /// </summary>
    [Fact]
    public async Task A_vaults_file_put_at_its_copys_place_allows_the_copy_nothing()
    {
        Assert.True(_rules.TryChange(
            rules => TestRules.Connected(rules)
                .SayingIn(_vault, AccessActions.Read, AccessRule.Allow, AccessPlace.Everywhere, _agent)
                .SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Item = _vault.EntryUuid(new EntryName("work", "github")), Field = "notes" }, _agent),
            out var problem), problem);
        var copyPath = Path.Combine(_directory, "copy.kdbx");
        File.Copy(VaultPath, copyPath);
        var file = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, copyPath));
        File.Copy(_file.Path, file.Path);
        using var copy = ClaimedVault.Open(copyPath, EnvStoreTests.MasterPassword);
        var copyWriting = new RulesWrite();
        var rules = Sealer(file, copy, copyWriting);
        var handler = new ApproverHandler(new VaultCredentialSource(() => copy, _clock), new VaultEntryNameLister(() => copy), _gate, rules);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var first = await RequestAsync();
        var asked = await handler.RequestAsync(Request(), "conn-1", Token);
        var never = await handler.RequestAsync(Request() with { Field = "notes" }, "conn-1", Token);

        Assert.Null(rules.Ignored);
        Assert.Equal(_vault.NewAccessId, _lifetime.RulesWrite.KeptAccessId(_file.VaultKey));
        Assert.Null(copyWriting.KeptAccessId(file.VaultKey));
        Assert.Equal((AuditMethod.Allowed, AuditMethod.Prompt, AuditMethod.Blocked), (first.Method, asked.Method, never.Method));
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>
    /// keypaste 1.0.0, used again in this home, seals its own file and counts it in its own record. This one goes by neither once it has a
    /// file of its own.
    /// </summary>
    [Fact]
    public void A_change_keypaste_1_0_0_makes_afterwards_is_not_followed()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        var counted = _vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.CountField).Single(record => record.Title == SealedAgentRules.CountTitle(_file.HomeId()!)).Value;
        WriteSealedAsWritten(Earlier(cursorRun: 0), isFirst: false);

        Assert.True(_rules.TryRead(out var held, out _));

        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        Assert.DoesNotContain(held.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);
        Assert.Contains(held.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Who.Name: "cursor", Place.Fields: FieldGroup.Passwords });
        Assert.Equal(counted, _vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.CountField).Single(record => record.Title == SealedAgentRules.CountTitle(_file.HomeId()!)).Value);
    }

    /// <summary>An Always allow confirmed on a prompt is sealed like any change, so the next request is released unasked.</summary>
    [Fact]
    public async Task An_always_answered_on_a_prompt_is_sealed_and_holds()
    {
        Assert.True(_rules.TryChange(rules => TestRules.Connected(rules), out var problem), problem);
        Assert.Null(_lifetime.RulesWrite.KeptAccessId(_file.VaultKey));
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var first = await RequestAsync();
        var second = await RequestAsync();

        Assert.Equal((AuditMethod.Prompt, AuditMethod.Allowed), (first.Method, second.Method));
        Assert.Equal(1, _channel.Asked);
        Assert.Null(_rules.Ignored);
    }

    /// <summary>A file this owner sealed, put back after a later sealed change, is ignored: the seal covers the vault's count of changes.</summary>
    [Fact]
    public async Task An_older_sealed_file_put_back_is_ignored_and_the_agent_reads_nothing()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent).Letting(FieldType.Secret), out var problem), problem);
        var older = File.ReadAllText(_file.Path);
        Assert.True(_rules.TryChange(rules => rules.Saying(FieldType.Secret, AccessRule.Ask), out problem), problem);
        File.WriteAllText(_file.Path, older);

        var reply = await RequestAsync();

        Assert.Equal((NothingGiven.Method, null), (reply.Method, reply.Value));
        Assert.Equal("blocked", _log.LastMethod);
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        AsksAsNewlyConnected(_rules, _agent);
    }

    /// <summary>What the vault keeps of a connected agent is neither its ID nor its name, and goes in the save that disconnects it.</summary>
    [Fact]
    public void The_vault_keeps_a_fingerprint_until_the_agent_is_disconnected()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        Assert.True(_rules.TryRead(out var held, out _));
        var id = Assert.Single(held.Agents).Connection!;
        var kept = Connected();

        Assert.Matches("^[0-9a-f]{64}$", kept);
        Assert.DoesNotContain(id, kept, StringComparison.Ordinal);

        Assert.True(_rules.TryChange(rules => rules.Disconnecting(_agent), out problem), problem);
        Assert.Empty(Connected());
        using var saved = Vault.OpenReadOnly(VaultPath, EnvStoreTests.MasterPassword);
        Assert.Empty(Connected(saved));
        File.Delete(_file.Path);
        Assert.True(_rules.TryRead(out held, out _));
        Assert.Empty(held.Agents);
    }

    /// <summary>An agent disconnected while its vault's rules are ignored is connected no longer, whatever the vault still keeps.</summary>
    [Fact]
    public async Task An_agent_disconnected_while_the_rules_are_ignored_gets_nothing()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        File.Delete(_file.Path);
        AsksAsNewlyConnected(_rules, _agent);

        Assert.True(AgentConnections.In(_directory).TryDisconnect(_agent, out problem), problem);

        Assert.Equal(AuditMethod.NotConnected, (await RequestAsync()).Method);
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>What another program writes in the vault's record connects no agent, since it can't know an ID it isn't told.</summary>
    [Theory]
    [InlineData("claude-code")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task A_record_written_by_somebody_else_connects_nothing(string record)
    {
        Assert.True(_rules.TryChange(TestRules.Connected, out var problem), problem);
        File.Delete(_file.Path);
        Record(record);

        Assert.Equal(AuditMethod.NotConnected, (await RequestAsync()).Method);
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>A copy of the vault on another computer connects nothing there by what it keeps for this one, though both know the agent's ID.</summary>
    [Fact]
    public void The_record_holds_on_this_computer_alone()
    {
        Assert.True(_rules.TryChange(TestRules.Connected, out var problem), problem);
        var kept = Connected();
        var other = Path.Combine(_directory, "other-home");
        var otherFile = RulesIn(other);
        Assert.True(otherFile.TryEnsureHomeId(out var home, out problem), problem);
        File.Copy(Path.Combine(Path.GetDirectoryName(_file.HomeIdPath)!, "agent-connections.json"), Path.Combine(Path.GetDirectoryName(otherFile.HomeIdPath)!, "agent-connections.json"));
        _vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.CountTitle(home)), AcafIds.Agent, SealedAgentRules.CountField, "1");
        _vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.CountTitle(home)), AcafIds.Agent, SealedAgentRules.ConnectedField, kept);

        var there = Sealer(otherFile, _vault);

        Assert.True(there.TryRead(out var held, out _));
        Assert.Equal(SealedAgentRules.MissingText, there.Ignored);
        Assert.Empty(held.Agents);
    }

    /// <summary>A vault that keeps no record, as one that was read-only since, is no failure: its agents are refused until they are connected again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_a_record_the_agents_are_refused(bool isReadOnly)
    {
        Assert.True(_rules.TryChange(TestRules.Connected, out var problem), problem);
        Record(string.Empty);
        _vault.Save();
        File.Delete(_file.Path);
        using var mark = isReadOnly ? ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath) : null;

        var reply = await RequestAsync();

        Assert.Equal((AuditMethod.NotConnected, SealedAgentRules.MissingText), (reply.Method, _rules.Ignored));
    }

    /// <summary>
    /// While the rules aren't used, an agent that saw less than a newly connected one is told no names, and one shown every project still is.
    /// Each asks by an exact name, reads nothing since that is off, and gets one answer for an item it can't see and for one that isn't there.
    /// </summary>
    [Theory]
    [InlineData("only another folder", true)]
    [InlineData("one item hidden", true)]
    [InlineData("every project", false)]
    [InlineData("nothing said", false)]
    public async Task An_agent_that_saw_less_is_told_no_names_while_the_rules_are_not_used(string seen, bool isLess)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "personal", Title = "bank", Password = "SENTINEL-SEALED-BANK" });
        _vault.Save();
        var who = Who.Agent(_agent);
        var linked = LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, VaultPath), AccessSentences.Defaults);
        var hidden = new SightSentence("hidden", who, AccessPlace.Everywhere, Sight.Unlisted);
        SightSentence[] said = seen switch
        {
            "only another folder" => [hidden, new("shown", who, new AccessPlace { Pattern = "personal/**" }, Sight.Shown)],
            "one item hidden" => [new("never", who, new AccessPlace { Vault = linked.Vault, Item = _vault.EntryUuid(new EntryName("work", "github"))! }, Sight.Never)],
            "every project" => [hidden, new("shown", who, new AccessPlace { Stages = StageKind.Any }, Sight.Shown)],
            _ => [],
        };
        Assert.True(_rules.TryChange(rules => said.Aggregate(rules.Connecting(_agent) with { Sentences = linked.Sentences }, (held, one) => held.Seeing(one)), out var problem), problem);
        Assert.True(_rules.TryRead(out var saved, out problem), problem);
        Assert.All(said, sentence => Assert.Contains(sentence, saved.Sentences.Seen));
        File.Delete(_file.Path);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var connection = await AttachAsync();

        var listed = await _authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" }, connection, Token);
        var found = await _authority.FindAsync(new FindRequest(["**"], "github", null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" }, connection, Token);
        var asked = await RequestAsync();
        var unseen = await _authority.RequestAsync(Request() with { Entry = "personal/bank" }, connection, Token);
        var missing = await _authority.RequestAsync(Request() with { Entry = "personal/nothing" }, connection, Token);
        var field = await _authority.RequestAsync(Request() with { Field = "RECOVERY" }, connection, Token);

        Assert.Equal((isLess, isLess, !isLess), (listed.Names.Count == 0, found.Found.Count == 0, listed.Complete));
        Assert.Equal((NothingGiven.Method, null, 0), (asked.Method, asked.Value, _channel.Asked));
        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope), (unseen.Decision, unseen.Method));
        Assert.Equal((unseen.Decision, unseen.Method, unseen.Value), (missing.Decision, missing.Method, missing.Value));
        Assert.Equal((NothingGiven.Reason, NothingGiven.Reason), (asked.Reason, field.Reason));
    }

    /// <summary>What was hidden from all agents was hidden from one without a name too, so it is told no names either while the rules aren't used.</summary>
    [Fact]
    public async Task An_agent_without_a_name_is_told_no_names_while_the_rules_are_not_used_where_all_agents_saw_less()
    {
        _vault.AddTag(new EntryName("work", "github"), "env:shop:dev");
        _vault.Save();
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent).Seeing(new SightSentence("hidden", Who.AllAgents, AccessPlace.Everywhere, Sight.Unlisted)), out var problem), problem);
        var connection = $"conn-{Guid.NewGuid():N}";
        await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", null) }, connection, Token);

        Assert.Empty((await _authority.ListAsync(new NamesRequest(["**"]) { Vault = VaultPath, Session = "session-one" }, connection, Token)).Names);
        File.Delete(_file.Path);

        Assert.Empty((await _authority.ListAsync(new NamesRequest(["**"]) { Vault = VaultPath, Session = "session-one" }, connection, Token)).Names);
    }

    /// <summary>Starting the rules over shows an agent that saw less nothing until the person says what, and leaves the others as newly connected.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Starting_over_shows_an_agent_that_saw_less_nothing(bool damagedChange)
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent).Connecting("cursor").Seeing(new SightSentence("hidden", Who.Agent(_agent), AccessPlace.Everywhere, Sight.Unlisted)), out var problem), problem);
        File.Delete(_file.Path);
        if (damagedChange)
        {
            File.WriteAllText(_file.Path + ".next", "damaged change");
        }

        Assert.Equal(!damagedChange, _rules.TryRead(out _, out _));
        Assert.True(_rules.TryStartOver(damagedChange ? null : SealedAgentRules.MissingText, out problem), problem);

        Assert.True(_rules.TryRead(out var held, out problem), problem);
        Assert.Null(_rules.Ignored);
        var linked = LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, VaultPath), held.Sentences);
        Assert.Equal(("Nothing", "All projects"), (SeenChoice.Of(linked, Who.Agent(_agent)).Words(), SeenChoice.Of(linked, Who.Agent("cursor")).Words()));
    }

    /// <summary>
    /// Starting over where all agents saw less shows all of them nothing. Of one agent alone it is said for all agents, since its page sets
    /// theirs; of several, each keeps its own too, so an answer for all agents shows none of them more.
    /// </summary>
    [Theory]
    [InlineData("", "")]
    [InlineData(_agent, "")]
    [InlineData(_agent + " cursor", _agent + " cursor")]
    public void Starting_over_shows_all_agents_nothing_where_they_saw_less(string connected, string own)
    {
        Assert.True(_rules.TryChange(rules => connected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Aggregate(rules, (held, agent) => held.Connecting(agent)).Seeing(new SightSentence("hidden", Who.AllAgents, AccessPlace.Everywhere, Sight.Unlisted)), out var problem), problem);
        File.Delete(_file.Path);
        Assert.True(_rules.TryRead(out _, out _));

        Assert.True(_rules.TryStartOver(SealedAgentRules.MissingText, out problem), problem);

        Assert.True(_rules.TryRead(out var held, out problem), problem);
        var linked = LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, VaultPath), held.Sentences);
        Assert.All(held.Agents.Select(agent => Who.Agent(agent.Name)).Append(Who.AllAgents), who => Assert.Equal("Nothing", SeenChoice.Of(linked, who).Words()));
        Assert.Equal(own.Split(' ', StringSplitOptions.RemoveEmptyEntries), held.Sentences.Seen.Where(sentence => !sentence.IsDefault && sentence.Who != Who.AllAgents).Select(sentence => sentence.Who.Name));
    }

    /// <summary>A change a read-only vault can't count is refused with that reason alone, and nothing beside the vault changes.</summary>
    [Fact]
    public void A_read_only_vault_refuses_a_change_and_leaves_the_file_as_it_was()
    {
        Assert.True(_rules.TryChange(TestRules.Connected, out var problem), problem);
        var before = File.ReadAllBytes(_file.Path);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);

        Assert.False(_rules.TryChange(rules => rules.Letting(FieldType.Secret), out problem));

        Assert.Equal("the vault file is read-only", problem);
        Assert.Equal(before, File.ReadAllBytes(_file.Path));
        Assert.Null(_rules.Ignored);
    }

    /// <summary>The record is keypaste's own: an agent that sees every item neither finds it, lists it nor reads it.</summary>
    [Fact]
    public async Task No_agent_finds_lists_or_reads_the_record()
    {
        Assert.True(_rules.TryChange(rules => TestRules.Open.Connecting(_agent).Letting(FieldType.Secret).Letting(FieldType.Text), out var problem), problem);
        Assert.Equal(AuditMethod.Allowed, (await RequestAsync()).Method);
        var title = SealedAgentRules.CountTitle(_file.HomeId()!);
        var connection = await AttachAsync();

        var listed = await _authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" }, connection, Token);
        var found = await _authority.FindAsync(new FindRequest(["**"], title, null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" }, connection, Token);

        Assert.NotEmpty(listed.Names);
        Assert.DoesNotContain(listed.Names, entry => entry.Name.Title.Contains("agent-rules", StringComparison.Ordinal));
        Assert.Empty(found.Found);

        foreach (var field in new[] { SealedAgentRules.ConnectedField, "password" })
        {
            var read = await _authority.RequestAsync(Request() with { Entry = $"{ReservedGroups.Keys}/{title}", Field = field }, connection, Token);
            Assert.Equal((AuditDecision.Denied, null), (read.Decision, read.Value));
        }

        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>The key of the saved website icons is keypaste's own too, with every item shown and every kind of value allowed.</summary>
    [Fact]
    public async Task No_agent_finds_lists_or_reads_the_key_of_the_website_icons()
    {
        Assert.True(_rules.TryChange(rules => TestRules.Open.Connecting(_agent).Letting(FieldType.Secret).Letting(FieldType.Text), out var problem), problem);
        Assert.True(_vault.WriteRecord(new EntryName(ReservedGroups.Keys, ReservedGroups.SiteIconsKey), AcafIds.Agent, SiteIconKey.KeyField, Convert.ToBase64String(new byte[32])));
        _vault.Save();
        var connection = await AttachAsync();

        var listed = await _authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" }, connection, Token);
        var found = await _authority.FindAsync(new FindRequest(["**"], ReservedGroups.SiteIconsKey, null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" }, connection, Token);
        var read = await _authority.RequestAsync(Request() with { Entry = $"{ReservedGroups.Keys}/{ReservedGroups.SiteIconsKey}", Field = SiteIconKey.KeyField }, connection, Token);

        Assert.NotEmpty(listed.Names);
        Assert.DoesNotContain(listed.Names, entry => entry.Name.Title == ReservedGroups.SiteIconsKey);
        Assert.Empty(found.Found);
        Assert.Equal((AuditDecision.Denied, null, 0), (read.Decision, read.Value, _channel.Asked));
    }

    /// <summary>The key of the website icons goes with whichever save comes next, and where it can't be made that save still keeps a Never, a Disconnect and what the vault knows its agents by.</summary>
    [Fact]
    public void A_save_keeps_the_agents_settings_where_the_key_of_the_website_icons_cant_be_made()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "site", Password = _password, Url = "https://github.com" });
        _vault.Save();
        var icons = SavedSiteIcons.Open(_directory, VaultIdentity.Of(_directory, VaultPath), _vault);
        var tried = 0;
        icons.WriteKey = _ =>
        {
            tried++;
            throw new InvalidOperationException("injected");
        };
        icons.Keep(_vault, "github.com", new SavedSiteIcon(SiteIconSet.None, _clock.GetUtcNow()));

        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent).Connecting("cursor").Saying(FieldType.Secret, AccessRule.Block), out var problem), problem);
        Assert.True(_rules.TryChange(rules => rules.Disconnecting("cursor"), out problem), problem);

        // The rules' own key, the change and the Disconnect are each a save.
        Assert.Equal(3, tried);
        using var file = Vault.OpenReadOnly(VaultPath, EnvStoreTests.MasterPassword);
        Assert.Null(SiteIconKey.Of(file));
        Assert.Equal(Connected(), Connected(file));
        Assert.Single(Connected(file).Split(' '));
        var reread = Sealer(_file, file);
        Assert.True(reread.TryRead(out var held, out problem), problem);
        Assert.Null(reread.Ignored);
        Assert.Equal((AccessRule.Block, _agent), (held.Answers(FieldType.Secret), Assert.Single(held.Agents).Name));
    }

    /// <summary>Two homes sharing one vault each keep their own rules across the other's sealed changes.</summary>
    [Fact]
    public void Two_homes_sharing_a_vault_each_keep_their_rules_across_the_others_change()
    {
        var other = Sealer(RulesIn(Path.Combine(_directory, "other-home")), _vault);
        Assert.True(_rules.TryChange(rules => rules.Letting(FieldType.Secret), out var problem), problem);
        Assert.True(other.TryChange(rules => rules.Letting(FieldType.Note), out problem), problem);
        Assert.True(other.TryChange(rules => rules.Saying(FieldType.Note, AccessRule.Block), out problem), problem);

        Assert.True(_rules.TryRead(out var here, out _));
        Assert.True(other.TryRead(out var there, out _));
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (here.Answers(FieldType.Secret), here.Answers(FieldType.Note)));
        Assert.Equal((AccessRule.Ask, AccessRule.Block), (there.Answers(FieldType.Secret), there.Answers(FieldType.Note)));
        Assert.Null(_rules.Ignored);
        Assert.Null(other.Ignored);
    }

    /// <summary>
    /// Two copies of the vault that each sealed a change for their own home merge to a vault both seals hold under, since each
    /// home's count is a record of its own and a merge settles a record changed in both copies as one whole.
    /// </summary>
    [Fact]
    public void A_merge_of_two_copies_each_sealing_its_own_home_keeps_both_counts()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        var otherFile = RulesIn(Path.Combine(_directory, "other-home"));
        using var theirs = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        Assert.True(Sealer(otherFile, theirs).TryChange(rules => rules.Letting(FieldType.Note), out problem), problem);

        Vault? merged = null;
        var mine = new SealedAgentRules(_file, () => _vault, new RulesWrite(), edit =>
        {
            edit(_vault);
            var save = _vault.MergeAnotherSave();
            merged = save.Copy;
            return save.Outcome == VaultMergeSaveOutcome.Saved ? AgentSave.Saved : new AgentSave(AgentSaveOutcome.Failed, save.Reason);
        });
        Assert.True(mine.TryChange(rules => rules.Letting(FieldType.Secret), out problem), problem);

        using (merged)
        {
            Assert.NotNull(merged);
            var here = new SealedAgentRules(_file, () => merged, new RulesWrite(), _ => AgentSave.Saved);
            var there = new SealedAgentRules(otherFile, () => merged, new RulesWrite(), _ => AgentSave.Saved);
            Assert.True(here.TryRead(out var heldHere, out _));
            Assert.True(there.TryRead(out var heldThere, out _));
            Assert.Equal((null, null), (here.Ignored, there.Ignored));
            Assert.Equal(AccessRule.Allow, heldHere.Answers(FieldType.Secret));
            Assert.Equal(AccessRule.Allow, heldThere.Answers(FieldType.Note));
        }
    }

    /// <summary>
    /// A file sealed in another home, its identity and the vault's key with it, is not this home's: this home's identity is
    /// its own, so the seal does not hold here.
    /// </summary>
    [Fact]
    public async Task A_file_copied_from_another_home_is_ignored()
    {
        var other = Path.Combine(_directory, "other-home");
        var otherFile = RulesIn(other);
        Assert.True(Sealer(otherFile, _vault).TryChange(rules => TestRules.Connected(rules).Letting(FieldType.Secret), out var problem), problem);
        Assert.True(_file.TryEnsureHomeId(out _, out problem), problem);
        Directory.CreateDirectory(Path.GetDirectoryName(_file.Path)!);
        File.Copy(otherFile.Path, _file.Path);

        var reply = await RequestAsync();

        Assert.Equal(AuditMethod.NotConnected, reply.Method);
        Assert.Null(reply.Value);
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
    }

    /// <summary>A sealed file read against a vault that does not hold the key, as another vault or one that lost it, is ignored.</summary>
    [Fact]
    public async Task A_vault_without_the_key_ignores_the_file()
    {
        using var another = ClaimedVault.Create(Path.Combine(_directory, "another.kdbx"), EnvStoreTests.MasterPassword);
        Assert.True(Sealer(_file, another).TryChange(rules => TestRules.Connected(rules).Letting(FieldType.Secret), out var problem), problem);

        var reply = await RequestAsync();

        Assert.Equal(AuditMethod.NotConnected, reply.Method);
        Assert.Null(reply.Value);
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
    }

    /// <summary>The key is made in keypaste's own group the first time the owner seals, and kept there.</summary>
    [Fact]
    public void The_key_is_made_once_in_a_reserved_group()
    {
        Assert.Empty(_vault.ReadRecords(ReservedGroups.Keys, "key"));
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        var key = Keys().Single();
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out problem), problem);

        Assert.Equal(key, Keys().Single());

        IEnumerable<string?> Keys() => _vault.ReadRecords(ReservedGroups.Keys, "key").Where(record => record.Value is { Length: > 0 }).Select(record => record.Value);
    }

    [Fact]
    public async Task A_lock_releases_nothing_and_changes_nothing()
    {
        Assert.True(_rules.TryChange(rules => rules.Letting(FieldType.Secret), out var problem), problem);
        var connection = await AttachAsync();
        _lifetime.End();

        var reply = await _authority.RequestAsync(Request(), connection, Token);
        var change = _authority.ChangeRules(_agent, rules => rules.Connecting(_agent), "keypaste app", out _);

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Null(reply.Value);
        Assert.False(change.Changed);
        Assert.DoesNotContain(_password, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A damaged change that the vault counted stops the request before anyone can be asked.</summary>
    [Fact]
    public async Task A_request_is_refused_while_the_counted_change_is_damaged()
    {
        Assert.True(_rules.TryChange(TestRules.Connected, out var problem), problem);
        File.Move(_file.Path, _file.Path + ".next");
        File.WriteAllText(_file.Path + ".next", "damaged change");
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync();

        Assert.Equal((AuditDecision.Denied, null), (reply.Decision, reply.Value));
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>The confirmation says whether the vault has any record with which to recover a Never.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Starting_over_warns_before_replacing_the_home_identity(bool known)
    {
        if (known)
        {
            Assert.True(_rules.TryChange(rules => rules.Saying(FieldType.Note, AccessRule.Block), out var problem), problem);
        }

        File.WriteAllText(_file.HomeIdPath, "broken");
        _channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _channel.WhileEditing = () => Assert.Equal("broken", File.ReadAllText(_file.HomeIdPath));

        var reply = await StartOverAsync();

        var confirmation = string.Join(' ', _channel.LastEditPrompt!.Changes);
        Assert.Contains("agents.id", confirmation, StringComparison.Ordinal);
        Assert.Equal(!known, confirmation.Contains("can't recover any Nevers", StringComparison.Ordinal));
        Assert.True(reply.Changed, reply.Reason);
        Assert.NotNull(_file.HomeId());
        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(known ? AccessRule.Block : AccessRule.Ask, held.Answers(FieldType.Note));
    }

    /// <summary>Permission to replace a damaged rules file does not cover an identity damaged while the question is open.</summary>
    [Fact]
    public async Task An_answer_about_one_vault_cannot_replace_the_homes_identity()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        File.WriteAllText(_file.Path, "broken rules");
        _channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _channel.WhileEditing = () => File.WriteAllText(_file.HomeIdPath, "broken identity");

        var reply = await StartOverAsync();

        Assert.False(reply.Changed);
        Assert.Contains("try again", reply.Reason, StringComparison.Ordinal);
        Assert.Equal("broken identity", File.ReadAllText(_file.HomeIdPath));
        Assert.Equal("broken rules", File.ReadAllText(_file.Path));
    }

    /// <summary>Rules that are ignored start over only once the person here agrees, so an owner with nobody to ask leaves them, and rules in use are not asked about.</summary>
    [Fact]
    public async Task Starting_over_from_keypaste_agents_is_never_made_unasked()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        var connection = await AttachAsync();
        var request = new StartOverRequest(VaultPath, "session-one");

        var inUse = await _authority.StartOverAsync(request, connection, Token);
        Assert.True(_file.TryWrite(AgentRules.Defaults.Letting(FieldType.Secret), seal: null, out problem), problem);
        var edited = File.ReadAllText(_file.Path);
        var asked = await _authority.StartOverAsync(request, connection, Token);

        Assert.Equal((false, false), (inUse.Changed, asked.Changed));
        Assert.Contains("in use", inUse.Reason, StringComparison.Ordinal);
        Assert.Contains(IApproverHandler.TakesNoTerminalEdits, asked.Reason, StringComparison.Ordinal);
        Assert.Equal(edited, File.ReadAllText(_file.Path));
    }

    /// <summary>
    /// A field's type is seen when the rules are first read, held in memory without a save, and written under the seal by the next change;
    /// a looser type written after that is decided as the one seen.
    /// </summary>
    [Fact]
    public void A_type_seen_at_the_first_read_is_sealed_by_the_next_change()
    {
        var name = new EntryName("work", "deploy");
        _vault.CreateEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title }, [new FieldWrite("DEPLOY_KEY", "SENTINEL-SEEN-KEY", Protect: true, FieldType.PrivateKey)], []);
        _vault.Save();
        var item = _vault.EntryUuid(name)!;

        Assert.True(_rules.TryRead(out var seen, out _));
        Assert.Equal(FieldType.PrivateKey, seen.ConfirmedFor(item, "DEPLOY_KEY"));
        Assert.False(File.Exists(_file.Path));

        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        Assert.Contains("[[types]]", File.ReadAllText(_file.Path), StringComparison.Ordinal);
        Assert.True(_file.TryRead(out var written, out _));
        Assert.Equal(FieldType.PrivateKey, written.ConfirmedFor(item, "DEPLOY_KEY"));
        Assert.Equal(FieldType.PrivateKey, _vault.TypeOfCustom(name, "DEPLOY_KEY"));
    }

    /// <summary>A text field an earlier build recorded as a File here is read back as a Secret, so a looser type written later is still asked.</summary>
    [Fact]
    public void A_field_recorded_as_a_file_is_read_as_a_Secret()
    {
        const string item = "00112233445566778899aabbccddeeff";
        var key = AgentRules.RecordKey(item, "BUNDLE");
        Assert.True(_rules.TryChange(rules => rules.Seeing(new Dictionary<string, FieldType>(StringComparer.Ordinal) { [key] = FieldType.File }), out var problem), problem);
        Assert.Contains($"{key}=file", File.ReadAllText(_file.Path), StringComparison.Ordinal);

        Assert.True(_rules.TryRead(out var read, out var unread), unread);

        Assert.Null(_rules.Ignored);
        Assert.Equal(FieldType.Secret, read.ConfirmedFor(item, "BUNDLE"));
    }

    /// <summary>Two vaults open in one home each seal and read their own rules, so neither's change resets the other's.</summary>
    [Fact]
    public void Two_vaults_in_one_home_each_keep_their_own_rules()
    {
        var acmePath = Path.Combine(_directory, "acme.kdbx");
        using var acme = ClaimedVault.Create(acmePath, EnvStoreTests.MasterPassword);
        var acmeRules = Sealer(AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, acmePath)), acme);

        Assert.True(_rules.TryChange(rules => rules.Letting(FieldType.Secret), out var problem), problem);
        Assert.True(acmeRules.TryChange(rules => rules.Saying(FieldType.Secret, AccessRule.Block).Connecting(_agent), out problem), problem);
        Assert.True(_rules.TryChange(rules => rules.Letting(FieldType.Note), out problem), problem);

        Assert.True(_rules.TryRead(out var personal, out _));
        Assert.True(acmeRules.TryRead(out var work, out _));
        Assert.Equal((AccessRule.Allow, AccessRule.Allow, false), (personal.Answers(FieldType.Secret), personal.Answers(FieldType.Note), personal.Knows(_agent)));
        Assert.Equal((AccessRule.Block, AccessRule.Ask, true), (work.Answers(FieldType.Secret), work.Answers(FieldType.Note), work.Knows(_agent)));
        Assert.Equal((null, null), (_rules.Ignored, acmeRules.Ignored));
    }

    /// <summary>
    /// The vault whose key sealed the home's earlier shared <c>agents.toml</c> starts anew from what it blocks and nothing it allows, written
    /// once to a file of its own; another vault takes nothing, and the shared file stays as it was.
    /// </summary>
    [Fact]
    public void The_shared_rules_leave_their_blocks_to_the_vault_that_sealed_them_and_to_no_other()
    {
        var shared = AgentRulesFile.Shared(_directory);
        Assert.True(Sealer(shared, _vault).TryChange(rules => rules.Connecting(_agent).Letting(FieldType.Secret).Saying(FieldType.Note, AccessRule.Block).Saying(AccessActions.Commands, AccessRule.Block, agent: "codex"), out var problem), problem);
        var written = File.ReadAllBytes(shared.Path);

        var acmePath = Path.Combine(_directory, "acme.kdbx");
        using var acme = ClaimedVault.Create(acmePath, EnvStoreTests.MasterPassword);
        var acmeFile = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, acmePath));
        var acmeRules = new SealedAgentRules(acmeFile, () => acme, new RulesWrite(), _ => AgentSave.Saved, shared);

        Assert.True(acmeRules.TryRead(out var work, out _));
        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (work.Answers(FieldType.Secret), work.Answers(FieldType.Note)));
        Assert.False(acmeRules.TryRewriteEarlierForm(() => true, () => [], out _, out _));

        SealedAgentRules personalRules = new(_file, () => _vault, new RulesWrite(), Saved, shared);
        Check(isWritten: false);
        Assert.True(personalRules.TryRewriteEarlierForm(() => true, () => [], out _, out problem), problem);
        Check(isWritten: true);
        Assert.False(personalRules.TryRewriteEarlierForm(() => true, () => [], out _, out _));
        Assert.Equal(written, File.ReadAllBytes(shared.Path));

        void Check(bool isWritten)
        {
            Assert.True(personalRules.TryRead(out var held, out _));
            Assert.Null(personalRules.Ignored);
            Assert.Equal((AccessRule.Ask, AccessRule.Block), (held.Answers(FieldType.Secret), held.Answers(FieldType.Note)));
            Assert.Contains(held.Sentences.Access, sentence => sentence is { Actions: AccessActions.Commands, Answer: AccessRule.Block, Who.Name: "codex" });
            Assert.Equal(isWritten, File.Exists(_file.Path));
        }

        AgentSave Saved(Func<Vault, bool> edit)
        {
            edit(_vault);
            _vault.Save();
            return AgentSave.Saved;
        }
    }

    /// <summary>A shared file no open vault's key sealed, unsealed or edited, moves nowhere, and gives no agent anything in any vault.</summary>
    [Fact]
    public async Task Shared_rules_no_vault_sealed_stay_and_give_nothing()
    {
        var shared = AgentRulesFile.Shared(_directory);
        Assert.True(shared.TryWrite(TestRules.Open.Letting(FieldType.Secret), seal: null, out var problem), problem);
        var rules = new SealedAgentRules(_file, () => _vault, new RulesWrite(), _ => AgentSave.Saved, shared);

        Assert.True(rules.TryRead(out var read, out _));

        Assert.Empty(read.Agents);
        Assert.DoesNotContain(read.Sentences.Access, said => said.Answer == AccessRule.Allow);
        Assert.True(File.Exists(shared.Path));
        Assert.False(File.Exists(_file.Path));
        Assert.Equal(AuditMethod.NotConnected, (await RequestAsync()).Method);
    }

    /// <summary>A remembered fill changed in a file keypaste 1.0.0 sealed breaks the seal, so nothing it allows holds and it is left as it is.</summary>
    [Fact]
    public void A_remembered_fill_changed_in_a_sealed_file_is_ignored()
    {
        Assert.True(_rules.TryChange(rules => rules, out var problem), problem);
        WriteSealedAsWritten(Earlier(cursorRun: 0) + _fill);
        File.WriteAllText(_file.Path, File.ReadAllText(_file.Path).Replace(_site, "https://gitlab.com:443", StringComparison.Ordinal));

        Assert.True(_rules.TryRead(out var held, out _));

        Assert.Empty(held.Agents);
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        var edited = File.ReadAllText(_file.Path);
        Assert.False(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out _));
        Assert.Equal(edited, File.ReadAllText(_file.Path));
    }

    /// <summary>
    /// A file keypaste 1.0.2 sealed, without its format version, is upgraded once by the first owner under its seal: its Always allow is
    /// gone and its Always block stays, the reset is counted before and nothing after, and the next owner finds nothing to do.
    /// </summary>
    [Fact]
    public async Task An_owner_upgrades_a_file_keypaste_102_sealed_once_keeping_its_always_block()
    {
        var item = _vault.EntryUuid(new EntryName("work", "github"))!;
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        var earlier = "[[rules]]\npassword = \"allow\"\n\n[[agent]]\nname = \"claude-code\"\nrun = \"on\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{item.ToLowerInvariant()}\"\nfield = \"password\"\nrule = \"allow\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{item.ToLowerInvariant()}\"\nfield = \"notes\"\nrule = \"block\"\n";
        var covered = $"keypaste agents.toml 2\n{_file.HomeId()}\n1\n{earlier}";
        var seal = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(Key(), System.Text.Encoding.UTF8.GetBytes(covered)));
        File.WriteAllText(_file.Path, $"{earlier}\n[[seal]]\nmac = \"{seal}\"\n");
        SealedAgentRulesWriteTests.AsAnEarlierKeypasteCounts(_vault, _file, isFirst: true);

        Assert.Equal((2, true), _rules.PendingReset());
        Assert.True(_rules.TryRead(out var before, out _));
        Assert.Null(_rules.Ignored);
        Assert.Null(_lifetime.RulesWrite.KeptAccessId(_file.VaultKey));
        Assert.Contains(before.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Who.Name: _agent, Place.Field.Name: "notes" });
        Assert.Equal((AuditMethod.Cancelled, 0), ((await RequestAsync()).Method, _channel.Asked));
        Assert.Single(_channel.ToolQuestions);
        _clock.Advance(TimeSpan.FromMinutes(2));

        StartOwner();
        var rewritten = File.ReadAllText(_file.Path);
        StartOwner();

        Assert.Contains("format = 3", rewritten, StringComparison.Ordinal);
        Assert.True(SealedAgentRulesWriteTests.HoldsKeptSeal(_vault));
        Assert.Equal(rewritten, File.ReadAllText(_file.Path));
        Assert.Equal((0, false), _rules.PendingReset());
        Assert.True(_rules.TryRead(out var after, out _));
        Assert.Equal(before, TestRules.WithoutConnections(after));
        Assert.Equal(Assert.Single(after.Sentences.Vaults).Id, _lifetime.RulesWrite.KeptAccessId(_file.VaultKey));
        Assert.Null(_rules.Ignored);
    }

    /// <summary>
    /// A file keypaste 1.0.0 sealed, each agent's run a number, with or without the logins it remembered, keeps its seal: what it blocks
    /// holds and what it allows is asked about. The first owner writes it once in this keypaste's form, sealed, and says so on one line; the
    /// next owner finds nothing to do.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_sealed_by_100_keeps_its_seal_and_moves_once_giving_no_agent_more(bool hasFills)
    {
        Assert.True(_rules.TryChange(rules => rules, out var problem), problem);
        WriteSealedAsWritten(Earlier(cursorRun: 0) + (hasFills ? _fill : string.Empty));

        Assert.True(_rules.TryRead(out var before, out _));
        Assert.Null(_rules.Ignored);
        Assert.Equal([_agent, "cursor"], before.Agents.Select(agent => agent.Name));
        Assert.DoesNotContain(before.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);

        StartOwner();
        var moved = File.ReadAllText(_file.Path);
        StartOwner();

        Assert.Equal(moved, File.ReadAllText(_file.Path));
        Assert.DoesNotContain("run = ", moved, StringComparison.Ordinal);
        Assert.DoesNotContain("password = ", moved, StringComparison.Ordinal);
        Assert.DoesNotContain("[[fill]]", moved, StringComparison.Ordinal);
        Assert.True(_rules.TryRead(out var after, out _));
        Assert.Null(_rules.Ignored);
        Assert.Equal(before, TestRules.WithoutConnections(after));
        Assert.Contains(after.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Who.Name: "cursor", Place.Fields: FieldGroup.Passwords });
        var line = Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Equal(SessionServer.RewroteEarlierFormReason, line.GetProperty("reason").GetString());
        _channel.Theirs = ToolAnswer.Yes;
        var reply = await RequestAsync();
        Assert.Equal(NothingGiven.Method, reply.Method);
    }

    /// <summary>A file keypaste 1.0.0 sealed whose run was turned on by hand breaks the seal, so the defaults hold and the file is left as it is.</summary>
    [Fact]
    public void A_run_turned_on_by_hand_in_a_file_sealed_by_100_is_ignored_and_left()
    {
        Assert.True(_rules.TryChange(rules => rules, out var problem), problem);
        WriteSealedAsWritten(Earlier(cursorRun: 0));
        File.WriteAllText(_file.Path, File.ReadAllText(_file.Path).Replace("name = \"cursor\"\nrun = 0", "name = \"cursor\"\nrun = 1", StringComparison.Ordinal));
        var edited = File.ReadAllText(_file.Path);

        StartOwner();

        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        Assert.Empty(held.Agents);
        Assert.Equal(edited, File.ReadAllText(_file.Path));
    }

    /// <summary>A file as keypaste 1.0.0 wrote it: passwords allowed for every agent, <see cref="_agent"/>'s run on, and cursor's as given with passwords blocked.</summary>
    private static string Earlier(int cursorRun) =>
        "[[rules]]\nusername = \"shown\"\npassword = \"allow\"\ncustom = \"ask\"\nvariable = \"ask\"\ncard = \"ask\"\nidentity = \"ask\"\ntotp = \"ask\"\nnotes = \"ask\"\nattachment = \"ask\"\n"
        + $"\n[[agent]]\nname = \"{_agent}\"\nrun = 1  # 1 lets it ask to run commands, each run asked\n"
        + $"\n[[agent]]\nname = \"cursor\"\nrun = {cursorRun}  # 1 lets it ask to run commands, each run asked\npassword = \"block\"\n";

    /// <summary>Writes rules text as an earlier keypaste wrote and sealed it, at this home's first count.</summary>
    private void WriteSealedAsWritten(string covered, bool isFirst = true)
    {
        var sealedText = $"keypaste agents.toml 2\n{_file.HomeId()}\n1\n{covered}";
        var seal = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(Key(), System.Text.Encoding.UTF8.GetBytes(sealedText)));
        File.WriteAllText(_file.Path, $"# written by keypaste 1.0.0\n{covered}\n[[seal]]\nmac = \"{seal}\"\n");
        SealedAgentRulesWriteTests.AsAnEarlierKeypasteCounts(_vault, _file, isFirst);
    }

    /// <summary>The agents that used a vault with no rules of its own are connected once, each seeing no more than its setup line showed; a file that is there is left alone.</summary>
    [Fact]
    public void Agents_that_used_the_vault_before_are_connected_once_within_their_lines()
    {
        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [new EarlierAgent("gemini", ["other/**"]), new EarlierAgent("codex", [])], out _, out var problem), problem);

        Assert.True(_rules.TryRead(out var rules, out _));
        Assert.Null(_rules.Ignored);
        Assert.Equal(["codex", "gemini"], rules.Agents.Select(agent => agent.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["other/**"], rules.Sentences.Seen.Where(seen => seen is { Who.Name: "gemini", Sight: Sight.Shown }).Select(seen => seen.Place.Pattern));
        Assert.DoesNotContain(rules.Sentences.Seen, seen => seen.Who.Name == "codex");

        Assert.False(_rules.TryRewriteEarlierForm(() => true, () => [new EarlierAgent("cursor", ["**"])], out _, out _));
        Assert.True(_rules.TryRead(out var after, out _));
        Assert.Equal(rules, after);
    }

    /// <summary>Only an agent this vault gave something, by a line from before lines named who acted, counts as one that used it, with the patterns it had last.</summary>
    [Fact]
    public void An_agent_is_carried_over_only_from_what_an_earlier_keypaste_gave_it_in_this_vault()
    {
        static AuditEntry Line(int number, string label, string vault = "here", string decision = "granted", bool namesActor = false, params string[] patterns) => new()
        {
            Line = number,
            Label = label,
            Client = label,
            Tool = AuditTools.Credential,
            Vault = vault,
            Decision = decision,
            NamesActor = namesActor,
            Exposure = patterns,
        };

        var used = EarlierAgents.In(
            [
                Line(1, "gemini", patterns: "**"),
                Line(2, "gemini", patterns: "work/**"),
                Line(3, "elsewhere", vault: "there", patterns: "**"),
                Line(4, "refused", decision: "denied", patterns: "**"),
                Line(5, "refused-since", decision: "granted", namesActor: true, patterns: "**"),
                Line(6, "not a name\n", patterns: "**"),
            ],
            "here");

        var agent = Assert.Single(used);
        Assert.Equal("gemini", agent.Name);
        Assert.Equal(["work/**"], agent.Patterns);
    }

    /// <summary>A sealed file of this form is left as it is when an owner starts, and no line says otherwise.</summary>
    [Fact]
    public void An_owner_leaves_a_file_of_this_form_as_it_is()
    {
        Assert.True(_rules.TryChange(rules => rules.Connecting(_agent), out var problem), problem);
        var before = File.ReadAllText(_file.Path);

        StartOwner();

        Assert.Equal(before, File.ReadAllText(_file.Path));
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Null(_rules.Ignored);
    }

    /// <summary>When the person picks between items of one name, only this vault's releases tell when each was last used.</summary>
    [Fact]
    public async Task A_pick_shows_last_use_before_a_move_and_ignores_a_copy_at_this_path()
    {
        var first = _vault.EntryUuid(new EntryName("work", "github"))!;
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Username = "second", Password = "other" });
        var second = _vault.ReadEntries().Single(entry => entry.Username == "second").Uuid!;
        Assert.True(_rules.TryChange(rules => TestRules.Connected(rules).SayingIn(_vault, AccessActions.Read, AccessRule.Ask, AccessPlace.Everywhere, _agent), out var problem), problem);
        var read = new AuditRecord
        {
            Tool = AuditTools.Credential,
            Client = AuditClient.Of(AuditActor.Agent, "tool", null, _agent),
            Args = AuditArgs.ForCredentialRequest("work/github", "password", "test") with { Item = first },
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Prompt,
            Reason = "approved",
            Vault = "fedcba9876543210",
            VaultId = _lifetime.RulesWrite.KeptAccessId(_file.VaultKey),
        };
        var copy = read with { Vault = _file.VaultKey, VaultId = AccessStatement.NewId(), Args = read.Args with { Item = second } };
        Assert.True(_log.Log.TryAppendAll([read, copy], out problem), problem);
        _channel.Pick = ask => ask.Keys.Single(key => key.Item == first);
        using var server = SessionServer.Build(Options() with { AuditPath = _log.Path });
        var attached = await server.Authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("tool", "1", _agent) }, "picker", Token);
        Assert.True(attached.Attached, attached.Reason);

        await server.Authority.RequestAsync(Request(), "picker", Token);

        var ask = Assert.Single(_channel.Questions).Ask;
        Assert.Equal(AskedFor.PickToRead, ask.For);
        Assert.NotNull(ask.Keys.Single(key => key.Item == first).LastUsed);
        Assert.Null(ask.Keys.Single(key => key.Item == second).LastUsed);
    }

    /// <summary>Starts and stops an owner of this vault over these rules, as an unlock does.</summary>
    private void StartOwner()
    {
        using var server = SessionServer.Build(Options());
    }

    private SessionServerOptions Options() => new()
    {
        Vault = VaultIdentity.Of(_directory, VaultPath),
        Lifetime = _lifetime,
        CurrentLifetime = () => _lifetime,
        UnlockedFor = asked => asked.IsLive ? _vault : null,
        Channel = _channel,
        Rules = _rules,
        Audit = () => _log.Log,
    };

    private byte[] Key() => Convert.FromBase64String(_vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.KeyField).Single(record => record.Title == SealedAgentRules.KeyTitle).Value!);

    private static AgentRulesFile RulesIn(string home) => AgentRulesFile.For(home, VaultIdentity.Of(home, Path.Combine(home, "vault.kdbx")));

    private static SealedAgentRules Sealer(AgentRulesFile file, Vault vault, RulesWrite? writing = null) => new(file, () => vault, writing ?? new RulesWrite(), edit =>
    {
        edit(vault);
        vault.Save();
        return AgentSave.Saved;
    });

    private async ValueTask<RulesChangeReply> StartOverAsync()
    {
        var handler = new ApproverHandler(new VaultCredentialSource(() => _vault, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules);
        var editor = new SessionEditor(_gate, _ => _vault, (_, _) => throw new InvalidOperationException(), _clock, null, null);
        var authority = new SessionAuthority(VaultIdentity.Of(_directory, VaultPath), () => _lifetime, handler, () => _log.Log, clock: _clock, editor: editor);
        var attached = await authority.AttachAsync(new AttachRequest(VaultPath), "terminal", Token);
        Assert.True(attached.Attached, attached.Reason);
        return await authority.StartOverAsync(new StartOverRequest(VaultPath, "session-one"), "terminal", Token);
    }

    private async ValueTask<string> AttachAsync(string agent = _agent)
    {
        // The tool itself, as its maker signed it, so that only the rules decide.
        PipeCaller.Current = new AuditCaller(900, "/usr/local/bin/keypaste", null, null) { Asker = new AuditCaller(4001, "/opt/tool", CallerSignature.Valid, "Q6L2SF6YDW") };
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        return connection;
    }

    private string Connected(Vault? vault = null) => (vault ?? _vault).ReadRecords(ReservedGroups.Keys, SealedAgentRules.ConnectedField).Single(record => record.Title == SealedAgentRules.CountTitle(_file.HomeId()!)).Value ?? string.Empty;

    private void Record(string text) => _vault.WriteRecord(new EntryName(ReservedGroups.Keys, SealedAgentRules.CountTitle(_file.HomeId()!)), AcafIds.Agent, SealedAgentRules.ConnectedField, text);

    // Connected, and nothing said for it: what it may do and see is what every vault starts with.
    private static void AsksAsNewlyConnected(SealedAgentRules rules, string agent)
    {
        Assert.True(rules.TryRead(out var held, out _));
        Assert.Equal([agent], held.Agents.Select(known => known.Name));
        Assert.All(held.Sentences.Access, said => Assert.True(said.IsDefault && said.Answer != AccessRule.Allow));
        Assert.Equal(AccessSentences.Defaults.Seen, held.Sentences.Seen);
    }

    private async ValueTask<CredentialReply> RequestAsync(string agent = _agent) => await _authority.RequestAsync(Request() with { ClientLabel = agent }, await AttachAsync(agent), Token);

    private CredentialRequest Request() => new()
    {
        Entry = "work/github",
        Field = "password",
        Reason = "push the release",
        Exposure = ["**"],
        ClientName = "Claude Code",
        ClientLabel = _agent,
        Vault = VaultPath,
        Session = "session-one",
    };
}
