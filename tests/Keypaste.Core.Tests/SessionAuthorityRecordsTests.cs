using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Infrastructure;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The owner records every listing, credential and run request it answers, once, in its own home's log,
/// before the reply leaves, and refuses a release it cannot record (THREATS.md T-6). Over a real
/// pipe, so the line is shown to be written before the reply is read.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityRecordsTests : IDisposable
{
    private const string _stripe = "sk_live_RECORDS_SENTINEL_51c7";
    private const string _database = "postgres://records-sentinel@db/app";
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-records-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly List<string> _narration = [];
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private SessionLifetime? _lifetime = new("session-one");

    public SessionAuthorityRecordsTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            created.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "STRIPE_KEY", Password = _stripe });
            ProjectVariables.Set(created, "acme-api", "DATABASE_URL", _database);
            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        _log = new OwnerLog(_directory);
        _fixture.Rules.Rules = Sees;
    }

    private const string _agent = "billing-bot";

    /// <summary>What the test's agent may do: see every item and ask for each.</summary>
    private static AgentRules Sees { get; } = TestRules.Open;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Program => OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm";

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string VaultKey => VaultIdentity.Of(_directory, VaultPath).Key;

    public void Dispose()
    {
        _lifetime?.Dispose();
        _log.Dispose();
        _vault.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private CredentialRequest Credential(string session = "session-one", string? vault = null) => new()
    {
        Entry = "env/dev/STRIPE_KEY",
        Field = "password",
        Reason = "deploy billing to staging",
        Exposure = ["env/**"],
        ClientName = "claude-code",
        ClientVersion = "2.1.0",
        ClientLabel = "billing-bot",
        Vault = vault ?? VaultPath,
        Session = session,
    };

    private NamesRequest Listing(string session = "session-one") => new(["env/**"]) { ClientLabel = _agent, Vault = VaultPath, Session = session };

    private FindRequest Search(string? text = "STRIPE", string session = "session-one") =>
        new(["env/**"], text, null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = session };

    private RunRequest Run(string session = "session-one") => new()
    {
        Program = Program,
        Command = ["npm", "run", "migrate"],
        Directory = _directory,
        Project = "acme-api",
        Reason = "run the pending migration",
        Exposure = ["env/acme-api/**"],
        ClientName = "claude-code",
        ClientVersion = "2.1.0",
        ClientLabel = "billing-bot",
        Vault = VaultPath,
        Session = session,
    };

    /// <summary>
    /// A program that speaks the owner's pipe itself, with no bridge in front of it to write a line, is
    /// recorded by the owner composed as the app composes it, under the client
    /// it claims.
    /// </summary>
    [Fact]
    public async Task ARequestStraightToThePipeIsRecorded()
    {
        using var lifetime = new SessionLifetime();
        var channel = new FakeChannel { Answer = ApprovalAnswer.ApprovedOnce };
        var settings = new FakeAgentRules();

        await using (var owner = ServedOwner.Listen(new SessionServerOptions
        {
            Vault = VaultIdentity.Of(_directory, VaultPath),
            Lifetime = lifetime,
            CurrentLifetime = () => lifetime,
            UnlockedFor = asked => ReferenceEquals(asked, lifetime) && asked.IsLive ? _vault : null,
            Channel = channel,
            Rules = settings,
            Audit = () => _log.Log,
        }))
        {
            await using (var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token))
            {
                Assert.NotNull(client);
                var attached = await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("no-bridge", "0.1", "no-bridge") }, Token);
                Assert.True(attached?.Attached);

                var listing = await client.ListAsync(Listing(lifetime.Id) with { ClientLabel = "no-bridge" }, Token);
                var reply = await client.RequestAsync(Credential(lifetime.Id) with { ClientName = "no-bridge", ClientVersion = "0.1", ClientLabel = "no-bridge" }, Token);

                Assert.True(listing?.VaultUnlocked);
                Assert.Equal(_stripe, reply?.Value);
            }
        }

        var lines = _log.Lines();
        Assert.Equal(["list_entry_names", "request_credential"], lines.Select(line => line.GetProperty("tool").GetString()));
        Assert.All(lines, line =>
        {
            Assert.Equal("no-bridge", line.GetProperty("client").GetProperty("name").GetString());
            Assert.Equal("agent", line.GetProperty("actor").GetString());
            Assert.Equal("granted", line.GetProperty("decision").GetString());
            Assert.Equal(lifetime.Id, line.GetProperty("session").GetString());
            Assert.Equal(VaultKey, line.GetProperty("vault").GetString());
        });
        Assert.Equal("env/dev/STRIPE_KEY", lines[1].GetProperty("args").GetProperty("entry").GetString());
        Assert.DoesNotContain(_stripe, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>An agent that names itself and its label as keypaste names its own programs is recorded as an agent on every request it can make (T-10).</summary>
    [Theory]
    [InlineData("keypaste")]
    [InlineData("keypaste app")]
    [InlineData("keypaste run")]
    [InlineData("keypaste run --session")]
    [InlineData("keypaste agents")]
    [InlineData("keypaste hook zsh")]
    [InlineData("keypaste share")]
    [InlineData("keypaste-something")]
    [InlineData("terminal")]
    [InlineData("person")]
    public async Task An_agent_with_one_of_keypastes_names_is_recorded_as_an_agent(string name)
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await ConnectAsync(owner);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient(name, "1.0", name) }, Token))?.Attached);

        await client.ListAsync(Listing() with { ClientLabel = name }, Token);
        await client.FindAsync(Search() with { ClientLabel = name }, Token);
        await client.RequestAsync(Credential() with { ClientName = name, ClientLabel = name }, Token);
        await client.RequestSetAsync(LinkedSet() with { ClientName = name, ClientLabel = name }, Token);
        await client.ReleaseRunAsync(Run() with { ClientName = name, ClientLabel = name }, Token);
        await client.RequestValueAsync(new ValueRequest { Project = "acme-api", Stage = "dev", Variable = "NEW_KEY", Reason = "seed", Exposure = ["**"], ClientName = name, ClientLabel = name, Vault = VaultPath, Session = "session-one" }, Token);
        await client.SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"], ClientName = name, ClientLabel = name, Vault = VaultPath, Session = "session-one" }, Token);
        await client.ChangeItemAsync(new ItemChangeRequest { Entry = "work/github", Change = ItemChangeRules.MoveToRecycleBin, Reason = "unused", Exposure = ["**"], ClientName = name, ClientLabel = name, Vault = VaultPath, Session = "session-one" }, Token);

        var lines = _log.Lines();
        Assert.Equal(["find_access", "list_entry_names", "request_credential", "request_item_change", "request_linked_set", "request_save", "request_value", "run"], lines.Select(line => line.GetProperty("tool").GetString()).Distinct().Order(StringComparer.Ordinal));
        Assert.All(lines, line => Assert.Equal(("agent", name), (line.GetProperty("actor").GetString(), line.GetProperty("client").GetProperty("name").GetString())));
        Assert.True(AuditReader.TryRead(_log.Path, out var entries, out _, out var error), error);
        Assert.All(entries, entry => Assert.Equal(name, entry.Client));
    }

    /// <summary>A listing carries nothing of its own, so it is recorded under the client its connection attached as, counting what it named.</summary>
    /// <summary>Each line the owner writes for a connection names the program on it, which the client's own name cannot choose, and nothing is refused for it.</summary>
    [Fact]
    public async Task ALine_NamesTheProgramOnTheConnection()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        await using (var owner = StartOwner())
        await using (var client = await AttachedAsync(owner))
        {
            Assert.True((await client.ListAsync(Listing(), Token))?.Recorded);
            Assert.True((await client.RequestAsync(Credential(), Token))?.Recorded);
        }

        var lines = _log.Lines();
        Assert.Equal(2, lines.Count);

        foreach (var line in lines)
        {
            var caller = line.GetProperty("caller");
            Assert.Equal(Environment.ProcessId, caller.GetProperty("pid").GetInt32());
            Assert.Equal(PathIdentity.Canonical(Environment.ProcessPath!), PathIdentity.Canonical(caller.GetProperty("path").GetString()!), StringComparer.FromComparison(PathIdentity.Comparison));
        }
    }

    [Fact]
    public async Task AListing_IsRecordedUnderTheClientItsConnectionAttachedAs()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.ListAsync(Listing(), Token);

        Assert.True(reply?.Recorded);
        var line = Assert.Single(_log.Lines());
        Assert.Equal("list_entry_names", line.GetProperty("tool").GetString());
        Assert.Equal("claude-code", line.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal("2.1.0", line.GetProperty("client").GetProperty("version").GetString());
        Assert.Equal("billing-bot", line.GetProperty("client").GetProperty("label").GetString());
        Assert.Equal("granted", line.GetProperty("decision").GetString());
        Assert.Equal("exposure", line.GetProperty("method").GetString());
        Assert.Equal($"listed {reply!.Names.Count} item names", line.GetProperty("reason").GetString());
        Assert.Equal(["env/**"], line.GetProperty("exposure").EnumerateArray().Select(glob => glob.GetString()));
        Assert.Equal("session-one", line.GetProperty("session").GetString());
        Assert.Equal(VaultKey, line.GetProperty("vault").GetString());
    }

    /// <summary>
    /// A search reaches the vault through the owner the app composes, and its line
    /// is written before its reply is read, with what was searched for and how many items it named (T-6).
    /// </summary>
    [Fact]
    public async Task ASearchStraightToThePipe_IsAnsweredFromTheVault_AndRecordedFirst()
    {
        using var lifetime = new SessionLifetime();

        await using (var owner = ServedOwner.Listen(new SessionServerOptions
        {
            Vault = VaultIdentity.Of(_directory, VaultPath),
            Lifetime = lifetime,
            CurrentLifetime = () => lifetime,
            UnlockedFor = asked => ReferenceEquals(asked, lifetime) && asked.IsLive ? _vault : null,
            Channel = new FakeChannel(),
            Rules = new FakeAgentRules(),
            Audit = () => _log.Log,
        }))
        {
            await using (var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token))
            {
                Assert.NotNull(client);
                Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", "2.1.0", _agent) }, Token))?.Attached);

                var reply = await client.FindAsync(Search() with { Session = lifetime.Id }, Token);

                Assert.True(reply?.Recorded);
                var found = Assert.Single(reply!.Found);
                Assert.Equal(new EntryName("env/dev", "STRIPE_KEY"), found.Entry.Listing.Name);
                var line = Assert.Single(_log.Lines());
                Assert.Equal("find_access", line.GetProperty("tool").GetString());
                Assert.Equal("agent", line.GetProperty("actor").GetString());
                Assert.Equal(("granted", "found 1 item and linked 0 more"), (line.GetProperty("decision").GetString(), line.GetProperty("reason").GetString()));
                Assert.Equal("STRIPE", line.GetProperty("args").GetProperty("query").GetProperty("text").GetString());
                Assert.Equal(_agent, line.GetProperty("client").GetProperty("label").GetString());
                Assert.Equal(VaultKey, line.GetProperty("vault").GetString());
            }
        }

        Assert.DoesNotContain(_stripe, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A search refused at admission or as empty is recorded as refused, with the query it carried.</summary>
    [Fact]
    public async Task ARefusedSearch_IsRecordedWithItsQuery()
    {
        await using var owner = StartOwner();

        await using (var unattached = await ConnectAsync(owner))
        {
            await unattached.FindAsync(Search(), Token);
        }

        await using (var client = await AttachedAsync(owner))
        {
            var empty = await client.FindAsync(Search(text: null), Token);
            Assert.Equal((AuditMethod.InvalidRequest, true), (empty?.Refusal, empty?.Recorded));
        }

        var lines = _log.Lines();
        Assert.Equal(["no-session", "invalid-request"], lines.Select(line => line.GetProperty("method").GetString()));
        Assert.All(lines, line => Assert.Equal(("find_access", "denied"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString())));
        Assert.Equal("STRIPE", lines[0].GetProperty("args").GetProperty("query").GetProperty("text").GetString());
        Assert.All(lines, line => Assert.Equal("agent", line.GetProperty("actor").GetString()));
    }

    /// <summary>A person's yes is recorded before the reply is read, with what was asked and for how long, and never the value.</summary>
    [Fact]
    public async Task ACredentialGrant_IsRecordedBeforeItsReplyIsRead_WithoutItsValue()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.RequestAsync(Credential(), Token);
        var line = Assert.Single(_log.Lines());

        Assert.Equal(ApproverFixture.Sentinel, reply?.Value);
        Assert.True(reply!.Recorded);
        Assert.Equal("request_credential", line.GetProperty("tool").GetString());
        Assert.Equal("claude-code", line.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal("billing-bot", line.GetProperty("client").GetProperty("label").GetString());
        Assert.Equal("env/dev/STRIPE_KEY", line.GetProperty("args").GetProperty("entry").GetString());
        Assert.Equal("password", line.GetProperty("args").GetProperty("field").GetString());
        Assert.Equal("granted", line.GetProperty("decision").GetString());
        Assert.Equal("prompt", line.GetProperty("method").GetString());
        Assert.Equal("session-one", line.GetProperty("session").GetString());
        Assert.Equal(VaultKey, line.GetProperty("vault").GetString());
        Assert.DoesNotContain(ApproverFixture.Sentinel, _log.Text(), StringComparison.Ordinal);

        // Counted once the agent is given it, which its bridge asks about with the ID the reply gave.
        Assert.Empty(owner.Authority.Released);
        Assert.True((await client.HandOverAsync(HandingOver(reply), Token))?.Allowed);
        Assert.Single(owner.Authority.Released);
        Assert.Single(_log.Lines());
    }

    private HandOverRequest HandingOver(CredentialReply reply, string? id = null) => new(id ?? reply.HandOver!) { Vault = VaultPath, Session = "session-one" };

    /// <summary>A bridge may ask once, by the reply's own ID, on the connection the value came on and at once; anything else is no yes.</summary>
    [Theory]
    [InlineData("twice")]
    [InlineData("another ID")]
    [InlineData("another connection")]
    [InlineData("later")]
    [InlineData("after attaching again")]
    public async Task AHandOverThatIsNotThatReplys_IsRefused(string how)
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);
        await using var other = await AttachedAsync(owner);
        var reply = await client.RequestAsync(Credential(), Token);
        Assert.NotNull(reply?.HandOver);

        switch (how)
        {
            case "twice":
                Assert.True((await client.HandOverAsync(HandingOver(reply), Token))?.Allowed);
                break;
            case "later":
                _fixture.Clock.Advance(SessionAuthority.HandOverWithin + TimeSpan.FromSeconds(1));
                break;
            case "after attaching again":
                await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", null, _agent) }, Token);
                break;
        }

        var answer = await (how == "another connection" ? other : client).HandOverAsync(HandingOver(reply, how == "another ID" ? "0000000000000000" : null), Token);

        Assert.Equal((false, AuditMethod.NoSession, false), (answer!.Allowed, answer.Method, answer.Recorded));
        Assert.Equal(how == "twice" ? 1 : 0, owner.Authority.Released.Count);
    }

    /// <summary>A bridge from before this check would give the agent the value without asking again, so it is refused before anybody is asked, in words it shows.</summary>
    [Fact]
    public async Task ABridgeThatCannotAskAgain_IsGivenNothing_AndNobodyIsAsked()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await ConnectAsync(owner);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", null, _agent), HandsOver = false }, Token))?.Attached);

        var reply = await client.RequestAsync(Credential(), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest, null), (reply!.Decision, reply.Method, reply.Value));
        Assert.Contains("ask the person to restart this tool", reply.Reason, StringComparison.Ordinal);
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Single(_log.Lines());
    }

    /// <summary>1.1.1's bridge asks again about a value given alone and about no other, so it is given no set and no run, and still one value.</summary>
    [Fact]
    public async Task ABridgeThatAsksAgainAboutOneValueAlone_IsGivenNoSetAndNoRun_AndNobodyIsAsked()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(vaultSource: true);
        await using var client = await ConnectAsync(owner);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", null, _agent), HandsOverAll = false }, Token))?.Attached);

        var set = await client.RequestSetAsync(LinkedSet(), Token);
        var run = await client.ReleaseRunAsync(Run(), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (set!.Decision, set.Method));
        Assert.Equal((EnvOutcome.Invalid, AuditMethod.InvalidRequest), (run!.Set.Outcome, run.Method));
        Assert.All([set.Reason, run.Reason], reason => Assert.Contains("ask the person to restart this tool", reason, StringComparison.Ordinal));
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Equal(2, _log.Lines().Count);
        Assert.Equal(_stripe, (await client.RequestAsync(Credential(), Token))?.Value);
    }

    /// <summary>1.1.2's bridge prints the name of every variable it gives a command, so a tool keypaste doesn't recognize gets no whole environment through it, and still the keys it names.</summary>
    [Theory]
    [InlineData("a-new-tool", true)]
    [InlineData(null, true)]
    [InlineData(_agent, false)]
    public async Task ABridgeThatPrintsEachName_IsGivenNoWholeEnvironmentForAToolThatIsToldNone(string? label, bool isRefused)
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(vaultSource: true);
        await using var client = await ConnectAsync(owner);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", null, label), HidesNames = false }, Token))?.Attached);

        var whole = await client.ReleaseRunAsync(Run() with { ClientLabel = label }, Token);

        Assert.Equal(isRefused, whole!.Method == AuditMethod.InvalidRequest);
        Assert.Equal(isRefused, whole.Reason.Contains("ask the person to restart this tool", StringComparison.Ordinal));
        Assert.Equal((isRefused ? 0 : 1, isRefused), (_fixture.Channel.Asked, whole.Set.Variables.Count == 0));
        Assert.Equal(EnvOutcome.Resolved, (await client.ReleaseRunAsync(Run() with { ClientLabel = label, Keys = ["DATABASE_URL"] }, Token))!.Set.Outcome);
    }

    private SetRequest LinkedSet(string session = "session-one") => new()
    {
        Items = [new("env/dev/STRIPE_KEY", "password"), new("personal/bank", "username"), new("personal/bank", "password")],
        Reason = "reconcile the payouts",
        Exposure = ["**"],
        ClientName = "claude-code",
        ClientVersion = "2.1.0",
        ClientLabel = _agent,
        Vault = VaultPath,
        Session = session,
    };

    /// <summary>A released set is one line per field, each naming its item, field and place under one set id, written before the reply and holding no value.</summary>
    [Fact]
    public async Task AReleasedSet_IsRecordedAsOneLinePerField_UnderOneSetId()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.RequestSetAsync(LinkedSet(), Token);
        var lines = _log.Lines();

        Assert.Equal(AuditDecision.Granted, reply?.Decision);
        Assert.True(reply!.Recorded);
        Assert.Equal(3, reply.Fields.Count);
        Assert.Equal(3, lines.Count);
        Assert.All(lines, line =>
        {
            Assert.Equal("request_linked_set", line.GetProperty("tool").GetString());
            Assert.Equal("agent", line.GetProperty("actor").GetString());
            Assert.Equal(("granted", "prompt"), (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
            Assert.Equal(3, line.GetProperty("args").GetProperty("set").GetProperty("of").GetInt32());
            Assert.NotNull(line.GetProperty("args").GetProperty("item").GetString());
        });
        Assert.Single(lines.Select(line => line.GetProperty("args").GetProperty("set").GetProperty("id").GetString()).Distinct());
        Assert.Equal([1, 2, 3], lines.Select(line => line.GetProperty("args").GetProperty("set").GetProperty("position").GetInt32()));
        Assert.Equal(
            [("env/dev/STRIPE_KEY", "password"), ("personal/bank", "username"), ("personal/bank", "password")],
            lines.Select(line => (line.GetProperty("args").GetProperty("entry").GetString(), line.GetProperty("args").GetProperty("field").GetString())));
        Assert.Equal(
            ["[secret: the value]", "[text: the value]", "[secret: the value]"],
            lines.Select(line => line.GetProperty("reason").GetString()![line.GetProperty("reason").GetString()!.LastIndexOf('[')..]));
        Assert.DoesNotContain(ApproverFixture.Sentinel, _log.Text(), StringComparison.Ordinal);

        // Counted once the agent is given them, as one value is.
        Assert.Empty(owner.Authority.Released);
        Assert.True((await client.HandOverAsync(new HandOverRequest(reply.HandOver!) { Vault = VaultPath, Session = "session-one" }, Token))?.Allowed);
        Assert.Equal(3, owner.Authority.Released.Count);
        Assert.Equal(3, _log.Lines().Count);
    }

    /// <summary>A refused set is one line, naming how many fields it asked for and no place in it.</summary>
    [Fact]
    public async Task ARefusedSet_IsRecordedOnce()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.RequestSetAsync(LinkedSet(), Token);
        var line = Assert.Single(_log.Lines());

        Assert.Equal((AuditDecision.Denied, true), (reply?.Decision, reply?.Recorded));
        Assert.Equal(("request_linked_set", "denied", "prompt"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.Equal(3, line.GetProperty("args").GetProperty("set").GetProperty("of").GetInt32());
        Assert.False(line.GetProperty("args").GetProperty("set").TryGetProperty("position", out _));
        Assert.Equal(["env/dev/STRIPE_KEY", "personal/bank", "personal/bank"], line.GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Empty(owner.Authority.Released);
    }

    /// <summary>A set whose lines cannot be written is refused whole: no field leaves and no line is written for part of it (T-6).</summary>
    [Fact]
    public async Task ASetTheOwnerCannotRecord_IsRefusedWithNothingInIt()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        using (var held = new FileStream(_log.Path + ".lock", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var reply = await client.RequestSetAsync(LinkedSet(), Token);

            Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, false), (reply?.Decision, reply?.Method, reply?.Recorded));
            Assert.Empty(reply!.Fields);
            Assert.NotEmpty(held.Name);
        }

        Assert.Empty(_log.Lines());
        Assert.Empty(owner.Authority.Released);
        Assert.Contains("refused a set for billing-bot: the audit log could not be written, so nothing was sent", _narration);
    }

    /// <summary>A set withdrawn by a lock while the person is asked releases nothing, and is recorded as locked.</summary>
    [Fact]
    public async Task ALockWhileASetIsAsked_ReleasesNothing()
    {
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var asking = client.RequestSetAsync(LinkedSet(), Token).AsTask();
        await _fixture.Channel.Waiting.WaitAsync(_wait, Token);
        _lifetime!.End();
        var reply = await asking.WaitAsync(_wait, Token);
        var line = Assert.Single(_log.Lines());

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked), (reply?.Decision, reply?.Method));
        Assert.Empty(reply!.Fields);
        Assert.Equal("vault-locked", line.GetProperty("method").GetString());
        Assert.Equal(0, _fixture.Source.Reads);
    }

    /// <summary>A refusal says who refused it, and keeps no grant length.</summary>
    [Fact]
    public async Task APersonsRefusal_IsRecordedAsTheirs()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        var reply = await client.RequestAsync(Credential(), Token);
        var line = Assert.Single(_log.Lines());

        Assert.Equal(AuditDecision.Denied, reply?.Decision);
        Assert.True(reply!.Recorded);
        Assert.Equal("denied", line.GetProperty("decision").GetString());
        Assert.Equal("prompt", line.GetProperty("method").GetString());
        Assert.False(line.TryGetProperty("granted_seconds", out _));
    }

    /// <summary>
    /// A release nobody was asked about has the line as its only witness, so it says <c>allowed</c>,
    /// names the rule that released it, and keeps the agent's stated reason that nobody read (T-12).
    /// </summary>
    [Fact]
    public async Task AnAllowedRelease_IsRecordedAsAllowed()
    {
        using var automatic = new ApproverFixture();
        automatic.Rules.Rules = TestRules.Open.Letting(FieldType.Secret);
        await using var owner = StartOwner(automatic);
        await using var client = await AttachedAsync(owner);

        var reply = await client.RequestAsync(Credential(), Token);
        var line = Assert.Single(_log.Lines());

        Assert.Equal(AuditMethod.Allowed, reply?.Method);
        Assert.Equal(0, automatic.Channel.Asked);
        Assert.Equal("granted", line.GetProperty("decision").GetString());
        Assert.Equal("allowed", line.GetProperty("method").GetString());
        Assert.Equal("released without asking: the person set Read values to Without asking for all agents, for everything [secret: the value]", line.GetProperty("reason").GetString());
        Assert.NotNull(line.GetProperty("args").GetProperty("reason_sha256").GetString());
        Assert.DoesNotContain(ApproverFixture.Sentinel, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A request refused before it is considered is recorded too, under no session, against this vault only when it named it.</summary>
    [Fact]
    public async Task ARequestRefusedAtAdmission_IsRecordedUnderNoSession()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner();

        await using (var unattached = await ConnectAsync(owner))
        {
            await unattached.ListAsync(Listing(), Token);
            await unattached.RequestAsync(Credential(), Token);
            await unattached.ReleaseRunAsync(Run(), Token);
        }

        await using (var client = await AttachedAsync(owner))
        {
            await client.RequestAsync(Credential(vault: Path.Combine(_directory, "other.kdbx")), Token);
            _lifetime = null;
            await client.RequestAsync(Credential(), Token);
        }

        var lines = _log.Lines();
        Assert.Equal(
            ["list_entry_names", "request_credential", "run", "request_credential", "request_credential"],
            lines.Select(line => line.GetProperty("tool").GetString()));
        Assert.Equal(
            ["no-session", "no-session", "no-session", "no-session", "vault-locked"],
            lines.Select(line => line.GetProperty("method").GetString()));
        Assert.Equal(new[] { VaultKey, VaultKey, VaultKey, null, VaultKey }, lines.Select(line => line.TryGetProperty("vault", out var vault) ? vault.GetString() : null));
        Assert.All(lines, line =>
        {
            Assert.Equal("denied", line.GetProperty("decision").GetString());
            Assert.False(line.TryGetProperty("session", out _));
        });
        Assert.False(lines[0].GetProperty("client").TryGetProperty("name", out _));
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>A request the owner reads and cannot consider is recorded under the session it named.</summary>
    [Fact]
    public async Task AnInvalidRequest_IsRecordedAsInvalid()
    {
        await using var owner = StartOwner();
        await using var client = await AttachedAsync(owner);

        await client.RequestAsync(Credential() with { Reason = string.Empty }, Token);
        await client.ReleaseRunAsync(Run() with { Reason = string.Empty }, Token);

        var lines = _log.Lines();
        Assert.Equal(["invalid-request", "invalid-request"], lines.Select(line => line.GetProperty("method").GetString()));
        Assert.All(lines, line => Assert.Equal("session-one", line.GetProperty("session").GetString()));
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>An approved run is recorded before its values leave, naming its command, its hash and its entries, and never a value.</summary>
    [Fact]
    public async Task ARun_IsRecordedWithItsCommandAndEntries_BeforeItsValuesLeave()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(vaultSource: true);
        await using var client = await AttachedAsync(owner);

        var reply = await client.ReleaseRunAsync(Run(), Token);
        var line = Assert.Single(_log.Lines());

        Assert.Equal(EnvOutcome.Resolved, reply?.Set.Outcome);
        Assert.True(reply!.Recorded);
        Assert.Equal("run", line.GetProperty("tool").GetString());
        Assert.Equal("claude-code", line.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal("granted", line.GetProperty("decision").GetString());
        Assert.Equal("prompt", line.GetProperty("method").GetString());
        Assert.Equal("npm run migrate", line.GetProperty("command").GetString());
        Assert.Equal(AuditRecord.HashOf([Program, "run", "migrate"]), line.GetProperty("command_sha256").GetString());
        Assert.Equal(["env/acme-api/variables"], line.GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Equal([_vault.EntryUuid(new EntryName("env/acme-api", "variables"))], line.GetProperty("items").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("session-one", line.GetProperty("session").GetString());
        Assert.DoesNotContain(_database, _log.Text(), StringComparison.Ordinal);

        // Counted once the command is about to start, which its bridge asks about with the ID the reply gave.
        Assert.Empty(owner.Authority.Released);
        Assert.True((await client.HandOverAsync(new HandOverRequest(reply.HandOver!) { Vault = VaultPath, Session = "session-one" }, Token))?.Allowed);
        Assert.Single(owner.Authority.Released);
        Assert.Contains(_narration, said => said.StartsWith("released 1 variable(s) to billing-bot", StringComparison.Ordinal));
    }

    /// <summary>
    /// A release the owner cannot record is not made: an Automatic release, which no person witnesses,
    /// the listing, and a run each come back with nothing in them, say they were not recorded, and leave
    /// the ledger as it was (T-6).
    /// </summary>
    /// <remarks>
    /// The failure is provoked by holding the log's sidecar lock, which is how <c>AuditLog</c>
    /// serialises writers; it also asserts the lock was contended, so a rename fails rather than passes.
    /// </remarks>
    [Fact]
    public async Task AReleaseTheOwnerCannotRecord_IsRefusedWithNothingInIt()
    {
        using var policed = new ApproverFixture();
        policed.Rules.Rules = Sees.Letting(FieldType.Secret);
        policed.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(policed);
        await using var client = await AttachedAsync(owner);
        await using var running = StartOwner(policed, vaultSource: true);
        await using var runner = await AttachedAsync(running);

        using (var held = new FileStream(_log.Path + ".lock", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var credential = await client.RequestAsync(Credential(), Token);
            var listing = await client.ListAsync(Listing(), Token);
            var run = await runner.ReleaseRunAsync(Run(), Token);
            var search = await client.FindAsync(Search(), Token);

            Assert.Equal(AuditDecision.Denied, credential?.Decision);
            Assert.Equal(AuditMethod.Failed, credential!.Method);
            Assert.Null(credential.Value);
            Assert.False(credential.Recorded);
            Assert.Equal(1, policed.Source.Reads);

            Assert.Empty(listing!.Names);
            Assert.False(listing.Recorded);

            Assert.Empty(search!.Found);
            Assert.Equal((false, AuditMethod.Failed, false), (search.VaultUnlocked, search.Refusal, search.Recorded));

            Assert.NotEqual(EnvOutcome.Resolved, run?.Set.Outcome);
            Assert.Empty(run!.Set.Variables);
            Assert.False(run.Recorded);
            Assert.NotEmpty(held.Name);
        }

        Assert.Empty(_log.Lines());
        Assert.Empty(owner.Authority.Released);
        Assert.Empty(running.Authority.Released);
        Assert.Contains("refused env/dev/STRIPE_KEY for billing-bot: the audit log could not be written, so nothing was sent", _narration);
        Assert.Contains("refused a run for billing-bot: the audit log could not be written, so nothing was sent", _narration);
    }

    /// <summary>
    /// A lock or a reload that comes once the release is in the log, and before its reply is written, sends none of the value: the log says
    /// so under the same request, and the release isn't counted as one.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AWithdrawalAfterTheLine_SendsNothing_AndTheLogSaysSo(bool reload, bool attachment)
    {
        var item = new EntryName("env/dev", "STRIPE_KEY");
        var file = Encoding.UTF8.GetBytes("file-" + _stripe);
        Assert.True(_vault.AddAttachment(item, "key.pem", new MemoryStream(file), out _));
        _vault.Save();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        WithdrawOnceRecorded(reload);
        await using var owner = StartOwner(vaultSource: true);
        var frame = await SentAsync(owner, ApproverProtocol.Encode(attachment ? Credential() with { Field = CredentialFields.Attachment, Attachment = "key.pem" } : Credential()));

        var sent = Encoding.UTF8.GetString(frame);
        Assert.DoesNotContain(_stripe, sent, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(file), sent, StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(frame, out CredentialReply? reply));
        var method = reload ? AuditMethod.VaultChanged : AuditMethod.VaultLocked;
        Assert.Equal((AuditDecision.Denied, method, true, null), (reply.Decision, reply.Method, reply.Recorded, reply.Value));

        var lines = _log.Lines();
        Assert.Equal(["granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Contains("before this was sent", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(lines[0].GetProperty("request").GetString(), lines[1].GetProperty("request").GetString());
        Assert.Equal(lines[0].GetProperty("args").GetProperty("entry").GetString(), lines[1].GetProperty("args").GetProperty("entry").GetString());
        Assert.Empty(owner.Authority.Released);
    }

    /// <summary>A set stopped once its lines are written sends none of its values, and one line denies all of it under the same request and set.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWithdrawalAfterASetsLines_SendsNoneOfIt_AndOneLineSaysSo(bool reload)
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.True(_vault.SetFields(new EntryName("env/dev", "STRIPE_KEY"), [new FieldWrite("DATABASE_URL", _database)]));
        _vault.Save();
        WithdrawOnceRecorded(reload);
        await using var owner = StartOwner(vaultSource: true);

        var frame = await SentAsync(owner, ApproverProtocol.Encode(LinkedSet() with { Items = [new("env/dev/STRIPE_KEY", "password"), new("env/dev/STRIPE_KEY", "DATABASE_URL")] }));

        var sent = Encoding.UTF8.GetString(frame);
        Assert.DoesNotContain(_stripe, sent, StringComparison.Ordinal);
        Assert.DoesNotContain(_database, sent, StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(frame, out SetReply? reply));
        Assert.Equal((AuditDecision.Denied, reload ? AuditMethod.VaultChanged : AuditMethod.VaultLocked, true), (reply.Decision, reply.Method, reply.Recorded));

        var lines = _log.Lines();
        Assert.Equal(["granted", "granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Contains("before this was sent", lines[2].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Single(lines.Select(line => line.GetProperty("request").GetString()).Distinct());
        Assert.Single(lines.Select(line => line.GetProperty("args").GetProperty("set").GetProperty("id").GetString()).Distinct());
        Assert.Equal(["env/dev/STRIPE_KEY", "env/dev/STRIPE_KEY"], lines[2].GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Empty(owner.Authority.Released);
        Assert.True(AuditReader.TryRead(_log.Path, out var entries, out _, out var error), error);
        Assert.Equal([entries[0].Request], StoppedReads.In(entries));
    }

    /// <summary>A run stopped once its line is written sends none of its values, and the second line names the same command and items.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWithdrawalAfterARunsLine_SendsNothing_AndTheLogSaysSo(bool reload)
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        WithdrawOnceRecorded(reload);
        await using var owner = StartOwner(vaultSource: true);

        var frame = await SentAsync(owner, ApproverProtocol.Encode(Run()));

        Assert.DoesNotContain(_database, Encoding.UTF8.GetString(frame), StringComparison.Ordinal);
        Assert.True(ApproverProtocol.TryDecode(frame, out RunReply? reply));
        Assert.Equal((reload ? EnvOutcome.ChangedOnDisk : EnvOutcome.Locked, reload ? AuditMethod.VaultChanged : AuditMethod.VaultLocked, true), (reply.Set.Outcome, reply.Method, reply.Recorded));

        var lines = _log.Lines();
        Assert.Equal(["granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Contains("before this was sent", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.All(["request", "command", "command_sha256"], name => Assert.Equal(lines[0].GetProperty(name).GetString(), lines[1].GetProperty(name).GetString()));
        Assert.Equal(["env/acme-api/variables"], lines[1].GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Empty(owner.Authority.Released);
        Assert.True(AuditReader.TryRead(_log.Path, out var entries, out _, out var error), error);
        Assert.Equal([entries[0].Request], StoppedReads.In(entries));
    }

    /// <summary>Ends the unlock, or withdraws what waits on it as a reload does, as the next line reaches the log.</summary>
    private void WithdrawOnceRecorded(bool reload)
    {
        var lifetime = _lifetime!;
        _log.Log.AppendFinished += Withdraw;

        void Withdraw(string? failure)
        {
            _log.Log.AppendFinished -= Withdraw;

            if (reload)
            {
                lifetime.Withdraw();
            }
            else
            {
                lifetime.End();
            }
        }
    }

    /// <summary>The bytes an owner sends back for one request.</summary>
    private async Task<byte[]> SentAsync(ServedOwner owner, byte[] request)
    {
        await using var pipe = new NamedPipeClientStream(".", owner.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(Token);
        using var framer = new MessageFramer(pipe, ownsStream: false);
        await framer.WriteAsync(ApproverProtocol.Encode(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", null, _agent) }), Token);
        Assert.NotNull(await framer.ReadAsync(Token));

        await framer.WriteAsync(request, Token);
        byte[]? frame;

        do
        {
            frame = await framer.ReadAsync(ApproverWire.MaximumAttachmentReplyFrameBytes, Token);
            Assert.NotNull(frame);
        }
        while (ApproverProtocol.TryDecodeWaiting(frame, out _));

        return frame;
    }

    /// <summary>
    /// An owner whose log will not open refuses a credential, a listing and a run
    /// at once, before anybody is asked, each reply saying it was not recorded (T-6).
    /// </summary>
    [Fact]
    public async Task AnOwnerWhoseLogWillNotOpen_RefusesEveryRequest_BeforeAnybodyIsAsked()
    {
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        await using var owner = StartOwner(audit: () => null);
        await using var client = await AttachedAsync(owner);

        var credential = await client.RequestAsync(Credential(), Token);
        var listing = await client.ListAsync(Listing(), Token);
        var run = await client.ReleaseRunAsync(Run(), Token);
        var search = await client.FindAsync(Search(), Token);

        Assert.Equal(0, _fixture.Channel.Asked);

        Assert.NotNull(search);
        Assert.Equal((AuditMethod.Failed, false, "the audit log could not be opened"), (search.Refusal, search.Recorded, search.Reason));
        Assert.Empty(search.Found);

        Assert.NotNull(credential);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, false), (credential.Decision, credential.Method, credential.Recorded));
        Assert.Null(credential.Value);

        Assert.NotNull(listing);
        Assert.Equal(AuditMethod.Failed, listing.Refusal);
        Assert.False(listing.Recorded);
        Assert.Empty(listing.Names);

        Assert.NotNull(run);
        Assert.Equal((EnvOutcome.Unreadable, AuditMethod.Failed, false), (run.Set.Outcome, run.Method, run.Recorded));
        Assert.Empty(run.Set.Variables);

        Assert.All([credential.Reason, listing.Reason, run.Reason], reason => Assert.Equal("the audit log could not be opened", reason));
        Assert.Empty(owner.Authority.Released);
    }

    /// <summary>
    /// A failure while the owner decides is answered as a failure and recorded, rather than dropping the connection unrecorded
    /// (law 7), and the exception is told to the owner's <see cref="SessionAuthority.Unexpected"/>, which the app reports.
    /// </summary>
    [Fact]
    public async Task AFailureWhileDeciding_IsRecordedAsFailed_AndToldAsUnexpected()
    {
        var told = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Source.During = () => throw new InvalidOperationException("the disk went away");
        await using var owner = StartOwner(unexpected: told.Enqueue);
        await using var client = await AttachedAsync(owner);

        var reply = await client.RequestAsync(Credential(), Token);
        var line = Assert.Single(_log.Lines());

        Assert.Equal(AuditMethod.Failed, reply?.Method);
        Assert.Null(reply!.Value);
        Assert.True(reply.Recorded);
        Assert.Equal("failed", line.GetProperty("method").GetString());
        Assert.Equal("the request could not be completed", line.GetProperty("reason").GetString());
        Assert.IsType<InvalidOperationException>(Assert.Single(told));
    }

    /// <summary>A refusal a rule makes, here a person's denial, is no unexpected exception and tells nothing.</summary>
    [Fact]
    public async Task ADenial_TellsNothingUnexpected()
    {
        var told = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        _fixture.Channel.Answer = ApprovalAnswer.Denied;
        await using var owner = StartOwner(unexpected: told.Enqueue);
        await using var client = await AttachedAsync(owner);

        var reply = await client.RequestAsync(Credential(), Token);

        Assert.Equal(AuditDecision.Denied, reply?.Decision);
        Assert.Empty(told);
    }

    /// <summary>A peer that hangs up while the person is being asked leaves one line, cancelled, though nobody reads its reply.</summary>
    [Fact]
    public async Task APeerThatHangsUpWhileAsked_IsRecordedOnceAsCancelled()
    {
        _fixture.Channel.Hold = true;
        await using var owner = StartOwner();

        await using (var pipe = new NamedPipeClientStream(".", owner.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await pipe.ConnectAsync(Token);
            using var framer = new MessageFramer(pipe, ownsStream: false);

            await framer.WriteAsync(ApproverProtocol.Encode(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", null, _agent) }), Token);
            Assert.True(ApproverProtocol.TryDecode(await framer.ReadAsync(Token) ?? [], out AttachReply? attached));
            Assert.True(attached.Attached);

            await framer.WriteAsync(ApproverProtocol.Encode(Credential()), Token);
            await _fixture.Channel.Waiting.WaitAsync(_wait, Token);
        }

        var line = await Until(() => _log.Lines() is [var only] ? only : (JsonElement?)null);
        Assert.Equal("cancelled", line.GetProperty("method").GetString());
        Assert.Equal("session-one", line.GetProperty("session").GetString());
        Assert.True(_fixture.Channel.Withdrawn);
        Assert.Single(_log.Lines());
    }

    private static async Task<JsonElement> Until(Func<JsonElement?> read)
    {
        JsonElement? found = null;
        await Eventually.HoldsAsync(() => (found = read()) is not null, _wait, "the owner recorded nothing");
        return found!.Value;
    }

    private static async Task<ApproverClient> ConnectAsync(ServedOwner owner)
    {
        var client = await ApproverClient.TryConnectAsync(owner.PipeName, _wait, Token);
        Assert.NotNull(client);
        return client;
    }

    private async Task<ApproverClient> AttachedAsync(ServedOwner owner)
    {
        var client = await ConnectAsync(owner);
        Assert.True((await client.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("claude-code", "2.1.0", "billing-bot") }, Token))?.Attached);
        return client;
    }

    /// <summary>An owner of the test's vault on its own pipe, recording in the test's log unless told otherwise.</summary>
    private ServedOwner StartOwner(
        ApproverFixture? fixture = null,
        Func<AuditLog?>? audit = null,
        Action<Exception>? unexpected = null,
        bool vaultSource = false)
    {
        var used = fixture ?? _fixture;
        var authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            vaultSource ? ServedOwner.VaultHandler(() => _vault, used.Gate, used.Rules, used.Clock) : used.Handler,
            audit ?? (() => _log.Log),
            new SessionEnvironments(
                used.Gate,
                lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null,
                used.Clock,
                Narrate: _narration.Add),
            clock: used.Clock)
        {
            Unexpected = unexpected,
        };

        return ServedOwner.Serve(authority);
    }
}
