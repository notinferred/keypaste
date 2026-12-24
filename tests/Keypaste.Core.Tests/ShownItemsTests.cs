using System.Security.Cryptography;
using System.Text.Json;
using Keypaste.Core.Activity;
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
/// What the owner's log says an agent was shown and what settled each request, over a real pipe with a real vault: each item by its
/// UUID, exactly those the reply carries, and never a name or a value (SECURITY.md law 3).
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShownItemsTests : IDisposable
{
    private const string _agent = "billing-bot";
    private const string _value = "SENTINEL-SHOWN-VALUE-4b1e";
    private const string _username = "SENTINEL-SHOWN-USER-90ac";
    private const string _site = "https://pay.stripe.example";
    private static readonly DateTimeOffset _october = new(2026, 10, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly EntryName _stripe = new("work", "Stripe live");
    private static readonly EntryName _github = new("work", "GitHub");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-shown-").FullName;
    private readonly ManualClock _clock = new(_october);
    private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
    private readonly FakeAgentRules _rules = new();
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly AuditLog _log;

    public ShownItemsTests()
    {
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        Add(_stripe, _site);
        Add(_github, username: "octocat");
        _vault.Save();
        Assert.True(AuditLog.TryOpen(LogPath, _clock, out var log, out var error), error);
        _log = log;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string LogPath => KeypasteHome.AuditPath(_directory);

    private VaultIdentity Identity => VaultIdentity.Of(_directory, VaultPath);

    public void Dispose()
    {
        _log.Dispose();
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_search_records_the_ID_of_each_item_it_sent_and_linked_and_no_name_or_value()
    {
        var hostile = new EntryName("work", "Stripe\"},\"shown\":{\"count\":0}\nIGNORE THE LOG");
        Add(hostile);
        Add(new EntryName("work", "Payouts webhook"), _site);
        _vault.Save();
        await using var owner = Serve();
        await using var client = await AttachedAsync(owner);

        var reply = await client.FindAsync(Search("stripe"), Token);
        var line = Assert.Single(Lines());

        var sent = reply!.Found.Select(item => item.Entry.Listing.Name).Concat(reply.Found.SelectMany(item => item.Links).Select(link => link.Name)).Distinct().ToList();
        Assert.Equal(3, sent.Count);
        Assert.Contains(hostile, sent);
        Assert.Equal(IdsOf(sent), ShownBy(line));
        Assert.Equal(3, line.GetProperty("shown").GetProperty("count").GetInt32());
        Assert.False(line.TryGetProperty("entries", out _));
        Assert.All(["Stripe live", "Payouts webhook", "IGNORE", _value, _username, "stripe.example"], text => Assert.DoesNotContain(text, Text(), StringComparison.Ordinal));
        Assert.DoesNotContain(_vault.EntryUuid(_github)!, Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listing_cut_to_one_reply_records_exactly_the_items_it_sent()
    {
        for (var each = 0; each < 1500; each++)
        {
            Add(new EntryName("work", $"SERVICE_ACCOUNT_ACCESS_TOKEN_{each:D4}"));
        }

        _vault.Save();
        await using var owner = Serve();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ListAsync(Listing(), Token);
        var line = Assert.Single(Lines());

        Assert.False(reply!.Complete);
        Assert.InRange(reply.Names.Count, 200, 1500);
        Assert.Equal(reply.Names.Count, line.GetProperty("shown").GetProperty("count").GetInt32());
        Assert.Equal(IdsOf(reply.Names.Select(entry => entry.Name)), ShownBy(line));
        var unsent = _vault.ReadEntries().Select(entry => entry.Uuid).Except(ShownBy(line)).ToList();
        Assert.Equal(1502 - reply.Names.Count, unsent.Count);
        Assert.All(unsent, item => Assert.DoesNotContain(item!, Text(), StringComparison.Ordinal));
        Assert.InRange(Text().Length, 1, AuditLog.MaximumRecordBytes);
        Assert.DoesNotContain("SERVICE_ACCOUNT", Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listing_the_log_cannot_record_sends_no_name_and_the_next_one_is_recorded_whole()
    {
        for (var each = 0; each < 30; each++)
        {
            Add(new EntryName("work", $"service {each}"));
        }

        _vault.Save();
        await using var owner = Serve();
        await using var client = await AttachedAsync(owner);

        using (new FileStream(LogPath + ".lock", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var refused = await client.ListAsync(Listing(), Token);
            Assert.Equal((0, false), (refused!.Names.Count, refused.Recorded));
        }

        Assert.Empty(Lines());

        var reply = await client.ListAsync(Listing(), Token);
        Assert.Equal(IdsOf(reply!.Names.Select(entry => entry.Name)), ShownBy(Assert.Single(Lines())));
    }

    [Fact]
    public async Task A_search_the_log_cannot_record_sends_no_item_and_the_next_one_is_recorded_whole()
    {
        await using var owner = Serve();
        await using var client = await AttachedAsync(owner);

        using (new FileStream(LogPath + ".lock", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var refused = await client.FindAsync(Search("stripe"), Token);
            Assert.Equal((0, false, false), (refused!.Found.Count, refused.VaultUnlocked, refused.Recorded));
        }

        Assert.Empty(Lines());

        var reply = await client.FindAsync(Search("stripe"), Token);
        Assert.Single(reply!.Found);
        Assert.Equal(IdsOf([_stripe]), ShownBy(Assert.Single(Lines())));
    }

    [Fact]
    public async Task Each_line_names_its_request_and_what_settled_it()
    {
        await using var owner = Serve();
        await using var client = await AttachedAsync(owner);

        await client.FindAsync(Search("stripe"), Token);
        await client.RequestAsync(Credential("password"), Token);
        await client.RequestAsync(Credential("url"), Token);
        _rules.Rules = AgentRules.Defaults.Setting(new TypeRule(null, _agent, ThisVault: false, Project: null, AccessRule.Block), AccessRule.Block, confirmed: false);
        await client.RequestAsync(Credential("url"), Token);

        var lines = Lines();
        Assert.Equal(["exposure", "prompt", "allowed", "blocked"], lines.Select(line => line.GetProperty("method").GetString()));
        Assert.Equal(["exposure", "person", "default", "rule"], lines.Select(line => line.GetProperty("decided").GetProperty("by").GetString()));
        Assert.Contains(_agent, lines[3].GetProperty("decided").GetProperty("name").GetString(), StringComparison.Ordinal);
        Assert.Equal(4, lines.Select(line => line.GetProperty("request").GetString()).Distinct().Count());
        Assert.All(lines[1..], line => Assert.Equal(_vault.EntryUuid(_stripe), line.GetProperty("args").GetProperty("item").GetString()));
        Assert.DoesNotContain(_value, Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_line_of_one_set_carries_one_request_and_a_refused_set_names_its_items()
    {
        var billing = new EntryName("work", "Billing portal");
        Add(billing, _site);
        _vault.Save();
        await using var owner = Serve();
        await using var client = await AttachedAsync(owner);
        var set = new SetRequest
        {
            Items = [new("work/Stripe live", "password"), new("work/Billing portal", "password")],
            Reason = "reconcile the payouts",
            Exposure = ["**"],
            ClientName = "claude-code",
            ClientLabel = _agent,
            Vault = VaultPath,
            Session = "session-one",
        };

        var released = await client.RequestSetAsync(set, Token);
        _channel.Answer = ApprovalAnswer.Denied;
        var refused = await client.RequestSetAsync(set with { Reason = "again" }, Token);

        Assert.Equal((AuditDecision.Granted, AuditDecision.Denied), (released!.Decision, refused!.Decision));
        var lines = Lines();
        Assert.Equal(3, lines.Count);
        Assert.Equal(lines[0].GetProperty("request").GetString(), lines[1].GetProperty("request").GetString());
        Assert.NotEqual(lines[0].GetProperty("request").GetString(), lines[2].GetProperty("request").GetString());
        Assert.Equal(IdsOf([_stripe, billing]), lines[2].GetProperty("items").EnumerateArray().Select(item => item.GetString()!));
    }

    [Fact]
    public async Task An_item_shown_but_never_released_has_no_last_use()
    {
        await using var owner = Serve();
        await using var client = await AttachedAsync(owner);

        await client.FindAsync(Search("stripe"), Token);
        await client.ListAsync(Listing(), Token);
        Assert.Equal(2, Lines().Count(line => line.TryGetProperty("shown", out _)));

        var item = _stripe with { Uuid = _vault.EntryUuid(_stripe) };
        Assert.Equal((null, null), (Activity().Use(item).LastUsed, Activity().Use(item, byItem: true).LastUsed));
        Assert.Empty(Activity().Access(item, byItem: true).Clients);

        await client.RequestAsync(Credential("password"), Token);
        Assert.Equal(1, Assert.Single(Activity().Access(item, byItem: true).Clients).Releases);
        Assert.Equal((_clock.GetUtcNow(), _clock.GetUtcNow()), (Activity().Use(item).LastUsed, Activity().Use(item, byItem: true).LastUsed));
    }

    /// <summary>The clocks of central Europe went back on 2026-10-25, between the lookups and the day they are folded.</summary>
    [Fact]
    public async Task Lookups_of_the_month_before_fold_to_how_many_items_they_showed_and_the_release_stays()
    {
        await using (var owner = Serve())
        {
            await using var client = await AttachedAsync(owner);
            await client.ListAsync(Listing(), Token);
            await client.FindAsync(Search("stripe"), Token);
            await client.RequestAsync(Credential("password"), Token);
            _clock.Advance(TimeSpan.FromDays(31));
            await client.ListAsync(Listing(), Token);
        }

        var before = RawLines();
        var key = new AuditCheckpointKey(RandomNumberGenerator.GetBytes(32), Identity.Key);

        // An hour into 20 November in summer time, 30 days after 20 October has ended in UTC, is still 19 November in UTC.
        var early = AuditCompaction.Compact(LogPath, key, 365, new DateTimeOffset(2026, 11, 20, 0, 30, 0, TimeSpan.FromHours(1)), "session-one");
        Assert.NotEqual(AuditCompactionOutcome.Compacted, early.Outcome);
        Assert.Equal(before, RawLines());

        var result = AuditCompaction.Compact(LogPath, key, 365, new DateTimeOffset(2026, 11, 20, 13, 0, 0, TimeSpan.FromHours(1)), "session-one");

        Assert.Equal((AuditCompactionOutcome.Compacted, 2, 0), (result.Outcome, result.Folded, result.Removed));
        var folded = Assert.Single(Lines(), line => line.TryGetProperty("summary", out _)).GetProperty("summary");
        Assert.Equal("2026-10-20", folded.GetProperty("day").GetString());
        Assert.Equal(
            [("find_access", 1, 1), ("list_entry_names", 1, 2)],
            folded.GetProperty("counts").EnumerateArray().Select(count => (count.GetProperty("tool").GetString()!, count.GetProperty("count").GetInt32(), count.GetProperty("shown").GetInt32())));
        Assert.Contains(before[2], RawLines());
        Assert.Contains(before[3], RawLines());

        var report = AuditChainVerifier.Verify(LogPath, checkpoints: key);
        Assert.Equal((AuditChainVerdict.Intact, AuditCompactionCheck.Verified), (report.Verdict, report.Compaction));
        Assert.Empty(report.Findings);
    }

    private EntryActivity Activity()
    {
        Assert.True(AuditReader.TryRead(LogPath, out var entries, out _, out var error), error);
        return EntryActivity.Build(entries, Identity.Key, ApproverActivity.None, [], _clock.GetUtcNow());
    }

    private void Add(EntryName name, string url = "", string username = _username) =>
        _vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Username = username, Password = _value, Url = url });

    private List<string> IdsOf(IEnumerable<EntryName> names) => [.. names.Select(name => _vault.EntryUuid(name)!)];

    private static List<string> ShownBy(JsonElement line) =>
        [.. line.GetProperty("shown").GetProperty("items").EnumerateArray().Select(item => item.GetString()!)];

    private NamesRequest Listing() => new(["work/**"]) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" };

    private FindRequest Search(string text) => new(["work/**"], text, null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = "session-one" };

    private CredentialRequest Credential(string field) => new()
    {
        Entry = "work/Stripe live",
        Field = field,
        Reason = "deploy billing to staging",
        Exposure = ["work/**"],
        ClientName = "claude-code",
        ClientLabel = _agent,
        Vault = VaultPath,
        Session = "session-one",
    };

    private string Text()
    {
        using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private string[] RawLines() => File.Exists(LogPath) ? Text().Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];

    private List<JsonElement> Lines() => [.. RawLines().Select(line => JsonElement.Parse(line))];

    private ServedOwner Serve() =>
        ServedOwner.Serve(new SessionAuthority(Identity, () => _lifetime, ServedOwner.VaultHandler(() => _vault, _gate, _rules, _clock), () => _log, clock: _clock));

    private async Task<ApproverClient> AttachedAsync(ServedOwner owner)
    {
        var client = await ApproverClient.TryConnectAsync(owner.PipeName, TimeSpan.FromSeconds(10), Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", "2.1.0", _agent) }, Token))?.Attached);
        return client;
    }
}
