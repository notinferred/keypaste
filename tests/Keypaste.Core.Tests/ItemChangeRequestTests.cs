using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An agent's change to an item (THREATS.md T-57), on a real vault through the owner's own authority and log, only the person
/// faked: each asked change is made only once the person allows it, the needs-update tag is added or removed unasked, every change
/// is refused unasked outside what the agent sees whole, a delete for good reaches only an item the same agent created through a
/// save the person approved, and no change is saved without its line written first.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ItemChangeRequestTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _label = "claude-code";
    private static readonly EntryName _github = new("work", "github");
    private const string _agentCreated = "keypaste.agent-created";
    private const string _legacyAgentCreated = "acaf.agent-created";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-change-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly ApprovalGate _gate;
    private Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;
    private bool _logOpens = true;
    private readonly FakeAgentRules _rules = new() { Rules = TestRules.Open };
    private Action? _beforeApply;
    private Action? _beforeWrite;
    private bool _saveFails;

    public ItemChangeRequestTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "github-password" });
        _vault.AddEntry(new VaultEntry { GroupPath = "env/acme", Title = "dev", Password = "acme-password" });
        Assert.True(_vault.AddTag(new EntryName("env/acme", "dev"), "env:acme:dev"));
        Assert.True(_vault.SetFields(new EntryName("env/acme", "dev"), [new FieldWrite("ACME_TOKEN", "acme-token")]));
        Assert.True(_vault.WriteRecord(new EntryName(ReservedGroups.Shares, "link"), _ => Guid.NewGuid(), "note", "kept"));
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _channel.Type = _ => "SENTINEL-NEW-TOKEN";
        Func<SessionLifetime, Vault?> unlockedFor = lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null;
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules),
            () => _logOpens ? _log.Log : null,
            clock: _clock,
            saver: new SessionSaver(_gate, unlockedFor, Write, _clock, narrate: null),
            changer: new SessionItemChanger(_gate, unlockedFor, Write, _clock, narrate: null));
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
    public async Task A_move_to_Trash_is_made_only_once_the_person_allows_it()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, "work/github"), (reply.Decision, reply.Method, reply.Item));
        Assert.True(reply.Recorded);
        Assert.Equal((AskedFor.Trash, "github", "work"), (_channel.LastAsk!.For, Assert.Single(_channel.LastAsk.Keys).Title, _channel.LastAsk.Keys[0].Where));
        Assert.Null(Reopened(vault => vault.Find(_github)));
        Assert.Single(Reopened(vault => vault.ReadRecycled()), row => row.Title == "github");
        var line = Assert.Single(_log.Lines());
        Assert.Equal(("request_item_change", "granted", "agent"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("actor").GetString()));
        Assert.Contains(ItemChangeRules.MoveToRecycleBin, line.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("github-password", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_to_a_read_only_vault_is_refused_unasked_with_the_reason()
    {
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, "the vault file is read-only, so nothing is changed"), (reply.Decision, reply.Method, reply.Reason));
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>A refusal holds back that very change, and another change to the same item is another question.</summary>
    [Fact]
    public async Task A_denied_change_changes_nothing_and_holds_the_same_change_back()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        var denied = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin), connection: "conn-1");
        var again = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin), connection: "conn-1");
        var other = await ChangeAsync(Change("work/github", ItemChangeRules.MarkExpired), connection: "conn-1");
        var tagged = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate), connection: "conn-1");

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (denied.Decision, denied.Method));
        Assert.Equal(AuditMethod.Cooldown, again.Method);
        Assert.Matches("^the same change to this item was refused a moment ago and can be asked again in (1 minute|[1-9][0-9]? seconds?)$", again.Reason);
        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (other.Decision, other.Method));
        Assert.Equal(AuditDecision.Granted, tagged.Decision);
        Assert.Equal(2, _channel.Asked);
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
        Assert.Equal(4, _log.Lines().Count);
    }


    [Fact]
    public async Task An_expiry_is_KeePass_own_and_a_day_given_starts_that_day()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var now = await ChangeAsync(Change("work/github", ItemChangeRules.MarkExpired));
        Assert.Equal((AskedFor.Expire, null), (_channel.LastAsk!.For, _channel.LastAsk.Expires));
        var nowExpires = Reopened(vault => vault.ReadTimes(_github)!.Expires);
        _clock.Advance(TimeSpan.FromMinutes(2));
        var later = await ChangeAsync(Change("work/github", ItemChangeRules.MarkExpired) with { Expires = "2026-12-01" });

        Assert.Equal((AuditDecision.Granted, AuditDecision.Granted), (now.Decision, later.Decision));
        Assert.Equal(_clock.GetUtcNow().AddMinutes(-2).ToUnixTimeSeconds(), nowExpires!.Value.ToUnixTimeSeconds());
        Assert.Equal((AskedFor.Expire, new DateOnly(2026, 12, 1)), (_channel.LastAsk!.For, _channel.LastAsk.Expires));
        var expires = Reopened(vault => vault.ReadTimes(_github)!.Expires)!.Value;
        Assert.Equal(new DateTime(2026, 12, 1), TimeZoneInfo.ConvertTime(expires, _clock.LocalTimeZone).DateTime);
        Assert.Equal(2, Reopened(vault => vault.ReadHistory(_github)!.Count));
    }

    [Fact]
    public async Task The_needs_update_tag_is_added_and_removed_unasked_and_each_change_is_one_line()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        var tagged = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate));
        var heldTag = Reopened(vault => vault.Tags(_github))!;
        var twice = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate));
        _clock.Advance(TimeSpan.FromMinutes(1));
        var cleared = await ChangeAsync(Change("work/github", ItemChangeRules.ClearNeedsUpdate));
        var again = await ChangeAsync(Change("work/github", ItemChangeRules.ClearNeedsUpdate));

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, "work/github", true), (tagged.Decision, tagged.Method, tagged.Item, tagged.Recorded));
        Assert.Contains(ItemChangeRules.NeedsUpdateTag, heldTag);
        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (twice.Decision, twice.Method));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (cleared.Decision, cleared.Method));
        Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, Reopened(vault => vault.Tags(_github))!);
        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (again.Decision, again.Method));
        Assert.Equal(0, _channel.Asked);
        var lines = _log.Lines();
        Assert.Equal(4, lines.Count);
        Assert.Equal(("granted", "allowed"), (lines[0].GetProperty("decision").GetString(), lines[0].GetProperty("method").GetString()));
        Assert.Contains(ItemChangeRules.ClearNeedsUpdate, lines[2].GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_tag_change_on_an_item_within_the_minute_is_refused_unasked_and_recorded_once()
    {
        _clock.Zone = TimeZoneInfo.Utc;

        var tagged = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate));
        _clock.Advance(TimeSpan.FromSeconds(10));
        var cleared = await ChangeAsync(Change("work/github", ItemChangeRules.ClearNeedsUpdate));
        _clock.Advance(TimeSpan.FromSeconds(10));
        var repeated = await ChangeAsync(Change("work/github", ItemChangeRules.ClearNeedsUpdate), "cursor");
        _clock.Advance(TimeSpan.FromSeconds(40));
        var later = await ChangeAsync(Change("work/github", ItemChangeRules.ClearNeedsUpdate));

        Assert.Equal(AuditDecision.Granted, tagged.Decision);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Cooldown, true), (cleared.Decision, cleared.Method, cleared.Recorded));
        Assert.Equal("needs-update on work/github changed less than a minute ago; try again after 14:05", cleared.Reason);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Cooldown, false), (repeated.Decision, repeated.Method, repeated.Recorded));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (later.Decision, later.Method));
        Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, Reopened(vault => vault.Tags(_github))!);
        Assert.Equal(0, _channel.Asked);
        Assert.Equal(["granted", "denied", "granted"], _log.Lines().Select(line => line.GetProperty("decision").GetString()));
    }

    [Fact]
    public async Task The_tag_minute_is_each_items_own_and_a_change_not_made_does_not_take_it()
    {
        var gitlab = new EntryName("work", "gitlab");
        _vault.AddEntry(new VaultEntry { GroupPath = gitlab.GroupPath, Title = gitlab.Title, Password = "gitlab-password" });
        _vault.Save();
        _saveFails = true;

        var failed = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate));
        _saveFails = false;
        var github = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate));
        var other = await ChangeAsync(Change("work/gitlab", ItemChangeRules.MarkNeedsUpdate));

        Assert.Equal(AuditDecision.Denied, failed.Decision);
        Assert.Equal((AuditDecision.Granted, AuditDecision.Granted), (github.Decision, other.Decision));
        Assert.Contains(ItemChangeRules.NeedsUpdateTag, Reopened(vault => vault.Tags(gitlab))!);
    }

    [Theory]
    [InlineData("other/**", "work/github")]
    [InlineData("**", ".keypaste/shares/link")]
    [InlineData("tag:env:acm*:*", "env/acme/dev")]
    public async Task A_tag_on_an_item_the_agent_does_not_see_whole_is_refused(string exposure, string entry)
    {
        _rules.Rules = TestRules.Open.Viewing(exposure);

        var reply = await ChangeAsync(Change(entry, ItemChangeRules.MarkNeedsUpdate));

        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope), (reply.Decision, reply.Method));
        Assert.Equal("denied", Assert.Single(_log.Lines(), line => line.GetProperty("tool").GetString() == "request_item_change").GetProperty("decision").GetString());
        Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, Reopened(vault => vault.Tags(new EntryName("env/acme", "dev")))!);
    }

    [Theory]
    [InlineData("work/github")]
    [InlineData("Recycle Bin/github")]
    public async Task A_tag_on_an_item_in_Trash_is_refused(string entry)
    {
        Assert.Equal(DeletionOutcome.Recycled, _vault.RemoveEntry(_github));
        _vault.Save();

        var reply = await ChangeAsync(Change(entry, ItemChangeRules.MarkNeedsUpdate));

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal("denied", Assert.Single(_log.Lines()).GetProperty("decision").GetString());
        Assert.NotEqual(VaultSaveStatus.Unsaved, _vault.SaveState().Status);
    }

    [Fact]
    public async Task A_change_whose_line_cannot_be_written_before_the_save_is_made_neither_on_disk_nor_in_memory()
    {
        _beforeApply = () => _logOpens = false;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate));

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed), (reply.Decision, reply.Method));
        Assert.Contains("nothing was changed", reply.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, _vault.Tags(_github)!);
        Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, Reopened(vault => vault.Tags(_github))!);
        Assert.Empty(_log.Lines());
    }

    [Fact]
    public async Task An_allowed_change_whose_line_cannot_be_written_before_the_save_is_not_made()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _beforeApply = () => _logOpens = false;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed), (reply.Decision, reply.Method));
        Assert.NotNull(_vault.Find(_github));
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
        Assert.Empty(_log.Lines());
    }

    /// <summary>A lock or a reload once the line is written comes after the save has begun, which goes on: it is told and recorded as made, once.</summary>
    [Theory]
    [InlineData(ItemChangeRules.MoveToRecycleBin, false)]
    [InlineData(ItemChangeRules.MoveToRecycleBin, true)]
    [InlineData(ItemChangeRules.MarkNeedsUpdate, false)]
    [InlineData(ItemChangeRules.MarkNeedsUpdate, true)]
    public async Task A_change_whose_line_is_written_is_made_and_never_said_not_to_be(string change, bool reload)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _log.Log.AppendFinished += _ => (reload ? _lifetime.Withdraw : (Action)_lifetime.End)();

        var reply = await ChangeAsync(Change("work/github", change));

        Assert.Equal((AuditDecision.Granted, true), (reply.Decision, reply.Recorded));

        if (change == ItemChangeRules.MoveToRecycleBin)
        {
            Assert.Null(Reopened(vault => vault.Find(_github)));
            Assert.Single(Reopened(vault => vault.ReadRecycled()), row => row.Title == "github");
        }
        else
        {
            Assert.Contains(ItemChangeRules.NeedsUpdateTag, Reopened(vault => vault.Tags(_github))!);
        }

        Assert.Equal("granted", Assert.Single(_log.Lines()).GetProperty("decision").GetString());
    }

    /// <summary>A lock after the last check of the request and before the write reaches the vault changes nothing, and no line says it did.</summary>
    [Fact]
    public async Task A_lock_as_the_change_begins_changes_nothing_and_records_no_change()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _beforeWrite = _lifetime.End;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked, true), (reply.Decision, reply.Method, reply.Recorded));
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
        Assert.Equal("denied", Assert.Single(_log.Lines()).GetProperty("decision").GetString());
    }

    [Fact]
    public async Task A_change_whose_save_fails_after_its_line_is_followed_by_a_line_saying_it_was_not_made()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _saveFails = true;

        var tag = await ChangeAsync(Change("work/github", ItemChangeRules.MarkNeedsUpdate));
        var trash = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, true), (tag.Decision, tag.Method, tag.Recorded));
        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, true), (trash.Decision, trash.Method, trash.Recorded));
        Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, _vault.Tags(_github)!);
        Assert.NotNull(_vault.Find(_github));
        Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, Reopened(vault => vault.Tags(_github))!);
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
        var lines = _log.Lines();
        Assert.Equal(["granted", "denied", "granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Contains("not saved", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Contains("not saved", lines[3].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("other/**", "work/github")]
    [InlineData("**", ".keypaste/shares/link")]
    [InlineData("tag:env:acm*:*", "env/acme/dev")]
    public async Task An_item_the_agent_does_not_see_whole_is_refused_unasked(string exposure, string entry)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _rules.Rules = TestRules.Open.Viewing(exposure);

        var reply = await ChangeAsync(Change(entry, ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope), (reply.Decision, reply.Method));
        Assert.Equal(0, _channel.Asked);
        Assert.Empty(Reopened(vault => vault.ReadRecycled()));
    }

    [Fact]
    public async Task A_project_tag_reach_is_told_it_changes_nothing()
    {
        _rules.Rules = TestRules.Open.Viewing("tag:env:acm*:*");

        var reply = await ChangeAsync(Change("env/acme/dev", ItemChangeRules.MarkNeedsUpdate));

        Assert.Equal((AuditMethod.OutOfScope, NothingGiven.Reason), (reply.Method, reply.Reason));
    }

    [Fact]
    public async Task A_handle_is_resolved_and_checked_by_the_owner()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        _rules.Rules = TestRules.Open.Viewing("other/**");
        var outside = await ChangeAsync(Change(TestItems.HandleIn(_vault, _github), ItemChangeRules.MarkExpired));
        _rules.Rules = TestRules.Open;
        var inside = await ChangeAsync(Change(TestItems.HandleIn(_vault, _github), ItemChangeRules.MarkExpired));

        Assert.Equal(AuditMethod.OutOfScope, outside.Method);
        Assert.Equal(("work/github", 1), (inside.Item, _channel.Asked));
    }

    /// <summary>Two items share the path: an agent that sees one changes that one, and one that sees neither hears what it hears of any item out of its sight.</summary>
    [Fact]
    public async Task A_path_two_items_share_never_tells_of_one_the_agent_does_not_see()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var first = _vault.EntryUuid(_github)!;
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "second", Password = "second-password" });
        var second = _vault.ReadEntries().Single(entry => entry.Username == "second").Uuid!;
        _vault.AddTag(_github with { Uuid = second }, "env:mail");
        Assert.True(_vault.SetFields(_github with { Uuid = second }, [new FieldWrite("MAIL_TOKEN", "second-token")]));
        _vault.Save();

        var both = await Seeing("**");
        var one = await Seeing("tag:env:mai*");
        var neither = await Seeing("other/**");
        var alone = await Seeing("other/**", EntryHandle.For(_github with { Uuid = first }));

        Assert.Equal(AuditMethod.InvalidRequest, both.Method);
        Assert.Equal((AuditMethod.OutOfScope, alone.Reason), (one.Method, one.Reason));
        Assert.Equal((AuditMethod.OutOfScope, alone.Reason), (neither.Method, neither.Reason));

        async Task<ItemChangeReply> Seeing(string pattern, string entry = "work/github")
        {
            _rules.Rules = TestRules.Open.Viewing(pattern);
            return await ChangeAsync(Change(entry, ItemChangeRules.MarkNeedsUpdate));
        }
    }

    /// <summary>A never for one kind of change refuses it unasked for the agent it names, and for no other agent, and a never in another vault refuses nothing here. A tool nobody connected asks, and reads the same when the person says no.</summary>
    [Theory]
    [InlineData(ItemChangeRules.MoveToRecycleBin, AccessActions.Edit)]
    [InlineData(ItemChangeRules.MarkExpired, AccessActions.Edit)]
    [InlineData(ItemChangeRules.MarkNeedsUpdate, AccessActions.Edit)]
    [InlineData(ItemChangeRules.Delete, AccessActions.DeleteForever)]
    public async Task A_never_refuses_a_change_unasked_for_its_agent_in_its_vault(string change, AccessActions refused)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        await SaveAsync(new SaveRequest { Item = "work/scratch-token", Field = "API_TOKEN", Reason = "a scratch token", Exposure = ["**"] });
        var asked = _channel.Asked;

        _rules.Rules = TestRules.Open.SayingIn(_vault, refused, AccessRule.Block, new AccessPlace(), agent: _label);
        var never = await ChangeAsync(Change("work/scratch-token", change));
        Assert.Equal(asked, _channel.Asked);
        _rules.Rules = TestRules.Open with { Agents = [] };
        _channel.Answer = ApprovalAnswer.Denied;
        var unknown = await ChangeAsync(Change("work/scratch-token", change));
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (never.Decision, never.Method));
        Assert.Equal((never.Decision, never.Method, never.Reason), (unknown.Decision, unknown.Method, unknown.Reason));

        // Only the agent that made an item may delete it, and nothing says that this one did.
        Assert.Equal(asked + (change == ItemChangeRules.Delete ? 0 : 1), _channel.Asked);

        _rules.Rules = TestRules.Open.Saying(refused, AccessRule.Block, agent: "other").Saying(refused, AccessRule.Block, new AccessPlace { Vault = "0123456789abcdef" }, agent: _label);
        _rules.Rules = _rules.Rules with { Sentences = _rules.Rules.Sentences with { Vaults = [new KnownVault("0123456789abcdef", "elsewhere", "another root", "/elsewhere.kdbx")] } };
        var allowed = await ChangeAsync(Change("work/scratch-token", change));

        Assert.Equal(AuditDecision.Granted, allowed.Decision);
    }

    /// <summary>A yes for changing items covers a private key or a setup key only where it names that kind.</summary>
    [Theory]
    [InlineData(null, 0)]
    [InlineData(FieldType.Secret, 0)]
    [InlineData(FieldType.PrivateKey, 1)]
    [InlineData(FieldType.OneTimeCode, 1)]
    public async Task A_yes_for_changing_items_covers_what_must_be_named_only_when_named(FieldType? holds, int asked)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        if (holds is { } type)
        {
            Assert.True(_vault.SetFields(_github, [new FieldWrite("DEPLOY_KEY", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Protect: true, type)]));
            _vault.Save();
        }

        _rules.Rules = TestRules.Open.Saying(AccessActions.Edit, AccessRule.Allow);
        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Granted, asked), (reply.Decision, _channel.Asked));
    }

    [Fact]
    public async Task An_agent_without_a_name_is_asked_about_a_move_to_Trash_all_agents_make_without_asking()
    {
        _rules.Rules = TestRules.Open.Saying(AccessActions.Edit, AccessRule.Allow);
        _channel.Answer = ApprovalAnswer.Denied;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin), label: null);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Reason, 1), (reply.Decision, reply.Reason, _channel.Asked));
        Assert.Equal("prompt", Assert.Single(_log.Lines()).GetProperty("method").GetString());
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
    }

    [Fact]
    public async Task Delete_is_refused_unasked_for_an_item_no_agent_created()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.Delete));

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (reply.Decision, reply.Method));
        Assert.Equal(0, _channel.Asked);
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
    }

    [Fact]
    public async Task An_approved_save_marks_what_it_created_and_only_that_agent_may_delete_it_for_good()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var scratch = new EntryName("work", "scratch-token");

        var saved = await SaveAsync(new SaveRequest { Item = "work/scratch-token", Field = "API_TOKEN", Reason = "a scratch token", Exposure = ["**"] });
        Assert.Equal(AuditDecision.Granted, saved.Decision);
        Assert.Equal(_label, Reopened(vault => vault.AgentThatCreated(scratch)));

        var other = await ChangeAsync(Change("work/scratch-token", ItemChangeRules.Delete), label: "codex");
        var replaced = await SaveAsync(new SaveRequest { Item = "work/github", Field = "NEW_TOKEN", Reason = "adds a field", Exposure = ["**"] });
        Assert.Equal(AuditDecision.Granted, replaced.Decision);
        Assert.Null(Reopened(vault => vault.AgentThatCreated(_github)));

        var deleted = await ChangeAsync(Change("work/scratch-token", ItemChangeRules.Delete));

        Assert.Equal(AuditMethod.InvalidRequest, other.Method);
        Assert.Equal(AuditDecision.Granted, deleted.Decision);
        Assert.Equal((AskedFor.DeleteForever, "scratch-token"), (_channel.LastAsk!.For, Assert.Single(_channel.LastAsk.Keys).Title));
        Assert.Null(Reopened(vault => vault.Find(scratch)));
        Assert.Empty(Reopened(vault => vault.ReadRecycled()));
    }

    [Fact]
    public async Task A_mark_keypaste_1_0_0_wrote_lets_only_its_agent_delete_for_good()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var scratch = new EntryName("work", "scratch-token");
        await SaveAsync(new SaveRequest { Item = "work/scratch-token", Field = "API_TOKEN", Reason = "a scratch token", Exposure = ["**"] });
        ReopenWithMarks("scratch-token", legacy: _label, current: null);

        var other = await ChangeAsync(Change("work/scratch-token", ItemChangeRules.Delete), label: "codex");
        var deleted = await ChangeAsync(Change("work/scratch-token", ItemChangeRules.Delete));

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (other.Decision, other.Method));
        Assert.Equal(AuditDecision.Granted, deleted.Decision);
        Assert.Null(Reopened(vault => vault.Find(scratch)));
    }

    [Fact]
    public async Task With_both_marks_the_current_name_decides_who_may_delete_for_good()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        await SaveAsync(new SaveRequest { Item = "work/scratch-token", Field = "API_TOKEN", Reason = "a scratch token", Exposure = ["**"] });
        ReopenWithMarks("scratch-token", legacy: "codex", current: _label);

        var legacyOnly = await ChangeAsync(Change("work/scratch-token", ItemChangeRules.Delete), label: "codex");
        var deleted = await ChangeAsync(Change("work/scratch-token", ItemChangeRules.Delete));

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (legacyOnly.Decision, legacyOnly.Method));
        Assert.Equal(AuditDecision.Granted, deleted.Decision);
    }

    [Fact]
    public async Task A_mark_keypaste_1_0_0_wrote_is_renamed_by_the_unlocks_upgrade_and_still_names_its_agent()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var scratch = new EntryName("work", "scratch-token");
        await SaveAsync(new SaveRequest { Item = "work/scratch-token", Field = "API_TOKEN", Reason = "a scratch token", Exposure = ["**"] });
        ReopenWithMarks("scratch-token", legacy: _label, current: null);

        Assert.Equal(((string?)null, _label), Marks("scratch-token"));

        var tagged = await ChangeAsync(Change("work/scratch-token", ItemChangeRules.MarkNeedsUpdate));

        Assert.Equal(AuditDecision.Granted, tagged.Decision);
        Assert.Equal(((string?)null, _label), Marks("scratch-token"));
        Assert.Equal(_label, Reopened(vault => vault.AgentThatCreated(scratch)));
    }

    [Fact]
    public async Task A_move_to_Trash_in_a_vault_whose_Trash_is_off_is_refused_unasked()
    {
        _vault.SetRecyclesDeletedEntries(false);
        _vault.Save();
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (reply.Decision, reply.Method));
        Assert.Equal(0, _channel.Asked);
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
    }

    [Fact]
    public async Task A_lock_while_the_person_is_asked_changes_nothing()
    {
        _channel.Hold = true;

        var asking = ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _lifetime.End();
        var reply = await asking.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked), (reply.Decision, reply.Method));
        Assert.True(_channel.Withdrawn);
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
    }

    [Fact]
    public async Task An_item_renamed_while_the_person_is_asked_is_not_changed()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.WhileAsking = () => Assert.Equal(OrganizeOutcome.Renamed, _vault.RenameEntry(_github, "gitlab", out _));

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultChanged), (reply.Decision, reply.Method));
        Assert.NotNull(_vault.Find(new EntryName("work", "gitlab")));
        Assert.Empty(_vault.ReadRecycled());
    }

    [Fact]
    public async Task A_change_whose_line_cannot_be_written_is_put_to_nobody_and_made_nowhere()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _logOpens = false;

        var reply = await ChangeAsync(Change("work/github", ItemChangeRules.MoveToRecycleBin));

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, false), (reply.Decision, reply.Method, reply.Recorded));
        Assert.Equal(0, _channel.Asked);
        Assert.NotNull(Reopened(vault => vault.Find(_github)));
    }

    [Theory]
    [InlineData("rename", "", "change")]
    [InlineData(ItemChangeRules.MarkExpired, "next week", "expires")]
    [InlineData(ItemChangeRules.MarkExpired, "2026-13-01", "expires")]
    [InlineData(ItemChangeRules.MoveToRecycleBin, "2026-12-01", "expires")]
    public void A_malformed_change_is_named_by_its_argument(string change, string expires, string argument)
    {
        var problem = ItemChangeRules.Check(Change("work/github", change) with { Expires = expires }, out _);

        Assert.Equal(argument, problem?.Argument);
    }

    [Fact]
    public void An_entry_or_reason_past_its_bound_is_refused()
    {
        Assert.Equal("entry", ItemChangeRules.Check(Change(new string('a', CredentialRequestRules.MaximumEntryLength + 1), ItemChangeRules.Delete), out _)?.Argument);
        Assert.Equal("reason", ItemChangeRules.Check(Change("work/github", ItemChangeRules.Delete) with { Reason = new string('r', CredentialRequestRules.MaximumReasonLength + 1) }, out _)?.Argument);
        Assert.Null(ItemChangeRules.Check(Change("work/github", ItemChangeRules.MarkExpired) with { Expires = "2026-12-01" }, out var change));
        Assert.Equal(new ItemChange(ItemChangeKind.MarkExpired, new DateOnly(2026, 12, 1)), change);
    }

    [Fact]
    public void A_change_request_and_reply_survive_the_wire_and_hold_no_value()
    {
        var request = Change("work/github", ItemChangeRules.MarkExpired) with { Expires = "2026-12-01", ClientLabel = _label, Vault = "/v", Session = "s" };
        var reply = new ItemChangeReply(AuditDecision.Granted, AuditMethod.Prompt, "changed") { Item = "work/github", Recorded = true, Session = "s" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out ItemChangeRequest? decoded));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out ItemChangeReply? replied));

        Assert.Equal((request.Entry, request.Change, request.Expires, request.ClientLabel), (decoded.Entry, decoded.Change, decoded.Expires, decoded.ClientLabel));
        Assert.Equal(reply, replied);
        Assert.Equal(ApproverMessageKind.ItemChange, ApproverProtocol.KindOf(ApproverProtocol.Encode(request)));
        Assert.DoesNotContain("password", Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
    }

    private static ItemChangeRequest Change(string entry, string change) =>
        new() { Entry = entry, Change = change, Reason = "tidying up", Exposure = ["**"] };

    private AgentSave Write(SessionLifetime asked, Func<Vault, bool> apply)
    {
        _beforeWrite?.Invoke();

        if (!ReferenceEquals(asked, _lifetime) || !_lifetime.IsLive)
        {
            return new AgentSave(AgentSaveOutcome.Locked, "the vault is locked");
        }

        _beforeApply?.Invoke();

        return OwnersWrite.To(_vault, apply, _saveFails ? new AgentSave(AgentSaveOutcome.Failed, "the disk is full") : null);
    }

    /// <summary>Closes the vault, gives an item the agent marks named as keypaste 1.0.0 and later releases write them, and unlocks it again.</summary>
    private void ReopenWithMarks(string title, string? legacy, string? current)
    {
        _vault.Save();
        _vault.Dispose();
        InFile(database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);
            var uuid = entry.Uuid.ToHexString();
            Mark(entry, _legacyAgentCreated, legacy is null ? null : $"{uuid} {legacy}");
            Mark(entry, _agentCreated, current is null ? null : $"{uuid} {current}");
        });
        _vault = ClaimedVault.Open(VaultPath, _master);

        // As an unlock does, which renames keypaste 1.0.0's mark.
        Upgrades.VaultUpgrade.Run(_vault);

        static void Mark(PwEntry entry, string key, string? value)
        {
            if (value is null)
            {
                entry.CustomData.Remove(key);
            }
            else
            {
                entry.CustomData.Set(key, value);
            }
        }
    }

    /// <summary>The agents an item's saved file names under keypaste 1.0.0's mark and under the current one.</summary>
    private (string? Legacy, string? Current) Marks(string title)
    {
        (string?, string?) marks = default;
        InFile(database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);
            marks = (Agent(entry, _legacyAgentCreated), Agent(entry, _agentCreated));
        }, save: false);
        return marks;

        static string? Agent(PwEntry entry, string key) => entry.CustomData.Get(key)?.Split(' ', 2)[1];
    }

    private void InFile(Action<PwDatabase> work, bool save = true)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(VaultPath), key, null);
            work(database);
            if (save)
            {
                database.Save(null);
            }
        }
        finally
        {
            database.Close();
        }
    }

    private T Reopened<T>(Func<Vault, T> read)
    {
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        return read(reopened);
    }

    private async Task<string> AttachAsync(string connection, string? label)
    {
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", label) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        return attached.Session!;
    }

    private async Task<ItemChangeReply> ChangeAsync(ItemChangeRequest request, string? label = _label, string? connection = null)
    {
        connection ??= $"conn-{Guid.NewGuid():N}";
        var session = await AttachAsync(connection, label);

        return await _authority.ChangeItemAsync(request with { ClientName = "Claude Code", ClientLabel = label, Vault = VaultPath, Session = session }, connection, Token);
    }

    private async Task<SaveReply> SaveAsync(SaveRequest request)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var session = await AttachAsync(connection, _label);

        return await _authority.SaveAsync(request with { ClientName = "Claude Code", ClientLabel = _label, Vault = VaultPath, Session = session }, connection, Token);
    }
}
