using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// A program that is told no names, through the bridge and a vault's real owner: the person is asked about an item it names itself, and
/// nothing it reads before they allow it says whether that name is right.
/// </summary>
[Trait("Level", "Integration")]
public sealed class UnnamedProgramTests : IDisposable
{
    private const string _label = "claude-code";
    private const string _secret = "SENTINEL-UNNAMED-41f0";
    private static readonly string[] _ways = ["ask", "ask by id", "ask together", "ask a key", "ask keys together", "save", "change", "tag", "untag", "run", "run by id"];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-unnamed-").FullName;

    public enum Program
    {
        /// <summary>One another maker signed than the tool's it says.</summary>
        AnotherMakers,

        /// <summary>One nobody can say the maker of, under the name of a tool whose maker can be checked.</summary>
        NotProven,

        /// <summary>One without a name.</summary>
        NoName,

        /// <summary>The one the person means, whatever program uses its name.</summary>
        Chosen,
    }

    public static TheoryData<string> EachWayAChosenToolAsks() => [.. _ways, "ask an attachment", "run through a link", "ask through a link"];

    public static TheoryData<Program, string> EachWay()
    {
        TheoryData<Program, string> each = [];

        foreach (var program in Enum.GetValues<Program>().Where(program => program != Program.Chosen))
        {
            foreach (var way in _ways)
            {
                each.Add(program, way);
            }
        }

        return each;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>What isn't there, what it can't see, what is set to Never, what the person refuses, what they refused a moment ago and what they don't answer give one reply, and only what they can answer asks them; an item they allow is given that one time.</summary>
    [Theory]
    [MemberData(nameof(EachWay))]
    public async Task One_card_for_what_it_names_and_one_reply_for_the_rest(Program program, string way)
    {
        Assert.SkipWhen(program == Program.NotProven && Core.Clients.ToolMaker.CheckedHere(_label) is null, "no maker can be checked here");
        await using Owner owner = new(_directory, program, isTagged: way == "untag");
        await using var harness = new McpHarness(owner.PipeName, owner.VaultPath) { Label = program == Program.NoName ? null : _label };
        var client = await harness.StartAsync("--expose", "**");

        // An agent without a name runs nothing, whatever it names.
        var expected = program == Program.NoName && way.StartsWith("run", StringComparison.Ordinal) ? ToolText.RunOff
            : program == Program.NoName ? NothingGiven.Reason
            : $"{NothingGiven.Reason} {AgentAccess.NotRecognized(_label, program == Program.NotProven ? Core.Clients.MakerCheck.Unknown : Core.Clients.MakerCheck.Differs)}";
        var asksAnyway = way is "ask a key" or "save";

        foreach (var place in new[] { "missing", "hidden", "never" })
        {
            var refused = await CallAsync(client, owner, way, place);
            Assert.Equal((place, expected, expected == ToolText.RunOff), (place, TextOf(refused), refused.IsError));
            Assert.True(asksAnyway || owner.Cards == 0, $"a card for {place}");
        }

        owner.Cards = 0;
        Assert.Equal(expected, TextOf(await CallAsync(client, owner, way, "shown")));
        Assert.Equal(expected == ToolText.RunOff ? 0 : 1, owner.Cards);

        if (expected == ToolText.RunOff)
        {
            return;
        }

        Assert.Equal(expected, TextOf(await CallAsync(client, owner, way, "shown")));
        Assert.Equal(1, owner.Cards);

        owner.Clock.Advance(TimeSpan.FromMinutes(2));
        owner.Answer = ApprovalAnswer.TimedOut;
        Assert.Equal(expected, TextOf(await CallAsync(client, owner, way, "shown")));
        Assert.Equal(2, owner.Cards);

        owner.Clock.Advance(TimeSpan.FromMinutes(2));
        owner.Answer = ApprovalAnswer.ApprovedOnce;
        var allowed = await CallAsync(client, owner, way, "shown");
        Assert.False(allowed.IsError, TextOf(allowed));
        Assert.Equal((3, way.StartsWith("ask", StringComparison.Ordinal)), (owner.Cards, TextOf(allowed).Contains(_secret, StringComparison.Ordinal)));
    }

    /// <summary>To the person's own tool too, what isn't there, what its scope leaves out, what is set to Never and what the person denies are one reply, and only what they can answer asks. The person's own log says which it was, in words the bridge never has.</summary>
    [Theory]
    [MemberData(nameof(EachWayAChosenToolAsks))]
    public async Task The_persons_own_tool_is_told_the_same_of_what_is_off_never_missing_and_denied(string way)
    {
        await using Owner owner = new(_directory, Program.Chosen, isTagged: way == "untag");
        await using var harness = new McpHarness(owner.PipeName, owner.VaultPath) { Label = _label };
        var client = await harness.StartAsync("--expose", "**");
        List<(string Text, bool? IsError, int Cards)> replies = [];
        List<(string? Method, string Reason, string? By)> lines = [];
        List<string?> metas = [];

        foreach (var place in new[] { "missing", "hidden", "never" })
        {
            (owner.Cards, owner.Answer) = (0, ApprovalAnswer.Denied);
            var reply = await CallAsync(client, owner, way, place);
            replies.Add((TextOf(reply), reply.IsError, owner.Cards));
            lines.Add(owner.LastLine());
            metas.Add(reply.Meta?.ToJsonString());
            owner.Clock.Advance(TimeSpan.FromMinutes(10));
        }

        // A key or field nothing has is one the person may add, so that is put to them, and a hidden one with it.
        var asksAnyway = way is "ask a key" or "save";
        Assert.Equal(asksAnyway ? ("prompt", "person") : ("out-of-scope", "rule"), (lines[1].Method, lines[1].By));
        Assert.Contains(asksAnyway ? "exists and is hidden from this agent" : "this agent's own Scope leaves this out", lines[1].Reason, StringComparison.Ordinal);
        Assert.Equal(("blocked", "rule"), (lines[2].Method, lines[2].By));
        Assert.Contains("the person set ", lines[2].Reason, StringComparison.Ordinal);
        Assert.Contains(" to Never for this agent, for this item", lines[2].Reason, StringComparison.Ordinal);

        if (!asksAnyway)
        {
            Assert.Equal((way == "ask through a link" ? "unfillable" : "out-of-scope", null), (lines[0].Method, lines[0].By));
            Assert.DoesNotContain("Scope", lines[0].Reason, StringComparison.Ordinal);
        }

        Assert.All(lines.Skip(asksAnyway ? 1 : 0), line => Assert.DoesNotContain(line.Reason, harness.Transcript + harness.AuditText, StringComparison.Ordinal));
        Assert.DoesNotContain("own Scope leaves", harness.Transcript + harness.AuditText, StringComparison.Ordinal);
        Assert.DoesNotContain("the person set ", harness.Transcript + harness.AuditText, StringComparison.Ordinal);

        Assert.Equal(replies[0], replies[1]);
        Assert.Equal((NothingGiven.Reason, false), (replies[1].Text, replies[1].IsError));
        Assert.Equal((replies[1].Text, replies[1].IsError, 0), replies[2]);
        Assert.Equal(asksAnyway ? 1 : 0, replies[1].Cards);
        Assert.DoesNotContain(_secret, harness.Transcript, StringComparison.Ordinal);

        // A tag goes unasked for the person's own tool, so there is nothing to deny.
        if (way is not ("tag" or "untag"))
        {
            (owner.Cards, owner.Answer) = (0, ApprovalAnswer.Denied);
            var denied = await CallAsync(client, owner, way, "shown");
            Assert.Equal((replies[2].Text, replies[2].IsError, 1), (TextOf(denied), denied.IsError, owner.Cards));
            Assert.Equal(metas[2], denied.Meta?.ToJsonString());
            Assert.Equal("prompt", owner.LastLine().Method);
            owner.Clock.Advance(TimeSpan.FromMinutes(10));
        }

        owner.Answer = ApprovalAnswer.ApprovedOnce;
        var allowed = await CallAsync(client, owner, way, "shown");
        Assert.False(allowed.IsError, TextOf(allowed));
    }

    /// <summary>A run of a whole environment that went without a key says so to a program that is told no names, and doesn't name the key.</summary>
    [Fact]
    public async Task A_run_says_that_something_was_left_out_and_not_what()
    {
        await using Owner owner = new(_directory, Program.AnotherMakers, isTagged: false) { Answer = ApprovalAnswer.ApprovedOnce };
        owner.AddPrivateKey("shown", "SIGNING_KEY");
        await using var harness = new McpHarness(owner.PipeName, owner.VaultPath) { Label = _label };
        var client = await harness.StartAsync("--expose", "**");

        var ran = await client.CallToolAsync(ToolText.RunToolName, new Dictionary<string, object?> { ["command"] = Command, ["directory"] = _directory, ["project"] = "shown", ["environment"] = "dev", ["reason"] = "deploy the build" }, cancellationToken: Token);

        Assert.False(ran.IsError, TextOf(ran));
        Assert.DoesNotContain("SIGNING_KEY", TextOf(ran), StringComparison.Ordinal);
        Assert.Contains(ToolText.LeavesOut, TextOf(ran), StringComparison.Ordinal);
    }

    /// <summary>Of several vaults that name nothing to it, the program is told to say which one it means, whatever they hold; the one it names is asked, and so is the only one that left names out.</summary>
    [Fact]
    public async Task Of_several_vaults_only_the_owner_says_what_one_holds()
    {
        await using var harness = McpHarness.OfVaults("Personal", "Acme", "Shared");
        NamesReply unnamed = new(true, [], "it shows no names", false);
        NamesReply whole = new(true, [], string.Empty, true);
        (harness.OwnerOf("Personal").Names, harness.OwnerOf("Acme").Names, harness.OwnerOf("Shared").Names) = (unnamed, unnamed, whole);
        harness.OwnerOf("Personal").StartApproving();
        harness.OwnerOf("Acme").StartApproving();
        harness.OwnerOf("Shared").StartApproving();
        var client = await harness.StartAsync();

        Assert.Equal(ToolText.VaultAmbiguous(["Personal", "Acme"]), TextOf(await AskAsync(client, null)));
        Assert.Empty(harness.OwnerOf("Personal").Received);

        Assert.Contains(FakeApprover.Sentinel, TextOf(await AskAsync(client, "Acme")), StringComparison.Ordinal);
        Assert.Single(harness.OwnerOf("Acme").Received);

        harness.OwnerOf("Acme").Names = whole;
        Assert.Contains(FakeApprover.Sentinel, TextOf(await AskAsync(client, null)), StringComparison.Ordinal);
        Assert.Single(harness.OwnerOf("Personal").Received);

        static Task<CallToolResult> AskAsync(McpClient client, string? vault)
        {
            Dictionary<string, object?> asked = new() { ["ids"] = new[] { "env/dev/STRIPE_KEY#password" }, ["reason"] = "deploy" };

            if (vault is not null)
            {
                asked["vault"] = vault;
            }

            return client.CallToolAsync(ToolText.AskToolName, asked, cancellationToken: Token).AsTask();
        }
    }

    private async Task<CallToolResult> CallAsync(McpClient client, Owner owner, string way, string place)
    {
        var item = $"{place}/Login";
        var id = place == "missing" ? $"k2_{new string('0', EntryHandle.DigestLength)}" : EntryHandle.For(owner.NameOf(place));
        string[] keys = [$"kp://{place}/dev/API_KEY", $"kp://{place}/dev/API_URL"];
        Dictionary<string, object?> asked = way switch
        {
            "ask" => new() { ["ids"] = new[] { $"{item}#password" } },
            "ask by id" => new() { ["ids"] = new[] { $"{id}#password" } },
            "ask together" => new() { ["ids"] = new[] { $"{item}#username", $"{item}#password" } },
            "ask a key" => new() { ["ids"] = new[] { keys[0] } },
            "ask keys together" => new() { ["ids"] = keys },
            "save" => new() { ["item"] = item, ["field"] = "TOKEN", ["value"] = "a made-up token" },
            "change" => new() { ["id"] = item, ["do"] = "trash" },
            "tag" => new() { ["id"] = item, ["do"] = "needs-update" },
            "untag" => new() { ["id"] = item, ["do"] = "clear" },
            "ask an attachment" => new() { ["ids"] = new[] { $"{id}#attachment/notes.txt" } },
            "ask through a link" => new() { ["ids"] = new[] { $"{owner.LinkTo(place)}#password" } },
            "run through a link" => new() { ["command"] = Command, ["directory"] = _directory, ["env"] = new Dictionary<string, string> { ["LOGIN"] = $"{owner.LinkTo(place)}#password" } },
            "run" => new() { ["command"] = Command, ["directory"] = _directory, ["project"] = place, ["environment"] = "dev", ["keys"] = new[] { "API_KEY" } },
            _ => new() { ["command"] = Command, ["directory"] = _directory, ["env"] = new Dictionary<string, string> { ["LOGIN"] = $"{id}#password" } },
        };
        asked["reason"] = "deploy the build";
        var tool = way.Split(' ')[0] switch { "ask" => ToolText.AskToolName, "save" => ToolText.SaveToolName, "change" or "tag" or "untag" => ToolText.ChangeToolName, _ => ToolText.RunToolName };
        return await client.CallToolAsync(tool, asked, cancellationToken: Token);
    }

    private static string[] Command => [Reporter.Path, "--print", "ran"];

    private static string TextOf(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    /// <summary>A vault's owner as the desktop composes one, to which each connection is the program a test says.</summary>
    private sealed class Owner : IAsyncDisposable, IApprovalChannel
    {
        private readonly Vault _vault;
        private readonly OwnerLog _log;
        private readonly SessionLifetime _lifetime = new();
        private readonly SessionServer _server;
        private readonly ServedOwner _served;

        internal Owner(string directory, Program program, bool isTagged)
        {
            VaultPath = Path.Combine(directory, "vault.kdbx");
            _vault = ClaimedVault.Create(VaultPath, "an owner password");

            foreach (var place in new[] { "shown", "hidden", "never" })
            {
                EntryName login = new(place, "Login");
                _vault.AddEntry(new VaultEntry { GroupPath = login.GroupPath, Title = login.Title, Username = "octo", Password = _secret });

                if (isTagged)
                {
                    _vault.AddTag(login, ItemChangeRules.NeedsUpdateTag);
                }

                using MemoryStream file = new("a made-up file"u8.ToArray());
                _vault.AddAttachment(login, "notes.txt", file, out _);
                ProjectVariables.Set(_vault, place, "API_KEY", _secret);
                ProjectVariables.Set(_vault, place, "API_URL", "https://api.example");
            }

            foreach (var place in new[] { "shown", "hidden", "never", "missing" })
            {
                _vault.AddEntry(new VaultEntry { GroupPath = "links", Title = $"to {place}", Password = $"{{REF:P@I:{(place == "missing" ? new string('0', 32) : _vault.EntryUuid(new EntryName(place, "Login")))}}}" });
            }

            _vault.Save();
            _log = new OwnerLog(Path.Combine(directory, "home"));
            var who = program == Program.NoName ? Who.AllAgents : Who.Agent(_label);
            var identity = VaultIdentity.Of(directory, VaultPath);
            FakeAgentRules rules = new() { Rules = RulesFor(who) };
            _server = SessionServer.Build(new SessionServerOptions
            {
                Vault = identity,
                Lifetime = _lifetime,
                CurrentLifetime = () => _lifetime,
                UnlockedFor = asked => asked.IsLive ? _vault : null,
                Channel = this,
                Clock = Clock,
                Rules = rules,
                Audit = () => _log.Log,
                WriteEdit = (_, edit) =>
                {
                    edit(_vault);
                    _vault.Save();
                    return AgentSave.Saved;
                },
            });
            _served = ServedOwner.ServeTo(new Caller(program), _server.Authority);

            // Shown to the asker, and what is hidden or refused said of the items themselves.
            AgentRules RulesFor(Who asker)
            {
                var held = AgentRules.Defaults with { Agents = [new KnownAgent(_label) { Confirmed = AgentConfirmation.Yes, Maker = "anthropic", IsAnyProgram = program == Program.Chosen }] };
                held = held with { Sentences = LinkedAccess.Read(_vault, identity, held.Sentences).With(new AccessSentence("first", asker, AccessActions.Save, AccessPlace.Everywhere, null, AccessRule.Ask)) };
                held = held.Seeing(new SightSentence("shown", asker, AccessPlace.Everywhere, Sight.Shown));
                held = held with { Sentences = held.Sentences with { Reading = [new ReadingSentence("reading", asker, IsOn: true), new ReadingSentence("all-reading", Who.AllAgents, IsOn: true)] } };

                foreach (var name in _vault.ReadEntries().Select(entry => new EntryName(entry.GroupPath, entry.Title)))
                {
                    var uuid = _vault.EntryUuid(name)!;
                    AccessPlace itself = new() { Item = uuid, Vault = LinkedAccess.Read(_vault, identity, held.Sentences).Vault };

                    if (name.GroupPath.Contains("hidden", StringComparison.Ordinal))
                    {
                        held = held.Seeing(new SightSentence($"hidden-{uuid}", asker, itself, Sight.Unlisted));
                    }
                    else if (name.GroupPath.Contains("never", StringComparison.Ordinal))
                    {
                        held = held.Saying(AccessActions.Read | AccessActions.Use | AccessActions.Save | AccessActions.Replace | AccessActions.Edit, AccessRule.Block, itself, agent: asker.Name);
                    }
                }

                return held;
            }
        }

        internal string VaultPath { get; }

        internal string PipeName => _served.PipeName;

        internal ManualClock Clock { get; } = new();

        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        internal int Cards { get; set; }

        internal EntryName NameOf(string place) => new EntryName(place, "Login") is var name ? name with { Uuid = _vault.EntryUuid(name) } : name;

        /// <summary>What the person's log says last: how it was decided, why, and what settled it.</summary>
        internal (string? Method, string Reason, string? By) LastLine() =>
            _log.Lines().Last(written => written.GetProperty("decision").GetString() == "denied") is var line && line.TryGetProperty("decided", out var decided) ? (line.GetProperty("method").GetString(), line.GetProperty("reason").GetString()!, decided.GetProperty("by").GetString())
                : (line.GetProperty("method").GetString(), line.GetProperty("reason").GetString()!, null);

        internal string LinkTo(string place) => EntryHandle.For(new EntryName("links", $"to {place}") { Uuid = _vault.EntryUuid(new EntryName("links", $"to {place}")) });

        internal void AddPrivateKey(string place, string name)
        {
            _vault.CreateEntry(new VaultEntry { GroupPath = place, Title = "Signing" }, [new FieldWrite(name, "made up", Protect: true, FieldType.PrivateKey)], [$"env:{place}"]);
            _vault.Save();
        }

        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            Cards++;
            return ValueTask.FromResult(new CardAnswer(Answer) { Value = question.Ask.For == AskedFor.Add ? "typed" : null });
        }

        public async ValueTask DisposeAsync()
        {
            _lifetime.End();
            await _served.DisposeAsync();
            _server.Dispose();
            _lifetime.Dispose();
            _log.Dispose();
            _vault.Dispose();
        }
    }

    private sealed record Caller(Program Program) : IPipeCaller
    {
        public IPipeCaller Through(AttachRequest request) => this;

        public void SetCurrent() => PipeCaller.Current = new AuditCaller(900, "/usr/local/bin/keypaste", null, null)
        {
            Asker = Program == Program.AnotherMakers ? new AuditCaller(4001, "/opt/tool", CallerSignature.Valid, "ANOTHERTEAM") : new AuditCaller(4001, "/opt/tool", CallerSignature.Unknown, null),
        };
    }
}
