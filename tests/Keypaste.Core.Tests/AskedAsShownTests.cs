using Keypaste.Core.Activity;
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
/// A yes covers what the card showed and nothing else: what it says of a key is the vault's own, every value a yes gives is on it, and
/// anything that is otherwise once the person answers is asked about again or refused. A real vault through the owner's authority.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AskedAsShownTests : IDisposable
{
    private const string _agent = "claude-code";
    private static readonly EntryName _github = new("work", "github");
    private static readonly EntryName _database = new("work", "database");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-as-shown-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;
    private readonly AuditReleases _released = new();

    public AskedAsShownTests()
    {
        _vault = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "octocat", Password = "SENTINEL-GITHUB", Expires = _clock.GetUtcNow().AddDays(2) });
        Assert.True(_vault.AddTag(_github, "env:shop:dev"));
        Assert.True(_vault.AddTag(_github, "env:shop:prod"));
        _vault.AddEntry(new VaultEntry { GroupPath = _database.GroupPath, Title = _database.Title, Username = "admin", Password = "SENTINEL-DATABASE" });
        Assert.True(_vault.SetFields(_database, [new FieldWrite("Address", "postgres://{USERNAME}:{PASSWORD}@db", Type: FieldType.Text)]));

        foreach (var account in new[] { "alice", "bob" })
        {
            _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = account, Password = $"SENTINEL-{account}" });
        }

        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        Func<SessionLifetime, Vault?> unlocked = lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null;
        AgentSave Write(SessionLifetime lifetime, Func<Vault, bool> apply) => OwnersWrite.To(_vault, apply);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules)
            {
                ExpiryReminderDays = () => 3,
                ReleasedBefore = () => _released,
            },
            () => _log.Log,
            new SessionEnvironments(_gate, unlocked, _clock),
            clock: _clock,
            changer: new SessionItemChanger(_gate, unlocked, Write, _clock, narrate: null));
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
    public async Task What_a_card_says_of_a_key_is_what_the_vault_holds()
    {
        Assert.Equal("SENTINEL-GITHUB", (await ReadAsync("work/github")).Value);

        var ask = _channel.LastAsk!;
        var key = Assert.Single(ask.Keys);
        Assert.Equal((_vault.EntryUuid(_github), "github", "work", "password"), (key.Item, key.Title, key.Where, key.Name));
        Assert.Equal((RequestSubject.OfField("password"), new RuledType(FieldType.Secret)), (key.Field, key.Kind));
        Assert.Equal(_vault.Find(_github)!.Expires, key.Expires);
        Assert.Equal((Who.Agent(_agent), 3), (ask.Who, ask.ExpiryReminderDays));
    }

    /// <summary>A vault that can't be saved keeps no answer, so its card is told to offer this time's yes alone, and that yes still gives the value.</summary>
    [Fact]
    public async Task In_a_read_only_vault_a_yes_is_for_this_time_alone()
    {
        using (ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath))
        {
            Assert.Equal("SENTINEL-GITHUB", (await ReadAsync("work/github")).Value);
            Assert.False(_channel.Questions[^1].CanKeep);
        }

        await ReadAsync("work/github");
        Assert.True(_channel.Questions[^1].CanKeep);
    }

    /// <summary>An item in several environments says so, above all where a change reaches all of them.</summary>
    [Theory]
    [InlineData(ItemChangeRules.MoveToRecycleBin, AskedFor.Trash)]
    [InlineData(ItemChangeRules.MarkExpired, AskedFor.Expire)]
    public async Task A_change_names_every_environment_its_item_is_in_and_whether_it_holds_one_secret(string change, AskedFor asked)
    {
        await ChangeAsync("work/github", change);

        var key = Assert.Single(_channel.LastAsk!.Keys);
        Assert.Equal(asked, _channel.LastAsk.For);
        Assert.Equal([("shop", "dev"), ("shop", "prod")], key.Elsewhere.Select(place => (place.Project!, place.Environment!)).Order());
        Assert.True(key.IsOnlySecret);

        Assert.True(_vault.SetFields(_database, [new FieldWrite("Second", "another", Type: FieldType.Secret)]));
        _vault.Save();
        await ChangeAsync("work/database", change);
        Assert.False(Assert.Single(_channel.LastAsk!.Keys).IsOnlySecret);
        Assert.Empty(_channel.LastAsk.Keys[0].Elsewhere);
    }

    /// <summary>A value KeePass fills into another is given with it, so it is on the card.</summary>
    [Fact]
    public async Task A_value_that_another_fills_in_is_on_the_card_too()
    {
        _rules.Rules = TestRules.Open.Saying(FieldType.Text, AccessRule.Ask);

        var reply = await ReadAsync("work/database", "Address");

        Assert.Equal("postgres://admin:SENTINEL-DATABASE@db", reply.Value);
        Assert.Equal(["Address", "username", "password"], _channel.LastAsk!.Keys.Select(key => key.Name));
    }

    [Theory]
    [InlineData("read")]
    [InlineData("change")]
    public async Task A_never_set_while_the_card_is_open_wins(string request)
    {
        var item = _vault.EntryUuid(_github);
        _channel.WhileAsking = () => _rules.Rules = _rules.Rules.SayingIn(_vault, request == "read" ? AccessActions.Read : AccessActions.Edit, AccessRule.Block, new AccessPlace { Item = item });

        var method = request == "read" ? (await ReadAsync("work/github")).Method : (await ChangeAsync("work/github", ItemChangeRules.MoveToRecycleBin)).Method;

        Assert.Equal(NothingGiven.Method, method);
        Assert.Equal(1, _channel.Asked);
        Assert.NotNull(_vault.Find(_github));
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("decision").GetString() == "granted");
    }

    [Theory]
    [InlineData("read")]
    [InlineData("change")]
    public async Task An_item_that_changed_while_the_card_was_open_is_asked_about_again(string request)
    {
        _channel.WhileAsking = () =>
        {
            _channel.WhileAsking = null;
            Assert.True(_vault.UpdateEntry(_github, new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "octocat", Password = "SENTINEL-NEWER" }));
            _vault.Save();
        };

        var decision = request == "read" ? (await ReadAsync("work/github")).Decision : (await ChangeAsync("work/github", ItemChangeRules.MoveToRecycleBin)).Decision;

        Assert.Equal(AuditDecision.Granted, decision);
        Assert.Equal(2, _channel.Asked);
    }

    /// <summary>Two items of one name in one folder differ by nothing but when each was last used, so the card has that.</summary>
    [Fact]
    public async Task A_pick_tells_its_items_apart_by_their_last_use_and_gives_only_the_one_picked()
    {
        var (alice, bob) = (Uuid("alice"), Uuid("bob"));
        _released.SharedByItem[bob] = _clock.GetUtcNow().AddDays(-1);
        _channel.Pick = ask => ask.Keys.Single(key => key.Item == bob);

        var reply = await ReadAsync("services/Mail");

        Assert.Equal((AskedFor.PickToRead, "SENTINEL-bob"), (Assert.Single(_channel.Questions).Ask.For, reply.Value));
        Assert.Equal([null, _clock.GetUtcNow().AddDays(-1)], new[] { alice, bob }.Select(item => _channel.LastAsk!.Keys.Single(key => key.Item == item).LastUsed));
        Assert.All(_channel.LastAsk!.Keys, key => Assert.Equal(RequestSubject.OfField("password"), key.Field));

        _channel.Pick = _ => null;
        Assert.Null((await ReadAsync("services/Mail")).Value);
    }

    [Fact]
    public async Task An_item_set_to_never_while_the_person_picks_it_is_not_read()
    {
        var bob = Uuid("bob");
        _channel.Pick = ask => ask.Keys.Single(key => key.Item == bob);
        _channel.WhileAsking = () =>
        {
            _channel.WhileAsking = null;
            _channel.Pick = _ => null;
            _channel.Answer = ApprovalAnswer.Denied;
            _rules.Rules = _rules.Rules.SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Item = bob });
        };

        var reply = await ReadAsync("services/Mail");

        Assert.Equal((AuditDecision.Denied, null), (reply.Decision, reply.Value));
    }

    /// <summary>A command in an environment that holds no key gets nothing, so the person isn't asked.</summary>
    [Fact]
    public async Task A_run_with_no_keys_never_reaches_the_card()
    {
        ProjectVariables.Set(_vault, "empty", "GONE", "x");
        _vault.RemoveEntry(ProjectVariables.Home("empty", "dev"));
        _vault.Save();

        var connection = $"conn-{Guid.NewGuid():N}";
        var session = await AttachedAsync(connection);
        var reply = await _authority.ReleaseRunAsync(
            new RunRequest { Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm", Command = ["npm", "test"], Directory = _directory, Project = "empty", Reason = "test", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = _agent, Vault = VaultPath, Session = session },
            connection,
            Token);

        Assert.NotEqual(AuditMethod.Prompt, reply.Method);
        Assert.Empty(_channel.Questions);
    }

    private string Uuid(string username) => _vault.ReadEntries().Single(entry => entry.Username == username).Uuid!;

    private async Task<string> AttachedAsync(string connection)
    {
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        return attached.Session!;
    }

    private async Task<CredentialReply> ReadAsync(string entry, string field = "password")
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var session = await AttachedAsync(connection);

        return await _authority.RequestAsync(
            new CredentialRequest { Entry = entry, Field = field, Reason = "deploy", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = _agent, Vault = VaultPath, Session = session },
            connection,
            Token);
    }

    private async Task<ItemChangeReply> ChangeAsync(string entry, string change)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var session = await AttachedAsync(connection);

        return await _authority.ChangeItemAsync(
            new ItemChangeRequest { Entry = entry, Change = change, Reason = "tidy", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = _agent, Vault = VaultPath, Session = session },
            connection,
            Token);
    }
}
