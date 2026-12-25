using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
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
        _rules = Sealer(_file, _vault);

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
        var rules = new SealedAgentRules(_file, () => _vault, _ => new AgentSave(AgentSaveOutcome.Refused, "the vault was locked"), notKept: () => told++);
        Assert.True(rules.TryRead(out _, out _));
        _ = _vault.Types.Effective("0b1c", "token", FieldType.Secret);
        Assert.True(SealedAgentRules.HoldsSeenTypes(_vault));

        Assert.False(rules.TryRecordSeen(out _));
        Assert.Equal(0, told);

        Assert.False(rules.TryChange(held => held.WithRun(_agent, run: false), out _));
        Assert.Equal(1, told);
    }

    /// <summary>A block kept for a field holds under the name the field is given, at once and in the file after the lock, and an allow doesn't follow.</summary>
    [Fact]
    public void A_block_follows_its_fields_rename_and_an_allow_does_not()
    {
        var item = new EntryName("work", "github");
        _vault.SetFields(item, [new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text), new FieldWrite("Code", "x1", Protect: true, Type: FieldType.Secret)]);
        var id = _vault.EntryUuid(item)!;
        Assert.True(_rules.TryChange(
            rules => rules.Remembering(new RememberedAnswer(_agent, id, "Region", AccessRule.Block), confirmed: true)
                .Remembering(new RememberedAnswer(_agent, id, "Zone", AccessRule.Allow), confirmed: true)
                .Remembering(new RememberedAnswer(_agent, id, "Code", AccessRule.Allow), confirmed: true),
            out var problem), problem);

        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Region", "Area"), new FieldEdit("Code", "Word")] });
        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Area", "Zone")] });

        Assert.True(_rules.TryRead(out var now, out problem), problem);
        AssertBlocked(now);
        Assert.True(SealedAgentRules.HoldsSeenTypes(_vault));
        Assert.True(_rules.TryRecordSeen(out problem), problem);
        Assert.False(SealedAgentRules.HoldsSeenTypes(_vault));
        Assert.True(_file.TryReadFile(out var written, out problem), problem);
        AssertBlocked(written.Rules);

        void AssertBlocked(AgentRules rules)
        {
            Assert.All(["Region", "Area", "Zone"], field => Assert.Equal(AccessRule.Block, rules.Decide(_agent, id, field, FieldType.Text, []).Rule));
            Assert.Equal(AccessRule.Ask, rules.Decide(_agent, id, "Word", FieldType.Secret, []).Rule);
        }
    }

    /// <summary>A rename no block has to follow leaves nothing for the lock to write.</summary>
    [Fact]
    public void A_rename_no_block_follows_writes_nothing()
    {
        var item = new EntryName("work", "github");
        _vault.SetFields(item, [new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text)]);
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var before = File.ReadAllText(_file.Path);

        _vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit("Region", "Zone")] });

        Assert.True(_rules.TryRecordSeen(out problem), problem);
        Assert.False(SealedAgentRules.HoldsSeenTypes(_vault));
        Assert.Equal(before, File.ReadAllText(_file.Path));
    }

    /// <summary>
    /// An Allow written into the file by hand, with or without the old seal, is ignored with the agents that file lists, so none it names has
    /// anything of the vault, and the file is left as it is.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hand_edited_Allow_is_ignored_and_gives_nothing(bool keepsTheSeal)
    {
        Assert.True(_rules.TryChange(TestRules.Connected, out var problem), problem);
        Assert.True(_file.TryReadFile(out var sealedRead, out problem), problem);
        Assert.True(_file.TryWrite(sealedRead.Rules.Letting(FieldType.Secret), keepsTheSeal ? sealedRead.Seal : null, out problem), problem);
        var edited = File.ReadAllText(_file.Path);

        var reply = await RequestAsync();

        Assert.Equal((AuditDecision.Denied, AuditMethod.NotConnected, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Empty(held.Agents);
        Assert.DoesNotContain(held.Sentences.Access, said => said.Answer == AccessRule.Allow);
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
        var handler = new ApproverHandler(new VaultCredentialSource(() => older, _clock), new VaultEntryNameLister(() => older), _gate, rules);
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var first = await handler.RequestAsync(Request(), "conn-1", Token);
        var second = await handler.RequestAsync(Request(), "conn-1", Token);
        var never = await handler.RequestAsync(Request() with { Field = "notes" }, "conn-1", Token);

        Assert.Equal((_password, _password), (first.Value, second.Value));
        Assert.Equal((AuditMethod.Prompt, AuditMethod.Prompt, AuditMethod.Blocked), (first.Method, second.Method, never.Method));
        Assert.Equal(2, _channel.Asked);
        Assert.Contains("could not keep Always allow: keypaste isn", first.Reason, StringComparison.Ordinal);
        Assert.NotNull(rules.Ignored);
        Assert.Equal(written, File.ReadAllText(_file.Path));
    }

    /// <summary>With no record in the vault, a new Always allow lasts until the vault locks.</summary>
    [Fact]
    public void Always_allow_lasts_until_the_vault_locks_when_the_vault_holds_no_record()
    {
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);

        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(AlwaysAllowLasts.UntilLocked, held.AlwaysAllowLasts);
    }

    /// <summary>
    /// How long a new Always allow lasts is a record of this home's in the vault, never in the file: rewriting the file, sealed or not, as
    /// any program can, leaves it as the owner set it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Until_removed_is_kept_in_the_vault_and_no_write_to_the_file_changes_it(bool keepsTheSeal)
    {
        Assert.True(_rules.TryChange(rules => rules with { AlwaysAllowLasts = AlwaysAllowLasts.UntilRemoved }, out var problem), problem);
        Assert.True(_file.TryReadFile(out var sealedRead, out problem), problem);
        Assert.True(_file.TryWrite(sealedRead.Rules with { AlwaysAllowLasts = AlwaysAllowLasts.UntilLocked }, keepsTheSeal ? sealedRead.Seal : null, out problem), problem);

        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(AlwaysAllowLasts.UntilRemoved, held.AlwaysAllowLasts);
        Assert.DoesNotContain("until-removed", File.ReadAllText(_file.Path), StringComparison.Ordinal);
        Assert.Contains(_vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.LastsField), record => record.Value == SealedAgentRules.UntilRemovedWord);
    }

    /// <summary>
    /// keypaste 1.0.0, used again in this home, seals its own file and counts it in its own record. This one goes by neither once it has a
    /// file of its own, and the setting's record, which 1.0.0 never writes, still holds.
    /// </summary>
    [Fact]
    public void A_change_keypaste_1_0_0_makes_afterwards_is_not_followed_and_leaves_how_long_an_allow_lasts()
    {
        Assert.True(_rules.TryChange(rules => rules with { AlwaysAllowLasts = AlwaysAllowLasts.UntilRemoved }, out var problem), problem);
        var counted = _vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.CountField).Single(record => record.Title == SealedAgentRules.CountTitle(_file.HomeId()!)).Value;
        WriteSealedAsWritten(Earlier(cursorRun: 0), isFirst: false);

        Assert.True(_rules.TryRead(out var held, out _));

        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        Assert.False(held.Runs(_agent));
        Assert.Equal(AlwaysAllowLasts.UntilRemoved, held.AlwaysAllowLasts);
        Assert.Contains(held.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Who.Name: "cursor", Place.Fields: FieldGroup.Passwords });
        Assert.Equal(counted, _vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.CountField).Single(record => record.Title == SealedAgentRules.CountTitle(_file.HomeId()!)).Value);
    }

    /// <summary>An Always allow confirmed on a prompt is sealed like any change, so the next request is released unasked.</summary>
    [Fact]
    public async Task An_always_answered_on_a_prompt_is_sealed_and_holds()
    {
        Assert.True(_rules.TryChange(rules => TestRules.Connected(rules) with { AlwaysAllowLasts = AlwaysAllowLasts.UntilRemoved }, out var problem), problem);
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var first = await RequestAsync();
        var second = await RequestAsync();

        Assert.Equal((AuditMethod.Prompt, AuditMethod.Allowed), (first.Method, second.Method));
        Assert.Equal(1, _channel.Asked);
        Assert.Null(_rules.Ignored);
    }

    /// <summary>A file this owner sealed, put back after a later sealed change, is ignored: the seal covers the vault's count of changes.</summary>
    [Fact]
    public async Task An_older_sealed_file_put_back_is_ignored_and_gives_nothing()
    {
        Assert.True(_rules.TryChange(rules => TestRules.Connected(rules).Letting(FieldType.Secret), out var problem), problem);
        var older = File.ReadAllText(_file.Path);
        Assert.True(_rules.TryChange(rules => rules.Saying(FieldType.Secret, AccessRule.Ask), out problem), problem);
        File.WriteAllText(_file.Path, older);

        var reply = await RequestAsync();

        Assert.Equal((AuditDecision.Denied, AuditMethod.NotConnected, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
    }

    /// <summary>Two homes sharing one vault each keep their own rules across the other's sealed changes.</summary>
    [Fact]
    public void Two_homes_sharing_a_vault_each_keep_their_rules_across_the_others_change()
    {
        var other = Sealer(RulesIn(Path.Combine(_directory, "other-home")), _vault);
        Assert.True(_rules.TryChange(rules => rules.Allowing(FieldType.Secret), out var problem), problem);
        Assert.True(other.TryChange(rules => rules.Allowing(FieldType.Note), out problem), problem);
        Assert.True(other.TryChange(rules => rules.Ruling(FieldType.Note, AccessRule.Block), out problem), problem);

        Assert.True(_rules.TryRead(out var here, out _));
        Assert.True(other.TryRead(out var there, out _));
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (here.ForTarget(new RuledType(FieldType.Secret)).Rule, here.ForTarget(new RuledType(FieldType.Note)).Rule));
        Assert.Equal((AccessRule.Ask, AccessRule.Block), (there.ForTarget(new RuledType(FieldType.Secret)).Rule, there.ForTarget(new RuledType(FieldType.Note)).Rule));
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
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var otherFile = RulesIn(Path.Combine(_directory, "other-home"));
        using var theirs = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        Assert.True(Sealer(otherFile, theirs).TryChange(rules => rules.Allowing(FieldType.Note), out problem), problem);

        Vault? merged = null;
        var mine = new SealedAgentRules(_file, () => _vault, edit =>
        {
            edit(_vault);
            var save = _vault.MergeAnotherSave();
            merged = save.Copy;
            return save.Outcome == VaultMergeSaveOutcome.Saved ? AgentSave.Saved : new AgentSave(AgentSaveOutcome.Failed, save.Reason);
        });
        Assert.True(mine.TryChange(rules => rules.Allowing(FieldType.Secret), out problem), problem);

        using (merged)
        {
            Assert.NotNull(merged);
            var here = new SealedAgentRules(_file, () => merged, _ => AgentSave.Saved);
            var there = new SealedAgentRules(otherFile, () => merged, _ => AgentSave.Saved);
            Assert.True(here.TryRead(out var heldHere, out _));
            Assert.True(there.TryRead(out var heldThere, out _));
            Assert.Equal((null, null), (here.Ignored, there.Ignored));
            Assert.Equal(AccessRule.Allow, heldHere.ForTarget(new RuledType(FieldType.Secret)).Rule);
            Assert.Equal(AccessRule.Allow, heldThere.ForTarget(new RuledType(FieldType.Note)).Rule);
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
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var key = Keys().Single();
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: false), out problem), problem);

        Assert.Equal(key, Keys().Single());

        IEnumerable<string?> Keys() => _vault.ReadRecords(ReservedGroups.Keys, "key").Where(record => record.Value is { Length: > 0 }).Select(record => record.Value);
    }

    [Fact]
    public async Task A_lock_releases_nothing_and_changes_nothing()
    {
        Assert.True(_rules.TryChange(rules => rules.Allowing(FieldType.Secret), out var problem), problem);
        var connection = await AttachAsync();
        _lifetime.End();

        var reply = await _authority.RequestAsync(Request(), connection, Token);
        var change = _authority.ChangeRules(_agent, rules => rules.WithRun(_agent, run: true), "keypaste app", out _);

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Null(reply.Value);
        Assert.False(change.Changed);
        Assert.DoesNotContain(_password, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A change over the pipe is made and sealed by the owner and recorded; it holds on the next request.</summary>
    [Fact]
    public async Task A_change_from_keypaste_agents_is_sealed_by_the_owner_and_recorded()
    {
        var connection = await AttachAsync();

        var reply = await _authority.ChangeRulesAsync(new RulesChangeRequest(_agent, RulesChangeKind.Set) { Vault = VaultPath, Session = "session-one", Target = "note=block" }, connection, Token);

        Assert.True(reply.Changed, reply.Reason);
        Assert.True(reply.Recorded);
        Assert.True(_rules.TryRead(out var rules, out _));
        Assert.Equal(AccessRule.Block, rules.RuleFor(new RuledType(FieldType.Note), _agent));
        Assert.Contains("\"method\":\"rules-changed\"", _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>Rules that are ignored start over only once the person here agrees, so an owner with nobody to ask leaves them, and rules in use are not asked about.</summary>
    [Fact]
    public async Task Starting_over_from_keypaste_agents_is_never_made_unasked()
    {
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var connection = await AttachAsync();
        var request = new RulesChangeRequest(string.Empty, RulesChangeKind.StartOver) { Vault = VaultPath, Session = "session-one" };

        var inUse = await _authority.ChangeRulesAsync(request, connection, Token);
        Assert.True(_file.TryWrite(AgentRules.Defaults.Allowing(FieldType.Secret), seal: null, out problem), problem);
        var edited = File.ReadAllText(_file.Path);
        var asked = await _authority.ChangeRulesAsync(request, connection, Token);

        Assert.Equal((false, false), (inUse.Changed, asked.Changed));
        Assert.Contains("in use", inUse.Reason, StringComparison.Ordinal);
        Assert.Contains(IApproverHandler.TakesNoTerminalEdits, asked.Reason, StringComparison.Ordinal);
        Assert.Equal(edited, File.ReadAllText(_file.Path));
    }

    /// <summary>A set and a forget over the pipe are made and sealed by the owner when they give less, and refused when they would give more.</summary>
    [Fact]
    public async Task A_set_or_a_forget_from_keypaste_agents_gives_less_or_is_refused()
    {
        var item = _vault.EntryUuid(new EntryName("work", "github"))!;
        var allow = new RememberedAnswer(_agent, item, "password", AccessRule.Allow);
        Assert.True(_rules.TryChange(rules => rules.Allowing(FieldType.Note).Remembering(allow, confirmed: true), out var problem), problem);
        var connection = await AttachAsync();

        async Task<RulesChangeReply> Change(RulesChangeKind kind, string target) =>
            await _authority.ChangeRulesAsync(new RulesChangeRequest(_agent, kind) { Vault = VaultPath, Session = "session-one", Target = target }, connection, Token);

        var blocked = await Change(RulesChangeKind.Set, "note=block");
        var widened = await Change(RulesChangeKind.Set, "note=every");
        var forgot = await Change(RulesChangeKind.Forget, AgentRules.KeyOf(allow));

        Assert.True(blocked.Changed, blocked.Reason);
        Assert.False(widened.Changed);
        Assert.Contains("only the app sets", widened.Reason, StringComparison.Ordinal);
        Assert.True(forgot.Changed, forgot.Reason);
        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(AccessRule.Block, held.RuleFor(new RuledType(FieldType.Note), _agent));
        Assert.Empty(held.Answers);
        Assert.Null(_rules.Ignored);
    }

    /// <summary>
    /// A removal over the pipe that would loosen what the agent gets, its own Block under Every agent's Allow, waits for the person;
    /// an owner with nobody to ask refuses it and changes nothing, while one that loosens nothing is made at once.
    /// </summary>
    [Fact]
    public async Task A_remove_from_keypaste_agents_that_loosens_is_never_made_unasked()
    {
        Assert.True(_rules.TryChange(
            rules => rules.Allowing(FieldType.Note).Ruling(FieldType.Note, AccessRule.Block, _agent).WithRun("cursor", run: true),
            out var problem), problem);
        var connection = await AttachAsync();

        async Task<RulesChangeReply> Remove(string agent) =>
            await _authority.ChangeRulesAsync(new RulesChangeRequest(agent, RulesChangeKind.Remove) { Vault = VaultPath, Session = "session-one" }, connection, Token);

        var loosening = await Remove(_agent);
        var plain = await Remove("cursor");

        Assert.False(loosening.Changed);
        Assert.Contains(IApproverHandler.TakesNoTerminalEdits, loosening.Reason, StringComparison.Ordinal);
        Assert.True(plain.Changed, plain.Reason);
        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(AccessRule.Block, held.RuleFor(new RuledType(FieldType.Note), _agent));
        Assert.DoesNotContain(held.Agents, agent => agent.Name == "cursor");
    }

    /// <summary>
    /// A set or a run turned on over the pipe that would loosen what the agent gets, its Block made Ask or its run on, is never made
    /// by an owner with nobody to ask; one that narrows is made at once.
    /// </summary>
    [Fact]
    public async Task A_set_from_keypaste_agents_that_loosens_is_never_made_unasked()
    {
        Assert.True(_rules.TryChange(rules => rules.Ruling(FieldType.Note, AccessRule.Block, _agent), out var problem), problem);
        var connection = await AttachAsync();

        async Task<RulesChangeReply> Change(RulesChangeKind kind, string target) =>
            await _authority.ChangeRulesAsync(new RulesChangeRequest(_agent, kind) { Vault = VaultPath, Session = "session-one", Target = target }, connection, Token);

        var asked = await Change(RulesChangeKind.Set, "note=ask");
        var run = await Change(RulesChangeKind.RunOn, string.Empty);
        var narrowed = await Change(RulesChangeKind.Set, "otp=block");

        Assert.False(asked.Changed);
        Assert.Contains(IApproverHandler.TakesNoTerminalEdits, asked.Reason, StringComparison.Ordinal);
        Assert.False(run.Changed);
        Assert.True(narrowed.Changed, narrowed.Reason);
        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(AccessRule.Block, held.RuleFor(new RuledType(FieldType.Note), _agent));
        Assert.False(held.Runs(_agent));
    }

    /// <summary>What a change from a terminal loosens: a run turned on, a rule made less strict than the one deciding it; a narrowing, a neutral change or one the rules refuse loosens nothing.</summary>
    [Fact]
    public void A_change_names_what_it_loosens_and_nothing_else()
    {
        var rules = (AgentRules.Defaults with { EveryAgentRuns = true })
            .Allowing(FieldType.Note)
            .Ruling(FieldType.OneTimeCode, AccessRule.Block)
            .Ruling(FieldType.Secret, AccessRule.Block, _agent)
            .WithRun("cursor", run: false);

        Assert.Equal(["secrets: Block becomes Ask for claude-code"], rules.LoosenedBy(RulesChangeKind.Set, _agent, "secret=ask"));
        Assert.Equal(["secrets: Block becomes Ask for claude-code"], rules.LoosenedBy(RulesChangeKind.Set, _agent, "secret=every"));
        Assert.Equal(["one-time codes: Block becomes Ask for claude-code"], rules.LoosenedBy(RulesChangeKind.Set, _agent, "otp=ask"));
        Assert.Equal(["run commands: its own off becomes on, each run still asked"], rules.LoosenedBy(RulesChangeKind.RunOn, "cursor", string.Empty));
        Assert.Single(rules.LoosenedBy(RulesChangeKind.RunOn, _agent, string.Empty));
        Assert.Empty(rules.LoosenedBy(RulesChangeKind.Set, _agent, "secret=block"));
        Assert.Empty(rules.LoosenedBy(RulesChangeKind.Set, _agent, "note=ask"));
        Assert.Empty(rules.LoosenedBy(RulesChangeKind.Set, "cursor", "note=every"));
        Assert.Empty(rules.LoosenedBy(RulesChangeKind.EveryRunOn, string.Empty, string.Empty));
        Assert.Empty(rules.LoosenedBy(RulesChangeKind.RunOff, _agent, string.Empty));
        Assert.Empty(rules.LoosenedBy(RulesChangeKind.Forget, _agent, "0123456789ab"));
    }

    /// <summary>What removing an agent loosens: its own rules stricter than Every agent's, its Always blocks and its run off under Every agent's on.</summary>
    [Fact]
    public void Removing_an_agent_names_each_thing_it_loosens_and_nothing_else()
    {
        var item = _vault.EntryUuid(new EntryName("work", "github"))!;
        var rules = (AgentRules.Defaults with { EveryAgentRuns = true })
            .Allowing(FieldType.Note)
            .Ruling(FieldType.Note, AccessRule.Ask, _agent)
            .Ruling(FieldType.OneTimeCode, AccessRule.Ask, _agent)
            .Ruling(FieldType.Secret, AccessRule.Block, _agent)
            .WithRun(_agent, run: false)
            .Remembering(new RememberedAnswer(_agent, item, "password", AccessRule.Block), confirmed: true)
            .WithRun("cursor", run: true);

        Assert.Equal(
            [
                "secrets: its own Block becomes Ask",
                "notes: its own Ask becomes Allow",
                $"its Always block on password of item {item.ToLowerInvariant()} is forgotten",
                "run commands: its own off becomes Every agent's on, each run still asked",
            ],
            rules.LoosenedWithout(_agent));
        Assert.Empty(rules.LoosenedWithout("cursor"));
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

        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        Assert.Contains("[[types]]", File.ReadAllText(_file.Path), StringComparison.Ordinal);
        Assert.True(_file.TryRead(out var written, out _));
        Assert.Equal(FieldType.PrivateKey, written.ConfirmedFor(item, "DEPLOY_KEY"));
        Assert.Equal(AccessRule.Block, written.Decide(_agent, item, "DEPLOY_KEY", FieldType.Text, []).Rule);
        Assert.Equal(FieldType.PrivateKey, _vault.TypeOfCustom(name, "DEPLOY_KEY"));
    }

    /// <summary>An Always allow for the current code is saved under the word <c>totp</c>, which stays the code's own, so one saved earlier goes on working; a text field of that name is decided by its record.</summary>
    [Fact]
    public void An_answer_saved_for_the_code_under_its_word_goes_on_deciding_it_alone()
    {
        const string item = "00112233445566778899aabbccddeeff";
        Assert.True(
            _rules.TryChange(
                rules => rules
                    .Remembering(new RememberedAnswer(_agent, item, "totp", AccessRule.Allow), confirmed: true)
                    .Confirming(new ConfirmedType(item, "totp", FieldType.PrivateKey)),
                out var problem),
            problem);
        Assert.Contains($"item = \"{item}\"\nfield = \"totp\"\nrule = \"allow\"", File.ReadAllText(_file.Path), StringComparison.Ordinal);

        Assert.True(_rules.TryRead(out var read, out problem), problem);

        var code = read.Decide(_agent, item, "totp", FieldType.OneTimeCode, []);
        Assert.Equal((AccessRule.Allow, RuleLevel.Item, ReleaseForm.CurrentCode), (code.Rule, code.Level, code.Release));
        Assert.Equal(AccessRule.Block, read.DecideHeld(_agent, item, "totp", FieldType.Text, []).Rule);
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
        var decided = read.Decide(_agent, item, "BUNDLE", FieldType.Text, []);
        Assert.Equal((AccessRule.Ask, FieldType.Secret), (decided.Rule, decided.Target.Type));
    }

    /// <summary>Two vaults open in one home each seal and read their own rules, so neither's change resets the other's.</summary>
    [Fact]
    public void Two_vaults_in_one_home_each_keep_their_own_rules()
    {
        var acmePath = Path.Combine(_directory, "acme.kdbx");
        using var acme = ClaimedVault.Create(acmePath, EnvStoreTests.MasterPassword);
        var acmeRules = Sealer(AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, acmePath)), acme);

        Assert.True(_rules.TryChange(rules => rules.Allowing(FieldType.Secret), out var problem), problem);
        Assert.True(acmeRules.TryChange(rules => rules.Ruling(FieldType.Secret, AccessRule.Block).WithRun(_agent, run: true), out problem), problem);
        Assert.True(_rules.TryChange(rules => rules.Allowing(FieldType.Note), out problem), problem);

        Assert.True(_rules.TryRead(out var personal, out _));
        Assert.True(acmeRules.TryRead(out var work, out _));
        Assert.Equal((AccessRule.Allow, AccessRule.Allow, false), (personal.ForTarget(new RuledType(FieldType.Secret)).Rule, personal.ForTarget(new RuledType(FieldType.Note)).Rule, personal.Runs(_agent)));
        Assert.Equal((AccessRule.Block, AccessRule.Ask, true), (work.ForTarget(new RuledType(FieldType.Secret)).Rule, work.ForTarget(new RuledType(FieldType.Note)).Rule, work.Runs(_agent)));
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
        Assert.True(Sealer(shared, _vault).TryChange(rules => rules.Allowing(FieldType.Secret).Ruling(FieldType.Note, AccessRule.Block).WithRun(_agent, run: true).WithRun("codex", run: false), out var problem), problem);
        var written = File.ReadAllBytes(shared.Path);

        var acmePath = Path.Combine(_directory, "acme.kdbx");
        using var acme = ClaimedVault.Create(acmePath, EnvStoreTests.MasterPassword);
        var acmeFile = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, acmePath));
        var acmeRules = new SealedAgentRules(acmeFile, () => acme, _ => AgentSave.Saved, shared);

        Assert.True(acmeRules.TryRead(out var work, out _));
        Assert.Equal((AccessRule.Ask, AccessRule.Ask), (work.ForTarget(new RuledType(FieldType.Secret)).Rule, work.ForTarget(new RuledType(FieldType.Note)).Rule));
        Assert.False(acmeRules.TryRewriteEarlierForm(() => true, () => [], out _));

        SealedAgentRules personalRules = new(_file, () => _vault, Saved, shared);
        Check(isWritten: false);
        Assert.True(personalRules.TryRewriteEarlierForm(() => true, () => [], out problem), problem);
        Check(isWritten: true);
        Assert.False(personalRules.TryRewriteEarlierForm(() => true, () => [], out _));
        Assert.Equal(written, File.ReadAllBytes(shared.Path));

        void Check(bool isWritten)
        {
            Assert.True(personalRules.TryRead(out var held, out _));
            Assert.Null(personalRules.Ignored);
            Assert.Equal((AccessRule.Ask, AccessRule.Block), (held.ForTarget(new RuledType(FieldType.Secret)).Rule, held.ForTarget(new RuledType(FieldType.Note)).Rule));
            Assert.Equal((false, (bool?)false), (held.Runs(_agent), held.RunFor("codex")));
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
        var rules = new SealedAgentRules(_file, () => _vault, _ => AgentSave.Saved, shared);

        Assert.True(rules.TryRead(out var read, out _));

        Assert.Empty(read.Agents);
        Assert.DoesNotContain(read.Sentences.Access, said => said.Answer == AccessRule.Allow);
        Assert.True(File.Exists(shared.Path));
        Assert.False(File.Exists(_file.Path));
        Assert.Equal(AuditMethod.NotConnected, (await RequestAsync()).Method);
    }

    /// <summary>
    /// A file an earlier keypaste sealed while it remembered the logins filled on each site still holds, its rules followed and its
    /// <c>[[fill]]</c> sections ignored, and the owner's next change writes the file without them.
    /// </summary>
    [Fact]
    public async Task A_file_sealed_with_remembered_fills_still_holds_and_its_next_change_drops_them()
    {
        var item = _vault.EntryUuid(new EntryName("work", "github"))!;
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var earlier = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, new AccessPlace { Item = item, Field = RequestSubject.OfField("password") }, agent: _agent);
        WriteSealedWithFills(earlier, item, _site);

        Assert.True(_rules.TryRead(out var before, out _));
        Assert.Equal(earlier, before);
        Assert.Null(_rules.Ignored);
        var reply = await RequestAsync();
        Assert.Equal((AuditMethod.Allowed, _password), (reply.Method, reply.Value));

        Assert.True(_rules.TryChange(rules => rules.Ruling(FieldType.Note, AccessRule.Block), out problem), problem);

        Assert.DoesNotContain("[[fill]]", File.ReadAllText(_file.Path), StringComparison.Ordinal);
        Assert.True(_rules.TryRead(out var after, out _));
        Assert.Equal(earlier.Ruling(FieldType.Note, AccessRule.Block), after);
        Assert.Null(_rules.Ignored);
    }

    /// <summary>A remembered fill changed in a file an earlier keypaste sealed breaks the seal, so the defaults hold.</summary>
    [Fact]
    public void A_remembered_fill_changed_in_a_sealed_file_is_ignored()
    {
        var item = _vault.EntryUuid(new EntryName("work", "github"))!;
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        WriteSealedWithFills(AgentRules.Defaults.WithRun(_agent, run: true), item, _site);
        File.WriteAllText(_file.Path, File.ReadAllText(_file.Path).Replace(_site, "https://gitlab.com:443", StringComparison.Ordinal));

        Assert.True(_rules.TryRead(out var held, out _));

        Assert.False(held.Runs(_agent));
        Assert.Equal(SealedAgentRules.IgnoredText, _rules.Ignored);
        var edited = File.ReadAllText(_file.Path);
        Assert.False(_rules.TryRewriteEarlierForm(() => true, () => [], out _));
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
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var earlier = "[[rules]]\npassword = \"allow\"\n\n[[agent]]\nname = \"claude-code\"\nrun = \"on\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{item.ToLowerInvariant()}\"\nfield = \"password\"\nrule = \"allow\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{item.ToLowerInvariant()}\"\nfield = \"notes\"\nrule = \"block\"\n";
        var covered = $"keypaste agents.toml 2\n{_file.HomeId()}\n1\n{earlier}";
        var seal = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(Key(), System.Text.Encoding.UTF8.GetBytes(covered)));
        File.WriteAllText(_file.Path, $"{earlier}\n[[seal]]\nmac = \"{seal}\"\n");
        SealedAgentRulesWriteTests.AsAnEarlierKeypasteCounts(_vault, _file, isFirst: true);

        Assert.Equal(2, _rules.PendingReset());
        Assert.True(_rules.TryRead(out var before, out _));
        Assert.Null(_rules.Ignored);
        Assert.Equal([new RememberedAnswer(_agent, item.ToLowerInvariant(), "notes", AccessRule.Block)], before.Answers);
        Assert.Equal(AuditMethod.Prompt, (await RequestAsync()).Method);

        StartOwner();
        var rewritten = File.ReadAllText(_file.Path);
        StartOwner();

        Assert.Contains("format = 2", rewritten, StringComparison.Ordinal);
        Assert.True(SealedAgentRulesWriteTests.HoldsKeptSeal(_vault));
        Assert.Equal(rewritten, File.ReadAllText(_file.Path));
        Assert.Equal(0, _rules.PendingReset());
        Assert.True(_rules.TryRead(out var after, out _));
        Assert.Equal(before, after);
        Assert.Null(_rules.Ignored);
    }

    /// <summary>
    /// The first owner started over a file sealed with remembered fills writes it again, sealed, without them, keeping every
    /// agent rule and Always allow, and records that on one line; the next owner finds nothing to do.
    /// </summary>
    [Fact]
    public async Task An_owner_drops_remembered_fills_once_keeping_every_rule_and_saying_so()
    {
        var item = _vault.EntryUuid(new EntryName("work", "github"))!;
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var earlier = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, new AccessPlace { Item = item, Field = RequestSubject.OfField("password") }, agent: _agent);
        WriteSealedWithFills(earlier, item, _site);

        StartOwner();
        var rewritten = File.ReadAllText(_file.Path);
        StartOwner();

        Assert.DoesNotContain("[[fill]]", rewritten, StringComparison.Ordinal);
        Assert.Equal(rewritten, File.ReadAllText(_file.Path));
        Assert.True(_rules.TryRead(out var held, out _));
        Assert.Equal(earlier, held);
        Assert.Null(_rules.Ignored);
        var line = Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Equal(("access_change", "granted", SessionServer.RewroteEarlierFormReason), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("reason").GetString()));
        Assert.Equal("keypaste", line.GetProperty("actor").GetString());
        var reply = await RequestAsync();
        Assert.Equal((AuditMethod.Allowed, _password), (reply.Method, reply.Value));
    }

    /// <summary>
    /// A file keypaste 1.0.0 sealed, each agent's run a number and no run for every agent, keeps its seal: its rules hold as they
    /// were. The first owner writes it once in this keypaste's form, sealed, and says so on one line; an agent whose run was off
    /// now follows Every agent, whose run is off, so no agent may run, or receive, more than it could; the next owner finds nothing to do.
    /// </summary>
    [Fact]
    public async Task A_file_sealed_by_100_keeps_its_seal_and_moves_once_giving_no_agent_more()
    {
        Assert.True(_rules.TryChange(rules => rules, out var problem), problem);
        WriteSealedAsWritten(Earlier(cursorRun: 0));

        Assert.True(_rules.TryRead(out var before, out _));
        Assert.Null(_rules.Ignored);
        Assert.Equal((true, false, false, false), (before.Runs(_agent), before.Runs("cursor"), before.Runs("gemini-cli"), before.Runs(null)));

        StartOwner();
        var moved = File.ReadAllText(_file.Path);
        StartOwner();

        Assert.Equal(moved, File.ReadAllText(_file.Path));
        Assert.DoesNotMatch(@"run = \d", moved);
        Assert.Contains($"name = \"{_agent}\"\nrun = \"on\"\n", moved, StringComparison.Ordinal);
        // Rules by category are not carried over: every type starts at its default.
        Assert.DoesNotContain("password = ", moved, StringComparison.Ordinal);
        Assert.True(_rules.TryRead(out var after, out _));
        Assert.Null(_rules.Ignored);
        Assert.Equal(before, after);
        Assert.False(after.EveryAgentRuns);
        Assert.Equal((true, false, false), (after.Runs(_agent), after.Runs("cursor"), after.Runs("gemini-cli")));
        Assert.Empty(after.Rules);
        Assert.Contains(after.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Who.Name: "cursor", Place.Fields: FieldGroup.Passwords });
        var line = Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Equal(SessionServer.RewroteEarlierFormReason, line.GetProperty("reason").GetString());
        var reply = await RequestAsync();
        Assert.Equal(AuditMethod.Prompt, reply.Method);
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
        Assert.Equal((false, false), (held.Runs(_agent), held.Runs("cursor")));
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
        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [new EarlierAgent("gemini", ["other/**"]), new EarlierAgent("codex", [])], out var problem), problem);

        Assert.True(_rules.TryRead(out var rules, out _));
        Assert.Null(_rules.Ignored);
        Assert.Equal(["codex", "gemini"], rules.Agents.Select(agent => agent.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["other/**"], rules.Sentences.Seen.Where(seen => seen is { Who.Name: "gemini", Sight: Sight.Shown }).Select(seen => seen.Place.Pattern));
        Assert.DoesNotContain(rules.Sentences.Seen, seen => seen.Who.Name == "codex");

        Assert.False(_rules.TryRewriteEarlierForm(() => true, () => [new EarlierAgent("cursor", ["**"])], out _));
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

    /// <summary>A sealed file without remembered fills is left as it is when an owner starts, and no line says otherwise.</summary>
    [Fact]
    public void An_owner_leaves_a_file_without_remembered_fills_as_it_is()
    {
        Assert.True(_rules.TryChange(rules => rules.WithRun(_agent, run: true), out var problem), problem);
        var before = File.ReadAllText(_file.Path);

        StartOwner();

        Assert.Equal(before, File.ReadAllText(_file.Path));
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Null(_rules.Ignored);
    }

    /// <summary>Starts and stops an owner of this vault over these rules, as an unlock does.</summary>
    private void StartOwner()
    {
        using var server = SessionServer.Build(new SessionServerOptions
        {
            Vault = VaultIdentity.Of(_directory, VaultPath),
            Lifetime = _lifetime,
            CurrentLifetime = () => _lifetime,
            UnlockedFor = asked => asked.IsLive ? _vault : null,
            Channel = _channel,
            Rules = _rules,
            Audit = () => _log.Log,
        });
    }

    /// <summary>Writes rules with one <c>[[fill]]</c> section after them, as an earlier keypaste wrote and sealed them, at this home's first count.</summary>
    private void WriteSealedWithFills(AgentRules rules, string item, string origin)
    {
        var fill = $"\n[[fill]]\npairing = \"work laptop\"\npaired = \"2026-11-01T09:30:00Z\"\norigin = \"{origin}\"\nitem = \"{item.ToLowerInvariant()}\"\n";
        var covered = $"keypaste agents.toml 2\n{_file.HomeId()}\n1\n{AgentRulesFile.Canonical(rules)}{fill}";
        var seal = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(Key(), System.Text.Encoding.UTF8.GetBytes(covered)));
        Assert.True(_file.TryWrite(rules, seal: null, out var problem), problem);
        File.AppendAllText(_file.Path, $"{fill}\n[[seal]]\nmac = \"{seal}\"\n");
        SealedAgentRulesWriteTests.WithoutKeptSeal(_vault, _file);
    }

    private byte[] Key() => Convert.FromBase64String(_vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.KeyField).Single(record => record.Title == SealedAgentRules.KeyTitle).Value!);

    private static AgentRulesFile RulesIn(string home) => AgentRulesFile.For(home, VaultIdentity.Of(home, Path.Combine(home, "vault.kdbx")));

    private static SealedAgentRules Sealer(AgentRulesFile file, Vault vault) => new(file, () => vault, edit =>
    {
        edit(vault);
        vault.Save();
        return AgentSave.Saved;
    });

    private async ValueTask<string> AttachAsync()
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        return connection;
    }

    private async ValueTask<CredentialReply> RequestAsync() => await _authority.RequestAsync(Request(), await AttachAsync(), Token);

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
