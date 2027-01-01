using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Clients;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What is set for a connected tool holds for that tool, and not for whatever program uses its name.</summary>
[Trait("Level", "Integration")]
public sealed class AskingAgentTests : IDisposable
{
    private const string _password = "an owner password";
    private const string _agent = "claude-code";
    private const string _uncheckable = "gemini-cli";
    private const string _anthropic = "Q6L2SF6YDW";
    private const string _value = "SENTINEL-ASKING";

    private static readonly InputPeer _run = new(4001, 17, null);
    private static readonly InputPeer _otherRun = new(4002, 18, null);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-asking-agent-").FullName;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
    private readonly HashSet<InputPeer> _ended = [];
    private AgentRuns _runs;
    private SessionLifetime _lifetime = null!;
    private SessionServer _server = null!;
    private SealedAgentRules _rules = null!;

    public AskingAgentTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _password);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "GitHub", Username = "octo", Password = _value });
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "Old", Username = "octo", Password = "made up" });
        _vault.AddEntry(new VaultEntry { GroupPath = "home", Title = "Bank", Username = "me", Password = "SENTINEL-NEVER" });
        ProjectVariables.Set(_vault, "acme", "API_KEY", _value);
        _vault.Save();
        _log = new OwnerLog(_directory);
        _runs = NewProcess();
        Unlock();
    }

    /// <summary>Who asks, as a row of the table of who gets what.</summary>
    public enum Asker
    {
        /// <summary>The maker's own program, of a tool confirmed as that maker's.</summary>
        ItsMakers,

        /// <summary>The run a tool without a maker was confirmed in.</summary>
        ItsRun,

        /// <summary>Another run of it.</summary>
        AnotherRun,

        /// <summary>Any program, where the person chose that.</summary>
        AnyProgram,

        /// <summary>A program of nobody's known making, where the person chose any program and the maker's check says it is another's.</summary>
        AnyButDiffers,

        /// <summary>A program under the name of a tool the person said isn't theirs.</summary>
        NotTheirs,

        /// <summary>A program another maker signed.</summary>
        Differs,

        /// <summary>A program whose maker nothing says, under the name of a tool confirmed as its maker's.</summary>
        UnknownMaker,

        /// <summary>A program that gives no name.</summary>
        NoName,

        /// <summary>A program under a name nobody connected in the vault.</summary>
        NotConnected,
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>What a program under the tool's name reads that isn't the tool: to restart it only where its maker is checked.</summary>
    private static string NotRecognized =>
        "keypaste can't tell that this program is the tool it says it is, so it shows it no names." + (ToolMaker.CheckedHere(_agent) is null ? string.Empty : " Ask the person to restart this tool, then call again.");

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private VaultIdentity Identity => VaultIdentity.Of(_directory, VaultPath);

    private int Cards => _channel.Questions.Count;

    public void Dispose()
    {
        (PipeCaller.Current, PipeCaller.CurrentRun) = (null, null);
        _server.Dispose();
        _lifetime.Dispose();
        _log.Dispose();
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>A program that another maker signed and that uses a connected tool's name gets nothing unasked by it.</summary>
    [Fact]
    public async Task A_program_using_a_tools_name_does_not_get_its_saved_Allow()
    {
        Set(rules => TestRules.Connected(rules).Saying(AccessActions.Read, AccessRule.Allow, agent: _agent));
        _channel.Answer = ApprovalAnswer.Denied;

        var reply = await ReadAsync(_run, signer: "ANOTHERTEAM");

        Assert.Equal((AuditDecision.Denied, "prompt"), (reply.Decision, LoggedMethod()));
        Assert.Null(reply.Value);
        Assert.Single(_channel.Questions);
    }

    /// <summary>Every way in, by who asks: what goes unasked, what asks one time and what is told no names. What refuses the tool refuses each of them.</summary>
    [Theory]
    [InlineData(Asker.ItsMakers, "list none; find names, value; read Allowed; value Allowed; set Prompt; run Allowed; save Allowed; change Allowed; never OutOfScope")]
    [InlineData(Asker.ItsRun, "list none; find names, value; read Allowed; value Allowed; set Prompt; run Allowed; save Allowed; change Allowed; never OutOfScope")]
    [InlineData(Asker.AnyProgram, "list none; find names, value; read Allowed; value Allowed; set Prompt; run Allowed; save Allowed; change Allowed; never OutOfScope")]
    [InlineData(Asker.AnotherRun, "list none; find names; read Prompt; value Prompt; set Prompt; run Prompt; save Prompt; change Prompt; never OutOfScope")]
    [InlineData(Asker.UnknownMaker, "list none; find none; read Prompt; value Prompt; set Prompt; run Prompt; save Prompt; change Prompt; never OutOfScope")]
    [InlineData(Asker.NotTheirs, "list none; find names; read Prompt; value Prompt; set Prompt; run Prompt; save Prompt; change Prompt; never OutOfScope")]
    [InlineData(Asker.Differs, "list none; find none; read Prompt; value Prompt; set Prompt; run Prompt; save Prompt; change Prompt; never OutOfScope")]
    [InlineData(Asker.AnyButDiffers, "list none; find none; read Prompt; value Prompt; set Prompt; run Prompt; save Prompt; change Prompt; never OutOfScope")]
    [InlineData(Asker.NoName, "list none; find none; read Prompt; value Prompt; set Prompt; run Prompt; save Prompt; change Prompt; never Prompt")]
    [InlineData(Asker.NotConnected, "list none; find none; read Prompt; value Prompt; set Prompt; run Prompt; save Prompt; change Prompt; never OutOfScope")]
    public async Task Each_way_in_goes_by_who_asks(Asker asker, string expected)
    {
        Assert.SkipWhen(asker == Asker.UnknownMaker && ToolMaker.CheckedHere(_agent) is null, "no maker can be checked here");
        var (run, signer, agent) = Prepare(asker);
        var on = await AttachAsync(run, signer, agent);
        List<string> got = [];

        var listed = await _server.Authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token);
        got.Add($"list {(listed.Names.Any(entry => entry.Name.Title == "GitHub") ? "names" : "none")}");
        var found = await _server.Authority.FindAsync(new FindRequest(["**"], "GitHub", null, null, null) { ClientLabel = agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token);
        Assert.All([listed.Reason, found.Reason], reason => Assert.Equal(asker is Asker.Differs or Asker.AnyButDiffers or Asker.UnknownMaker ? NotRecognized : asker == Asker.NotConnected ? "this agent isn't connected in this vault" : string.Empty, reason));
        got.Add($"find {(found.Found.Count > 0 ? "names" : "none")}{(found.Found.Any(item => item.Entry.Username is not null) ? ", value" : string.Empty)}");
        Assert.Equal(0, Cards);

        var read = await ReadOnAsync(on, "work/GitHub", agent);

        if (_channel.Questions.LastOrDefault() is { } asked)
        {
            Assert.Equal((asker is not (Asker.Differs or Asker.AnyButDiffers or Asker.UnknownMaker or Asker.NoName or Asker.NotConnected), asker == Asker.NotConnected), (asked.IsRecognized, asked.CanBeConnected));
        }

        got.Add($"read {Method(read.Method)}");
        got.Add($"value {Method((await ValueAsync(on, agent)).Method)}");
        got.Add($"set {Method((await SetAsync(on, agent, new SetItem("work/GitHub", "username"), new SetItem("work/GitHub", "password"))).Method)}");
        got.Add($"run {Method((await RunAsync(on, agent)).Method)}");
        got.Add($"save {Method((await SaveAsync(on, agent, "work/GitHub", "API_TOKEN")).Method)}");
        got.Add($"change {Method((await ChangeAsync(on, agent, "work/Old", ItemChangeRules.MoveToRecycleBin)).Method)}");
        got.Add($"never {Method((await ReadOnAsync(on, "home/Bank", agent)).Method)}");

        Assert.Equal(expected, string.Join("; ", got));
        Assert.Empty(_channel.ToolQuestions);

        string Method(AuditMethod method)
        {
            var asked = Cards;
            _channel.Questions.Clear();
            Assert.Equal(method == AuditMethod.Prompt ? 1 : 0, asked);
            return $"{method}";
        }
    }

    /// <summary>A name nobody connected can be set to Never as any other, which refuses it unasked, outlives the unlock and ends when the person takes it back.</summary>
    [Fact]
    public async Task A_name_nobody_connected_can_be_set_to_never()
    {
        Set(rules => TestRules.Connected(rules));
        const string stranger = "a-new-tool";
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.Equal(AuditDecision.Granted, (await ReadAsync(_run, null, agent: stranger)).Decision);

        Assert.True(_server.Authority.NeverLet(stranger, "keypaste app").Changed);
        var said = Assert.Single(Read().Sentences.Access, sentence => sentence.Who == Who.Agent(stranger));
        Assert.Equal((AccessRule.Block, AgentAccessTree.Every, null), (said.Answer, said.Actions, said.End));
        Assert.DoesNotContain(Read().Agents, known => known.Name == stranger);

        Unlock();
        var asked = Cards;
        Assert.Equal((NothingGiven.Method, asked), ((await ReadAsync(_run, null, agent: stranger)).Method, Cards));
        Assert.Equal(AuditDecision.Granted, (await ReadAsync(_run, _anthropic)).Decision);

        asked = Cards;
        Set(rules => rules with { Sentences = rules.Sentences with { Access = [.. rules.Sentences.Access.Where(sentence => sentence.Id != said.Id)] } });
        Assert.Equal((AuditDecision.Granted, asked + 1), ((await ReadAsync(_run, null, agent: stranger)).Decision, Cards));
    }

    /// <summary>A program keypaste doesn't recognize, whatever the reason, reads the one refusal whatever refused it, a rest after a no included.</summary>
    [Theory]
    [InlineData(Asker.NoName)]
    [InlineData(Asker.NotConnected)]
    [InlineData(Asker.UnknownMaker)]
    [InlineData(Asker.Differs)]
    [InlineData(Asker.AnyButDiffers)]
    public async Task Every_refusal_reads_the_same_to_a_program_that_is_not_recognized(Asker asker)
    {
        Assert.SkipWhen(asker == Asker.UnknownMaker && ToolMaker.CheckedHere(_agent) is null, "no maker can be checked here");
        var (run, signer, agent) = Prepare(asker);
        var on = await AttachAsync(run, signer, agent);
        _channel.Answer = ApprovalAnswer.Denied;

        string[] reasons =
        [
            (await ReadOnAsync(on, "work/GitHub", agent)).Reason,
            (await ReadOnAsync(on, "home/Bank", agent)).Reason,
            (await ReadOnAsync(on, "work/Nothing", agent)).Reason,
            (await ValueAsync(on, agent)).Reason,
            (await SetAsync(on, agent, new SetItem("work/GitHub", "username"), new SetItem("work/GitHub", "password"))).Reason,
            (await RunAsync(on, agent)).Reason,
            (await SaveAsync(on, agent, "work/GitHub", "API_TOKEN")).Reason,
            (await ChangeAsync(on, agent, "work/Old", ItemChangeRules.MoveToRecycleBin)).Reason,
        ];

        Assert.All(reasons, reason => Assert.Equal(NothingGiven.Reason, reason));
    }

    /// <summary>A tool that also runs on Node.js isn't told to restart, which changes nothing for it, but to be let through by its name, unless another maker signed the program, for which that changes nothing either.</summary>
    [Theory]
    [InlineData(MakerCheck.Unknown, " Ask the person to let any program use this tool's name, on its page in keypaste under Agents, then call again.")]
    [InlineData(MakerCheck.Differs, "")]
    public void A_tool_that_also_runs_on_Node_is_not_told_to_restart(MakerCheck check, string advice) =>
        Assert.Equal($"keypaste can't tell that this program is the tool it says it is, so it shows it no names.{advice}", AgentAccess.NotRecognized("cursor", check));

    /// <summary>The program of a tool that also runs on Node.js reads that advice from the search alone, and is told names once it is followed.</summary>
    [Fact]
    public async Task A_tool_on_Node_is_recognized_once_any_program_can_use_its_name()
    {
        Assert.SkipWhen(ToolMaker.CheckedHere("cursor") is null, "its maker can't be checked here");
        Set(rules => Shown(rules.ConnectingTool("cursor", "anysphere")));
        _channel.Answer = ApprovalAnswer.Denied;
        var on = await AttachAsync(_run, null, "cursor", signature: CallerSignature.Unknown);

        var advice = AgentAccess.NotRecognized("cursor", MakerCheck.Unknown);
        Assert.Equal(advice, (await ListAsync()).Reason);
        Assert.Equal(NothingGiven.Reason, (await ReadOnAsync(on, "work/GitHub", "cursor")).Reason);

        Set(rules => rules.LettingAnyProgram("cursor", isAny: true));
        Assert.Equal((string.Empty, true), ((await ListAsync()).Reason, (await ListAsync()).Names.Count > 0));

        ValueTask<NamesReply> ListAsync() => _server.Authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = "cursor", Vault = VaultPath, Session = on.Session }, on.Connection, Token);
    }

    /// <summary>A program the tool's yeses don't count for asks before it adds or removes the needs-update tag, and so does one without a name; the tool does it unasked.</summary>
    [Theory]
    [InlineData(Asker.Differs, true)]
    [InlineData(Asker.AnyButDiffers, true)]
    [InlineData(Asker.UnknownMaker, true)]
    [InlineData(Asker.AnotherRun, true)]
    [InlineData(Asker.NotTheirs, true)]
    [InlineData(Asker.ItsMakers, false)]
    [InlineData(Asker.ItsRun, false)]
    [InlineData(Asker.AnyProgram, false)]
    [InlineData(Asker.NoName, true)]
    [InlineData(Asker.NotConnected, true)]
    public async Task A_program_that_is_not_the_tool_asks_to_tag_an_item(Asker asker, bool asks)
    {
        var (run, signer, agent) = Prepare(asker);
        var on = await AttachAsync(run, signer, agent);
        EntryName old = new("work", "Old");
        _channel.Answer = ApprovalAnswer.Denied;

        var marked = await ChangeAsync(on, agent, "work/Old", ItemChangeRules.MarkNeedsUpdate);
        Assert.Equal((asks ? AuditDecision.Denied : AuditDecision.Granted, asks ? "prompt" : "allowed", asks ? 1 : 0), (marked.Decision, LoggedMethod(), Cards));
        Assert.Equal(!asks, _vault.Tags(old)!.Contains(ItemChangeRules.NeedsUpdateTag));

        if (asks)
        {
            Assert.Equal(AskedFor.MarkForUpdate, _channel.LastAsk!.For);
            Assert.True(_vault.AddTag(old, ItemChangeRules.NeedsUpdateTag));
            _vault.Save();
            Unlock();
            _channel.Answer = ApprovalAnswer.ApprovedOnce;
            var cleared = await ChangeAsync(await AttachAsync(run, signer, agent), agent, "work/Old", ItemChangeRules.ClearNeedsUpdate);
            Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, AskedFor.ClearForUpdate), (cleared.Decision, cleared.Method, _channel.LastAsk!.For));
            Assert.DoesNotContain(ItemChangeRules.NeedsUpdateTag, _vault.Tags(old)!);
        }
    }

    /// <summary>An answer given after the agent's call ended is collected by the program that asked, and by no other that says it is on the same bridge.</summary>
    [Theory]
    [InlineData(Asker.ItsMakers)]
    [InlineData(Asker.ItsRun)]
    [InlineData(Asker.AnotherRun)]
    [InlineData(Asker.AnyProgram)]
    [InlineData(Asker.AnyButDiffers)]
    [InlineData(Asker.NotTheirs)]
    [InlineData(Asker.Differs)]
    [InlineData(Asker.UnknownMaker)]
    [InlineData(Asker.NoName)]
    [InlineData(Asker.NotConnected)]
    public async Task A_delayed_answer_is_for_the_program_that_asked(Asker asker)
    {
        var (run, signer, agent) = Prepare(asker, allows: false);
        _server.Gate.KeepsUnanswered = true;
        var on = await AttachAsync(run, signer, agent, bridge: "one");

        Assert.Equal((AuditDecision.Denied, "timed-out"), await AskWithoutWaitingAsync(on));
        await WaitForAsync(() => Cards == 1);

        // Another program that gives the same bridge is asked about anew. The maker's own is the same tool, so it isn't one.
        var stranger = await AttachAsync(new InputPeer(4009, 99, null), signer == "ANOTHERTEAM" ? null : "ANOTHERTEAM", agent, bridge: "one");
        Assert.Equal((AuditDecision.Denied, "timed-out"), await AskWithoutWaitingAsync(stranger));
        await WaitForAsync(() => Cards == 2);

        var collected = await ReadOnAsync(on, "work/GitHub", agent, waits: false);
        Assert.Equal((AuditDecision.Granted, _value, 2), (collected.Decision, collected.Value, Cards));

        async Task<(AuditDecision, string?)> AskWithoutWaitingAsync(Attached by)
        {
            var reply = await ReadOnAsync(by, "work/GitHub", agent, waits: false);
            return (reply.Decision, LoggedMethod());
        }
    }

    /// <summary>The first request of a tool known by its name alone waits for one answer, and a yes decides that very request by what is set.</summary>
    [Theory]
    [InlineData(_agent, "Claude Code", _anthropic, "anthropic", ToolYes.ToItsMaker)]
    [InlineData(_uncheckable, "Gemini CLI", null, null, ToolYes.ToThisRun)]
    public async Task A_yes_ties_a_tool_to_its_maker_or_to_the_run_that_asked(string agent, string shown, string? signer, string? maker, ToolYes ties)
    {
        Set(Settings(new KnownAgent(agent)));
        _channel.Theirs = ToolAnswer.Yes;

        var first = await ReadAsync(_run, signer, agent: agent);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, 0), (first.Decision, first.Method, Cards));
        var asked = Assert.Single(_channel.ToolQuestions);
        Assert.Equal((agent, shown, agent, ties, "/opt/tool", 4001, "~/code/shopfront", 5), (asked.Name, asked.Agent, asked.Tool, asked.Yes, asked.Program, asked.Pid, asked.Folder, asked.Allows));
        var known = Assert.Single(Read().Agents);
        Assert.Equal((AgentConfirmation.Yes, maker, maker is null ? _run : null), (known.Confirmed, known.Maker, known.Run));

        var other = await ReadAsync(_otherRun, signer, agent: agent);
        Assert.Equal(maker is null ? AuditMethod.Prompt : AuditMethod.Allowed, other.Method);
        Assert.Single(_channel.ToolQuestions);
        var line = Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Equal("the person said this is still their tool", line.GetProperty("reason").GetString());
    }

    /// <summary>By every way in a tool known by its name alone waits for the answer before anything is given, changed or put on a card, and a yes decides that very request.</summary>
    [Theory]
    [InlineData("read", AuditMethod.Allowed)]
    [InlineData("value", AuditMethod.Allowed)]
    [InlineData("set", AuditMethod.Prompt)]
    [InlineData("run", AuditMethod.Allowed)]
    [InlineData("save", AuditMethod.Allowed)]
    [InlineData("change", AuditMethod.Allowed)]
    public async Task Every_way_in_waits_for_the_answer(string way, AuditMethod once)
    {
        Set(Settings(new KnownAgent(_agent)));
        var on = await AttachAsync(_run, _anthropic, _agent);
        var before = File.ReadAllBytes(VaultPath);

        Assert.Equal((AuditMethod.Cancelled, 1, 0), (await AskAsync(), _channel.ToolQuestions.Count, Cards));
        Assert.Equal(before, File.ReadAllBytes(VaultPath));

        // Names it is told as before, but no value a yes would show, and nobody is asked for them.
        Assert.NotEmpty((await _server.Authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = _agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token)).Names);
        var found = await _server.Authority.FindAsync(new FindRequest(["**"], "GitHub", null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token);
        Assert.Null(Assert.Single(found.Found).Entry.Username);
        Assert.Single(_channel.ToolQuestions);

        Unlock();
        _channel.Theirs = ToolAnswer.Yes;
        on = await AttachAsync(_run, _anthropic, _agent);
        Assert.Equal((once, 2, once == AuditMethod.Prompt ? 1 : 0), (await AskAsync(), _channel.ToolQuestions.Count, Cards));

        async Task<AuditMethod> AskAsync() => way switch
        {
            "read" => (await ReadOnAsync(on, "work/GitHub", _agent)).Method,
            "value" => (await _server.Authority.RequestValueAsync(new ValueRequest { Project = "acme", Stage = "dev", Variable = "API_KEY", Reason = "deploy", Exposure = ["**"], ClientLabel = _agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token)).Method,
            "set" => (await _server.Authority.RequestSetAsync(new SetRequest { Items = [new SetItem("work/GitHub", "username"), new SetItem("work/GitHub", "password")], Reason = "push", Exposure = ["**"], ClientLabel = _agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token)).Method,
            "run" => (await RunAsync(on, _agent)).Method,
            "save" => (await SaveAsync(on, _agent, "work/GitHub", "API_TOKEN")).Method,
            _ => (await ChangeAsync(on, _agent, "work/Old", ItemChangeRules.MoveToRecycleBin)).Method,
        };
    }

    /// <summary>The question says how many runs are open and what a yes lets the tool do unasked: its own settings, and all agents', which count for it too.</summary>
    [Fact]
    public async Task The_question_counts_the_runs_and_what_a_yes_lets_the_tool_do()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_uncheckable), new KnownAgent("codex")] })
            .Saying(AccessActions.Read, AccessRule.Allow, agent: _uncheckable).Saying(AccessActions.Read, AccessRule.Allow).Saying(AccessActions.Save, AccessRule.Allow));
        await AttachAsync(_otherRun, null, _uncheckable);
        _channel.Theirs = ToolAnswer.Unanswered;

        await ReadAsync(_run, null, agent: _uncheckable);

        var question = Assert.Single(_channel.ToolQuestions);
        Assert.Equal((2, 1, 2, _run.Pid), (question.Runs, question.Allows, question.SharedAllows, question.Pid));
    }

    /// <summary>A no confirms nothing, ends what the tool was allowed, keeps what refuses it, and is the answer: the tool then asks each time.</summary>
    [Fact]
    public async Task A_no_ends_what_a_tool_was_allowed_and_keeps_what_refuses_it()
    {
        Set(Settings(new KnownAgent(_agent)));
        _channel.Theirs = ToolAnswer.No;

        var first = await ReadAsync(_run, _anthropic);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, NothingGiven.Reason, 0), (first.Decision, first.Method, first.Reason, Cards));
        Assert.Equal("the person said this isn't their tool", _log.LastReason);
        var rules = Read();
        Assert.Equal(AgentConfirmation.No, Assert.Single(rules.Agents).Confirmed);
        Assert.Contains("\nconfirmed = \"no\"\n", File.ReadAllText(RulesPath), StringComparison.Ordinal);
        Assert.DoesNotContain(rules.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);
        Assert.Contains(rules.Sentences.Access, sentence => sentence is { IsDefault: false, Answer: AccessRule.Block });

        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_run, _anthropic)).Method);
        Assert.Equal((1, 1), (Cards, _channel.ToolQuestions.Count));
    }

    /// <summary>A window closed without an answer leaves the tool unconfirmed and holds the question back for a minute; it is put again after, at the next start too.</summary>
    [Fact]
    public async Task No_answer_leaves_a_tool_unconfirmed()
    {
        Set(Settings(new KnownAgent(_agent)));

        Assert.Equal(AuditMethod.Cancelled, (await ReadAsync(_run, _anthropic)).Method);
        Assert.Equal(AuditMethod.Cooldown, (await ReadAsync(_run, _anthropic)).Method);
        Assert.Equal((AgentConfirmation.NotAsked, 0, 1), (Assert.Single(Read().Agents).Confirmed, Cards, _channel.ToolQuestions.Count));

        _runs = NewProcess();
        Unlock();
        _channel.Theirs = ToolAnswer.Yes;
        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, _anthropic)).Method);
        Assert.Equal(2, _channel.ToolQuestions.Count);
    }

    /// <summary>Two windows at once share one question, each then decided as itself; a lock takes the question away and leaves the tool unconfirmed.</summary>
    [Theory]
    [InlineData(_agent, _anthropic, AuditMethod.Allowed, false)]
    [InlineData(_agent, _anthropic, AuditMethod.Allowed, true)]
    [InlineData(_uncheckable, null, AuditMethod.Prompt, false)]
    [InlineData(_uncheckable, null, AuditMethod.Prompt, true)]
    public async Task Two_windows_at_once_share_one_question(string agent, string? signer, AuditMethod other, bool locks)
    {
        Set(Settings(new KnownAgent(agent)));
        (_channel.Theirs, _channel.Hold) = (ToolAnswer.Yes, true);

        var first = ReadAsync(_run, signer, agent: agent).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        var second = ReadAsync(_otherRun, signer, agent: agent).AsTask();
        await Task.Delay(50, Token);
        Assert.Single(_channel.ToolQuestions);

        if (locks)
        {
            _lifetime.End();
            Assert.All(await Task.WhenAll(first, second), reply => Assert.Equal((AuditDecision.Denied, null), (reply.Decision, reply.Value)));
            Assert.Equal(AgentConfirmation.NotAsked, Assert.Single(Read().Agents).Confirmed);
            return;
        }

        _channel.Release();
        Assert.Equal((AuditMethod.Allowed, other), ((await first).Method, (await second).Method));
        Assert.Single(_channel.ToolQuestions);
    }

    /// <summary>Where a tool's maker can be checked, a program that isn't proven to be that maker's raises no question, whatever would be said to it, and the signed tool then gets its own and keeps its settings.</summary>
    [Theory]
    [InlineData(CallerSignature.Invalid, _anthropic, ToolAnswer.Yes)]
    [InlineData(CallerSignature.Invalid, _anthropic, ToolAnswer.No)]
    [InlineData(CallerSignature.Invalid, _anthropic, ToolAnswer.Unanswered)]
    [InlineData(CallerSignature.Unknown, null, ToolAnswer.Yes)]
    [InlineData(CallerSignature.Unknown, null, ToolAnswer.No)]
    [InlineData(CallerSignature.Unknown, null, ToolAnswer.Unanswered)]
    [InlineData(null, null, ToolAnswer.Yes)]
    [InlineData(null, null, ToolAnswer.No)]
    [InlineData(null, null, ToolAnswer.Unanswered)]
    public async Task Only_the_makers_program_raises_the_question(CallerSignature? signature, string? signer, ToolAnswer said)
    {
        Assert.SkipWhen(ToolMaker.CheckedHere(_agent) is null, "no maker can be checked here");
        Set(Settings(new KnownAgent(_agent)));
        var rules = File.ReadAllText(RulesPath);
        _channel.Theirs = said;
        var stranger = await AttachAsync(_otherRun, signer, _agent, signature: signature);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), await AnswerAsync(ReadOnAsync(stranger, "work/GitHub", _agent)));
        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope), await AnswerAsync(ReadOnAsync(stranger, "home/Bank", _agent)));
        Assert.Equal("blocked", LoggedMethod());
        Assert.Equal((1, 0), (Cards, _channel.ToolQuestions.Count));
        Assert.Equal(rules, File.ReadAllText(RulesPath));

        _channel.Theirs = ToolAnswer.Yes;
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), await AnswerAsync(ReadAsync(_run, _anthropic)));
        Assert.Equal((1, 1), (Cards, _channel.ToolQuestions.Count));
        Assert.Equal(MakerCheck.Matches, _channel.ToolQuestions[0].Maker.Check);
        Assert.Equal("anthropic", Assert.Single(Read().Agents).Maker);
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), await AnswerAsync(ReadOnAsync(stranger, "work/GitHub", _agent)));

        static async Task<(AuditDecision, AuditMethod)> AnswerAsync(ValueTask<CredentialReply> asked) => await asked is var reply ? (reply.Decision, reply.Method) : default;
    }

    /// <summary>While the tool's question is up, a program that isn't proven to be its maker's neither waits for the answer nor is tied by it: it gets a card of its own.</summary>
    [Theory]
    [InlineData(null, "ANOTHERTEAM")]
    [InlineData(CallerSignature.Invalid, null)]
    public async Task Another_program_does_not_share_the_tools_question(CallerSignature? signature, string? signer)
    {
        Assert.SkipWhen(ToolMaker.CheckedHere(_agent) is null, "no maker can be checked here");
        Set(Settings(new KnownAgent(_agent)));
        (_channel.Theirs, _channel.Hold) = (ToolAnswer.No, true);

        var tool = ReadAsync(_run, _anthropic).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        var stranger = ReadAsync(_otherRun, signer, signature).AsTask();
        await WaitForAsync(() => _server.Gate.InLine == 2);

        // Unlike the app's, this vault's writes don't keep a reader out, so the card is answered once what was said of the tool is saved.
        _channel.WhileAsking = () => Assert.True(SpinWait.SpinUntil(() => tool.IsCompleted, TimeSpan.FromSeconds(10)));
        _channel.Release();

        Assert.Equal(((AuditDecision.Denied, NothingGiven.Method), (AuditDecision.Granted, AuditMethod.Prompt)), (((await tool).Decision, (await tool).Method), ((await stranger).Decision, (await stranger).Method)));
        Assert.Equal((1, 1), (Cards, _channel.ToolQuestions.Count));
    }

    /// <summary>What the person set for a tool while its question was up holds, an answer to that question changes nothing of it, and the request is decided by it.</summary>
    [Theory]
    [InlineData(ToolAnswer.Yes)]
    [InlineData(ToolAnswer.No)]
    public async Task An_answer_does_not_undo_what_was_set_meanwhile(ToolAnswer said)
    {
        Set(Settings(new KnownAgent(_uncheckable)));
        (_channel.Theirs, _channel.Hold) = (said, true);
        var asked = ReadAsync(_run, null, agent: _uncheckable).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Set(rules => rules.LettingAnyProgram(_uncheckable, isAny: true));
        var set = Read();
        _channel.Release();

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), ((await asked).Decision, (await asked).Method));
        Assert.Equal(set, Read());
        Assert.Contains(_log.Lines(), line => line.GetProperty("reason").GetString()!.Contains("was not kept: its settings changed while the question was up", StringComparison.Ordinal));
    }

    /// <summary>A no to a question the person settled by connecting the tool again ends nothing of the new connection, and an answer about an earlier connection is none about the next.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_answer_is_for_the_connection_it_was_asked_about(bool isConfirmed)
    {
        Set(Settings(new KnownAgent(_uncheckable)));
        (_channel.Theirs, _channel.Hold) = (isConfirmed ? ToolAnswer.No : ToolAnswer.Yes, true);
        var asked = ReadAsync(_run, null, agent: _uncheckable).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        var before = Read().Agents[0].Connection;

        Assert.True(AgentConnections.In(_directory).TryDisconnect(_uncheckable, out var problem), problem);
        Set(rules => Settings(new KnownAgent(_uncheckable) { Confirmed = isConfirmed ? AgentConfirmation.Yes : AgentConfirmation.NotAsked })(AgentRules.Defaults));
        Assert.NotEqual(before, Read().Agents[0].Connection);
        _channel.Release();

        Assert.Equal(isConfirmed ? AuditMethod.Prompt : AuditMethod.Allowed, (await asked).Method);
        Assert.Equal((isConfirmed ? 1 : 2, AgentConfirmation.Yes), (_channel.ToolQuestions.Count, Read().Agents[0].Confirmed));
    }

    /// <summary>What a program that is told no names reads of a refusal names no item it didn't name itself, and neither does what the tool itself reads of one it can't find.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refusal_names_nothing_to_a_program_that_is_told_no_names(bool isTheTool)
    {
        var hidden = _vault.EntryUuid(new EntryName("work", "Old"))!;
        Assert.True(_vault.SetFields(new EntryName("work", "GitHub"), [new FieldWrite("LINK", $"{{REF:P@I:{hidden}}}")]));
        ProjectVariables.Set(_vault, "acme", "LINKED", $"{{REF:P@I:{hidden}}}");
        _vault.Save();
        Set(Settings(new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes, Maker = "anthropic" }));
        Set(rules => rules.Seeing(new SightSentence("hidden", Who.AllAgents, new AccessPlace { Item = hidden, Vault = rules.Sentences.Vaults[0].Id }, Sight.Unlisted)));
        var on = await AttachAsync(_run, isTheTool ? _anthropic : "ANOTHERTEAM", _agent);

        var read = await ReadOnAsync(on, "work/GitHub", _agent, field: "LINK");
        var run = await RunAsync(on, _agent);

        Assert.Equal((AuditMethod.OutOfScope, AuditMethod.OutOfScope), (read.Method, run.Method));
        Assert.DoesNotContain("Old", read.Reason + run.Reason + read.Entry, StringComparison.Ordinal);
        Assert.Equal((false, NothingGiven.Reason), (run.Entries.Count > 0, read.Reason));
        Assert.Equal(2, _log.Lines().Count(line => line.GetProperty("reason").GetString()!.Contains(" is a reference to work/Old › password, which this agent can't reach: the Scope of all agents leaves this out", StringComparison.Ordinal)));
    }

    /// <summary>A run of a whole environment goes without what agents may not use, and a program that is told no names is told that something was left out and not what; the log keeps which it was.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_run_goes_without_is_not_named_to_a_program_that_is_told_no_names(bool isTheTool)
    {
        const string withheld = "SIGNING_KEY";
        _vault.CreateEntry(new VaultEntry { GroupPath = "work", Title = "Signing" }, [new FieldWrite(withheld, "made up", Protect: true, FieldType.PrivateKey)], ["env:acme"]);
        _vault.Save();
        Set(Settings(new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes, Maker = "anthropic" }));
        var on = await AttachAsync(_run, isTheTool ? _anthropic : "ANOTHERTEAM", _agent);

        var run = await RunAsync(on, _agent);

        Assert.Equal(["API_KEY"], run.Set.Variables.Select(variable => variable.Key));
        Assert.Equal(isTheTool ? [withheld] : [], run.LeftOut);
        Assert.Equal(!isTheTool, run.LeavesOut);
        Assert.EndsWith(isTheTool ? $", without {withheld}, which agents may not use" : ", without what agents may not use", run.Reason, StringComparison.Ordinal);
        Assert.Contains($"without {withheld}", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Requests that wait for a reload are counted by the program that asks, so another one under a tool's name takes none of the tool's places. One that is told names reads why, and one that isn't doesn't.</summary>
    [Theory]
    [InlineData(_agent, _anthropic, "anthropic")]
    [InlineData(_uncheckable, null, null)]
    public async Task Another_program_takes_none_of_a_tools_places_in_the_reload_line(string agent, string? signer, string? maker)
    {
        Set(Settings(new KnownAgent(agent) { Confirmed = AgentConfirmation.Yes, Maker = maker, Run = maker is null ? _run : null }));
        var changed = Path.Combine(_directory, "elsewhere.kdbx");
        File.Copy(VaultPath, changed);

        using (var other = ClaimedVault.Open(changed, _password))
        {
            other.AddEntry(new VaultEntry { GroupPath = "work", Title = "New", Password = "made up" });
            other.Save();
        }

        File.Copy(changed, VaultPath, overwrite: true);
        List<Task<CredentialReply>> asked = [];

        for (var i = 0; i <= WaitingToUnlock.MostPerRequester; i++)
        {
            asked.Add(ReadAsync(_otherRun, null, CallerSignature.Invalid, agent).AsTask());
        }

        Assert.StartsWith(
            ToolMaker.CheckedHere(agent) is null ? "this requester already has as many requests waiting" : NothingGiven.Reason,
            (await await Task.WhenAny(asked)).Reason,
            StringComparison.Ordinal);
        Assert.Equal("busy", LoggedMethod());
        asked.Add(ReadAsync(_run, signer, agent: agent).AsTask());
        await WaitForAsync(() => _server.Authority.Line.WaitingForReload.Count == WaitingToUnlock.MostPerRequester + 1);

        _lifetime.End();
        Assert.Equal(WaitingToUnlock.MostPerRequester + 1, (await Task.WhenAll(asked)).Count(reply => reply.Method == AuditMethod.VaultLocked));
    }

    /// <summary>While a run that holds a tool's Allows goes on, connected or not, no Allow is offered or set for another one, since it would end those.</summary>
    [Fact]
    public async Task No_Allow_is_kept_for_another_run_while_the_one_that_holds_them_goes_on()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes }] }));
        var holder = await AttachAsync(_run, null, _agent);
        AllowInTheApp(AccessActions.Save);
        _server.Authority.Disconnected(holder.Connection);

        var other = await AttachAsync(_otherRun, null, _agent);
        Assert.Equal(AuditMethod.Prompt, (await ReadOnAsync(other, "work/GitHub", _agent)).Method);
        Assert.Equal((false, AllowHolds.SeveralConnected), (_channel.Questions[^1].CanKeep, _channel.Questions[^1].NotKeptFor));
        var standing = _server.Authority.StandingOf(_agent)!;
        Assert.Equal((AllowHolds.SeveralConnected, 1, _run.Pid), (standing.Allows, standing.Connected, standing.Run));
        Assert.Contains("several runs", _server.Authority.ChangeRules(_agent, rules => rules.Saying(AccessActions.Read, AccessRule.Allow, agent: _agent), "keypaste app", out _).Reason, StringComparison.Ordinal);
        Assert.Contains(Read().Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);

        _ended.Add(_run);
        Assert.Equal(AuditMethod.Prompt, (await ReadOnAsync(other, "work/Old", _agent)).Method);
        Assert.Equal((true, null), (_channel.Questions[^1].CanKeep, _channel.Questions[^1].NotKeptFor));
    }

    /// <summary>A request that doesn't wait is told at once, and the question it raised goes on without it.</summary>
    [Fact]
    public async Task A_request_that_does_not_wait_leaves_the_question_up()
    {
        Set(Settings(new KnownAgent(_agent)));
        (_channel.Theirs, _channel.Hold) = (ToolAnswer.Yes, true);
        var on = await AttachAsync(_run, _anthropic, _agent);

        Assert.Equal(AuditMethod.TimedOut, (await ReadOnAsync(on, "work/GitHub", _agent, waits: false)).Method);
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _channel.Release();
        await WaitForAsync(() => Read().Agents[0].IsConfirmed);

        Assert.Equal(AuditMethod.Allowed, (await ReadOnAsync(on, "work/GitHub", _agent, waits: false)).Method);
        Assert.Single(_channel.ToolQuestions);
    }

    /// <summary>What a request waited for the answer is part of the time it had: the card that follows has only what is left.</summary>
    [Fact]
    public async Task A_request_goes_on_within_the_time_it_had()
    {
        ManualClock clock = new();
        Unlock(clock);
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent)] }));
        _server.Gate.KeepsUnanswered = true;
        (_channel.Theirs, _channel.Hold, _channel.NobodyAnswers) = (ToolAnswer.Yes, true, true);
        var window = ApprovalLimits.Default.Window;

        var asked = ReadAsync(_run, _anthropic).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        clock.Advance(window * 0.75);
        _channel.Release();
        await WaitForAsync(() => Cards == 1);
        Assert.False(asked.IsCompleted);
        clock.Advance((window * 0.25) + TimeSpan.FromSeconds(1));

        Assert.Equal(AuditMethod.TimedOut, (await asked.WaitAsync(TimeSpan.FromSeconds(10), Token)).Method);
    }

    /// <summary>What a tool without a maker is allowed lasts across a lock and ends with its run, however that ends, and no later run brings it back.</summary>
    [Theory]
    [InlineData("a lock", true)]
    [InlineData("its run ends", false)]
    [InlineData("its number is reused", false)]
    [InlineData("keypaste quits", false)]
    [InlineData("keypaste crashes", false)]
    public async Task A_runs_Allows_last_as_long_as_the_run(string what, bool holds)
    {
        Set(Settings(new KnownAgent(_uncheckable)));
        _channel.Theirs = ToolAnswer.Yes;
        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, null, agent: _uncheckable)).Method);
        var next = _run;

        switch (what)
        {
            case "a lock":
                Assert.True(SealedAgentRules.TryRecordSeenAtClose(AgentRulesFile.For(_directory, Identity), _vault, _lifetime.RulesWrite, out var problem, _runs), problem);
                Unlock();
                break;
            case "its run ends":
                _ended.Add(_run);
                next = _otherRun;
                break;
            case "its number is reused":
                next = _run with { Started = _run.Started + 1 };
                break;
            case "keypaste quits":
                Unlock();
                _runs = NewProcess();
                Unlock();
                break;
            default:
                // The file still holds what the run was allowed, since nobody was there to take it out.
                _runs = NewProcess();
                Unlock();
                break;
        }

        Assert.Contains("answer = \"allow\"", File.ReadAllText(RulesPath), StringComparison.Ordinal);
        Assert.Equal(holds ? AuditMethod.Allowed : AuditMethod.Prompt, (await ReadAsync(next, null, agent: _uncheckable)).Method);
        Assert.Single(_channel.ToolQuestions);

        if (what == "its number is reused")
        {
            return;
        }

        // What the person allows then is for the run there is, and what the ended one had stays gone.
        await AttachAsync(next, null, _uncheckable);
        AllowInTheApp(AccessActions.Save, _uncheckable);
        Assert.Equal(holds, Read().Sentences.Access.Any(sentence => sentence.Answer == AccessRule.Allow && sentence.Actions.HasFlag(AccessActions.Read)));
        Assert.Equal((next, AgentConfirmation.Yes), (Read().Agents[0].Run, Read().Agents[0].Confirmed));
        Assert.True(AgentRulesFile.For(_directory, Identity).TryRead(out var written, out _));
        Assert.Equal(holds, written.Sentences.Access.Any(sentence => sentence.Answer == AccessRule.Allow && sentence.Actions.HasFlag(AccessActions.Read)));
    }

    /// <summary>All agents' Allows count for the run a tool is tied to, and for no other.</summary>
    [Fact]
    public async Task All_agents_Allows_count_only_for_the_tied_run()
    {
        Set(rules => rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes }, new KnownAgent("codex")] });
        Set(rules => Shown(rules).Saying(AccessActions.Read, AccessRule.Allow));
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_run, null)).Method);

        AllowInTheApp(AccessActions.Save);

        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, null)).Method);
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_otherRun, null)).Method);
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_run, "ANOTHERTEAM")).Method);
    }

    /// <summary>A tool's page says whether an Allow can be set, and one set where none could hold is refused with why.</summary>
    [Fact]
    public async Task An_Allow_set_in_the_app_is_for_the_one_connected_run()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes }] }));
        Assert.Equal((AllowHolds.NotConnected, false, 0, null), Standing());
        Refuses("no run of this tool is connected");

        var on = await AttachAsync(_run, null, _agent);
        Assert.Equal((AllowHolds.ForThisRun, true, 1, null), Standing());
        Assert.Equal((_run, false), (_server.Authority.StandingOf(_agent)!.NextRun, _server.Authority.StandingOf(_agent)!.HasItsAllows));
        await AttachAsync(_run, null, _agent);
        Assert.Equal((AllowHolds.ForThisRun, true, 1, null), Standing());

        // A program another maker signed is no run of the tool.
        await AttachAsync(new InputPeer(4009, 99, null), "ANOTHERTEAM", _agent);
        AllowInTheApp(AccessActions.Read);
        Assert.Equal((AllowHolds.ForThisRun, true, 1, _run.Pid), Standing());

        var other = await AttachAsync(_otherRun, null, _agent);
        Assert.Equal((AllowHolds.SeveralConnected, false, 2, _run.Pid), Standing());
        Assert.Equal((null, true), (_server.Authority.StandingOf(_agent)!.NextRun, _server.Authority.StandingOf(_agent)!.HasItsAllows));
        Refuses("several runs of this tool are open");
        Assert.Equal(AuditMethod.Allowed, (await ReadOnAsync(on, "work/GitHub", _agent)).Method);

        _ended.Add(_run);
        _server.Authority.Disconnected(on.Connection);
        Assert.Equal(AuditMethod.Prompt, (await ReadOnAsync(other, "work/GitHub", _agent)).Method);

        (AllowHolds, bool, int, int?) Standing()
        {
            var standing = _server.Authority.StandingOf(_agent)!;
            return (standing.Allows, standing.CanAllow, standing.Connected, standing.Run);
        }

        void Refuses(string why)
        {
            var kept = File.ReadAllText(RulesPath);
            var reply = _server.Authority.ChangeRules(_agent, rules => rules.Saying(AccessActions.Read, AccessRule.Allow, agent: _agent), "keypaste app", out _);
            Assert.False(reply.Changed);
            Assert.Contains(why, reply.Reason, StringComparison.Ordinal);
            Assert.Equal(kept, File.ReadAllText(RulesPath));
        }
    }

    /// <summary>A card's Always allow is offered where it would hold, and is then for the run that asked.</summary>
    [Fact]
    public async Task Always_allow_on_a_card_is_for_the_run_that_asked()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes }] }));
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var first = await ReadAsync(_run, null);
        Assert.True(_channel.Questions[^1].CanKeep);
        Assert.Equal((AuditDecision.Granted, _run), (first.Decision, Read().Agents[0].Run));
        Assert.Equal((AuditMethod.Allowed, 1), ((await ReadAsync(_run, null)).Method, Cards));

        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_otherRun, null)).Method);
        Assert.False(_channel.Questions[^1].CanKeep);
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_run, "ANOTHERTEAM")).Method);
        Assert.False(_channel.Questions[^1].CanKeep);
        Assert.Equal(_run, Read().Agents[0].Run);
    }

    /// <summary>The log says when an Always allow for a tool nobody can check really ends: with its run, unless it ends sooner or is all agents' beside another agent.</summary>
    [Theory]
    [InlineData(true, false, false, ApproverHandler.KeptUntilItQuits, "Gemini CLI quits", false)]
    [InlineData(true, true, false, ApproverHandler.KeptUntilItQuits, "Gemini CLI quits", false)]
    [InlineData(false, false, false, ApproverHandler.KeptUntilItQuits, "Gemini CLI quits", false)]
    [InlineData(false, true, false, ApproverHandler.KeptForLater, "I remove it", true)]
    [InlineData(true, false, true, ApproverHandler.KeptUntilLocked, "keypaste locks", false)]
    public async Task Always_allow_is_logged_with_the_end_it_has(bool isAlone, bool forAll, bool untilLocked, string kept, string until, bool outlastsTheRun)
    {
        KnownAgent tool = new(_uncheckable) { Confirmed = AgentConfirmation.Yes };
        Set(rules => Shown(rules with { Agents = isAlone ? [tool] : [tool, new KnownAgent("my-tool") { Confirmed = AgentConfirmation.Yes }] }));
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        _channel.Keep = yes => yes with { ForAllAgents = forAll, Until = untilLocked ? AccessEnd.AtLock : null };

        var reply = await ReadOnAsync(await AttachAsync(_run, null, _uncheckable), "work/GitHub", _uncheckable);

        Assert.Equal(AuditDecision.Granted, reply.Decision);
        var said = _log.Lines()[^1].GetProperty("reason").GetString()!;
        Assert.StartsWith(kept, said, StringComparison.Ordinal);
        Assert.Contains($"; until {until} [", said, StringComparison.Ordinal);

        _ended.Add(_run);
        Assert.Equal(outlastsTheRun, Read().Sentences.Access.Any(sentence => sentence.Answer == AccessRule.Allow && !sentence.IsDefault && sentence.Actions.HasFlag(AccessActions.Read)));
    }

    /// <summary>
    /// What all agents were given until a tool quits ends as it quits, whether it was said on a card or in the app and whoever is connected or
    /// disconnected, or allowed something else, meanwhile; until then every tool has it.
    /// </summary>
    [Theory]
    [InlineData("nothing else", true)]
    [InlineData("nothing else", false)]
    [InlineData("another is connected", true)]
    [InlineData("another is connected", false)]
    [InlineData("another is connected and disconnected", true)]
    [InlineData("it is disconnected", true)]
    [InlineData("another is connected and it is allowed something", true)]
    [InlineData("another is connected and keypaste starts again", true)]
    public async Task What_all_agents_have_until_a_tool_quits_ends_then(string meanwhile, bool onACard)
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_uncheckable) { Confirmed = AgentConfirmation.Yes }] }));
        var tool = await AttachAsync(_run, null, _uncheckable);

        if (onACard)
        {
            _channel.Answer = ApprovalAnswer.AlwaysAllowed;
            _channel.Keep = yes => yes with { ForAllAgents = true, Until = null };
            await ReadOnAsync(tool, "work/GitHub", _uncheckable);
            Assert.Contains("until Gemini CLI quits", _log.Lines()[^1].GetProperty("reason").GetString(), StringComparison.Ordinal);
            _channel.Answer = ApprovalAnswer.ApprovedOnce;
        }
        else
        {
            Assert.True(_server.Authority.ChangeRules(_uncheckable, rules => rules.Saying(AccessActions.Read, AccessRule.Allow), "keypaste app", out var said).Changed, said);
        }

        Assert.Equal(AuditMethod.Allowed, (await ReadOnAsync(tool, "work/GitHub", _uncheckable)).Method);

        if (meanwhile != "nothing else")
        {
            Set(rules => TestRules.Connecting(rules, "my-tool"));
            Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_otherRun, null, agent: "my-tool")).Method);
        }

        switch (meanwhile)
        {
            case "another is connected and disconnected":
                Set(rules => rules.Disconnecting("my-tool"));
                break;
            case "it is disconnected":
                Set(rules => rules.Disconnecting(_uncheckable));
                Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_otherRun, null, agent: "my-tool")).Method);
                break;
            case "another is connected and it is allowed something":
                AllowInTheApp(AccessActions.Save, _uncheckable);
                break;
            case "another is connected and keypaste starts again":
                _runs = NewProcess();
                Unlock();
                break;
        }

        _ended.Add(_run);
        _server.Authority.Disconnected(tool.Connection);

        // A later run is allowed something else, which brings nothing back.
        if (Read().Agents.Any(agent => agent.Name == _uncheckable))
        {
            await AttachAsync(_otherRun, null, _uncheckable);
            AllowInTheApp(AccessActions.Edit, _uncheckable);
            Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_otherRun, null, agent: _uncheckable)).Method);
        }

        Set(rules => TestRules.Connecting(rules, "another-tool"));
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_run with { Pid = 4003 }, null, agent: "another-tool")).Method);
        Assert.True(AgentRulesFile.For(_directory, Identity).TryRead(out var written, out _));
        Assert.DoesNotContain(written.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow && sentence.Actions.HasFlag(AccessActions.Read));
    }

    /// <summary>What all agents were asked for longer is only set aside by a yes until a tool quits, whose page and all agents' say when that is, and holds again after.</summary>
    [Fact]
    public async Task An_ask_set_aside_until_a_tool_quits_holds_again_then()
    {
        AccessPlace github = new() { Item = _vault.EntryUuid(new EntryName("work", "GitHub")), Field = RequestSubject.OfField("password") };
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_uncheckable) { Confirmed = AgentConfirmation.Yes }] }).SayingIn(_vault, AccessActions.Read, AccessRule.Ask, github));
        var asks = Read().Sentences.Access.Single(sentence => !sentence.IsDefault);
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        _channel.Keep = yes => yes with { ForAllAgents = true, Until = null };
        var tool = await AttachAsync(_run, null, _uncheckable);
        await ReadOnAsync(tool, "work/GitHub", _uncheckable);

        Assert.Equal(AuditMethod.Allowed, (await ReadOnAsync(tool, "work/GitHub", _uncheckable)).Method);
        Set(rules => TestRules.Connecting(rules, "my-tool"));
        AgentAccessTree page = new(LinkedAccess.Read(_vault, Identity, Read().Sentences), Who.AllAgents, VaultContents.Read(_vault), DateTimeOffset.UtcNow);
        Assert.Contains("until Gemini CLI quits", page.Under(page.Top().Single(row => row.Kind == AccessNodeKind.ReadValues)).Select(row => row.EndWords(DateTimeOffset.UtcNow)));

        _ended.Add(_run);
        Assert.Equal([asks.Id], Read().Sentences.Access.Where(sentence => !sentence.IsDefault).Select(sentence => sentence.Id));
    }

    /// <summary>What the person set for all agents beside another tool ends with no run, though one tool alone is left, it quits and keypaste starts again.</summary>
    [Fact]
    public async Task What_all_agents_were_given_for_longer_outlasts_every_run()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_uncheckable) { Confirmed = AgentConfirmation.Yes }, TestRules.Theirs("my-tool")] }));
        await AttachAsync(_run, null, _uncheckable);
        Assert.True(_server.Authority.ChangeRules("*", rules => rules.Saying(AccessActions.Read, AccessRule.Allow), "keypaste app", out var said).Changed, said);
        AllowInTheApp(AccessActions.Save, _uncheckable);

        Set(rules => rules.Disconnecting("my-tool"));
        _ended.Add(_run);
        _runs = NewProcess();
        Unlock();
        await AttachAsync(_otherRun, null, _uncheckable);
        AllowInTheApp(AccessActions.Edit, _uncheckable);

        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_otherRun, null, agent: _uncheckable)).Method);
        Assert.DoesNotContain(Read().Sentences.Access, sentence => sentence.Answer == AccessRule.Allow && sentence.Actions.HasFlag(AccessActions.Save));
    }

    /// <summary>What changes while a card is up doesn't change the end it said: another tool connected leaves it, and where it can't be kept nothing is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_yes_is_kept_with_the_end_its_card_said(bool forAnyProgram)
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_uncheckable) { Confirmed = AgentConfirmation.Yes }] }));
        (_channel.Answer, _channel.Hold) = (ApprovalAnswer.AlwaysAllowed, true);
        _channel.Keep = yes => yes with { ForAllAgents = true, Until = null };
        List<string> notKept = [];
        _server.Authority.AlwaysAllowNotKept += (_, why) => notKept.Add(why);
        var asked = ReadOnAsync(await AttachAsync(_run, null, _uncheckable), "work/GitHub", _uncheckable).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Set(rules => forAnyProgram ? rules.LettingAnyProgram(_uncheckable, isAny: true) : TestRules.Connecting(rules, "my-tool"));
        _channel.Release();
        Assert.Equal(AuditDecision.Granted, (await asked).Decision);

        Assert.Equal(forAnyProgram ? 1 : 0, notKept.Count);
        Assert.Equal(!forAnyProgram, IsKept());
        _ended.Add(_run);
        Assert.False(IsKept());

        bool IsKept() => Read().Sentences.Access.Any(sentence => sentence is { Answer: AccessRule.Allow, IsDefault: false });
    }

    /// <summary>An Always allow answered on a run's card once another run was allowed something meanwhile is not kept, since it would end what that one has.</summary>
    [Fact]
    public async Task Always_allow_answered_late_leaves_what_another_run_was_allowed()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes }] }));
        (_channel.Answer, _channel.Hold) = (ApprovalAnswer.AlwaysAllowed, true);
        List<string> notKept = [];
        _server.Authority.AlwaysAllowNotKept += (_, why) => notKept.Add(why);
        var late = await AttachAsync(_otherRun, null, _agent);
        var asked = ReadOnAsync(late, "work/GitHub", _agent).AsTask();
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.True(_channel.Questions[^1].CanKeep);

        _server.Authority.Disconnected(late.Connection);
        await AttachAsync(_run, null, _agent);
        AllowInTheApp(AccessActions.Save);
        var held = Read();
        _channel.Release();
        await asked;

        Assert.Equal(_run, held.Agents[0].Run);
        Assert.Equal(held, Read());
        Assert.Single(notKept);
    }

    /// <summary>
    /// While the file that says which tools are connected can't be read, none is, and nothing set meanwhile takes away what they had: with the
    /// file back each has its permissions, names and number of values, one nobody can check for the run that goes on. A tool disconnected stays so.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("{\"claude-code\":")]
    public async Task What_the_tools_had_is_kept_while_their_ids_cannot_be_read(string? left)
    {
        Set(rules => (rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes, Maker = "anthropic" }, new KnownAgent(_uncheckable) { Confirmed = AgentConfirmation.Yes }, TestRules.Theirs("my-tool")] })
            .Saying(AccessActions.Read, AccessRule.Allow));
        Set(rules => Shown(rules).Saying(AccessActions.Save, AccessRule.Allow, agent: _agent).Saying(AccessActions.Save, AccessRule.Allow, agent: "my-tool") is var said
            ? said with { Sentences = said.Sentences with { Together = [new TogetherSentence("most", Who.Agent(_agent), 6)] } } : rules);
        var tool = await AttachAsync(_run, null, _uncheckable);
        AllowInTheApp(AccessActions.Save, _uncheckable);
        Assert.True(AgentConnections.In(_directory).TryDisconnect("my-tool", out var problem), problem);
        var before = Read();
        var ids = File.ReadAllBytes(ConnectionsPath);

        File.Delete(ConnectionsPath);

        if (left is not null)
        {
            File.WriteAllText(ConnectionsPath, left);
        }

        Assert.Equal((NothingGiven.Method, 0), ((await ReadAsync(_run, _anthropic)).Method, Cards));
        Assert.True(_server.Authority.ChangeRules("*", rules => rules.Saying(AccessActions.DeleteForever, AccessRule.Block), "keypaste app", out var said).Changed, said);
        Assert.Empty(Read().Agents);

        File.WriteAllBytes(ConnectionsPath, ids);
        var after = Read();
        Assert.Equal(before.Agents, after.Agents);
        Assert.Equal(before.Sentences.Access.Select(sentence => sentence.Id).Order(), after.Sentences.Access.Where(sentence => sentence.Actions != AccessActions.DeleteForever || sentence.IsDefault).Select(sentence => sentence.Id).Order());
        Assert.Equal((before.Sentences.Seen.Count, 6), (after.Sentences.Seen.Count, after.Sentences.MostTogether(Who.Agent(_agent))));
        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, _anthropic)).Method);
        Assert.Equal(AuditMethod.Allowed, (await ReadOnAsync(tool, "work/GitHub", _uncheckable)).Method);
        Assert.Equal(AuditMethod.Allowed, (await SaveAsync(tool, _uncheckable, "work/GitHub", "API_TOKEN")).Method);
    }

    /// <summary>
    /// A tool connected while the file can't be read starts anew and takes nothing from another: where it would have what all agents had, the
    /// person is told which tools stand in the way, and once those are disconnected it is connected.
    /// </summary>
    [Fact]
    public void Connecting_a_tool_while_the_ids_cannot_be_read_takes_nothing_from_another()
    {
        Set(rules => TestRules.Connecting(rules, "my-tool", "another-tool").Saying(AccessActions.Read, AccessRule.Allow, agent: "my-tool").Saying(AccessActions.Read, AccessRule.Allow, agent: "another-tool") is var said ? said with { Sentences = said.Sentences with { Reading = [] } } : rules);
        var ids = File.ReadAllBytes(ConnectionsPath);
        File.WriteAllText(ConnectionsPath, "{");

        Assert.True(Connect("my-tool").Changed);
        Assert.Equal(["my-tool"], Read().Agents.Select(agent => agent.Name));
        Assert.DoesNotContain(Read().Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);
        File.WriteAllBytes(ConnectionsPath, ids);
        Assert.Equal(["another-tool"], Read().Agents.Select(agent => agent.Name));
        Assert.Equal([Who.Agent("another-tool")], Read().Sentences.Access.Where(sentence => sentence.Answer == AccessRule.Allow).Select(sentence => sentence.Who));

        Set(rules => TestRules.Connecting(rules, "my-tool").Saying(AccessActions.Read, AccessRule.Allow));
        ids = File.ReadAllBytes(ConnectionsPath);
        File.Delete(ConnectionsPath);
        var kept = File.ReadAllBytes(RulesPath);
        var refused = Connect("my-tool");
        Assert.False(refused.Changed);
        Assert.Contains("`keypaste agents rm` for each of these first: another-tool", refused.Reason, StringComparison.Ordinal);
        Assert.Equal(kept, File.ReadAllBytes(RulesPath));
        Assert.False(File.Exists(ConnectionsPath));

        Assert.True(AgentConnections.In(_directory).TryDisconnect("another-tool", out var problem), problem);
        Assert.True(Connect("my-tool").Changed);
        File.WriteAllBytes(ConnectionsPath, ids);
        Assert.DoesNotContain(Read().Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);

        RulesChangeReply Connect(string agent) => _server.Authority.ChangeRules(agent, rules => rules.ConnectingTool(agent, null), "keypaste app", out _);
    }

    /// <summary>A file that can't be opened now may open again with what it says of the others, so connecting a tool waits for it, and disconnecting one doesn't.</summary>
    [Fact]
    public void Connecting_a_tool_waits_for_a_file_that_cannot_be_opened()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("its files have no such mode");
            return;
        }

        Set(rules => TestRules.Connecting(rules, "my-tool"));
        var ids = File.ReadAllBytes(ConnectionsPath);
        File.SetUnixFileMode(ConnectionsPath, UnixFileMode.None);

        var refused = _server.Authority.ChangeRules("another-tool", rules => rules.ConnectingTool("another-tool", null), "keypaste app", out _);

        Assert.False(refused.Changed);
        Assert.Contains("can't be opened now", refused.Reason, StringComparison.Ordinal);
        File.SetUnixFileMode(ConnectionsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.Equal(ids, File.ReadAllBytes(ConnectionsPath));

        File.SetUnixFileMode(ConnectionsPath, UnixFileMode.None);
        Assert.True(AgentConnections.In(_directory).TryDisconnect("my-tool", out var problem), problem);
        Assert.Empty(Read().Agents);
    }

    /// <summary>A maker verified once in a run is remembered for it, so a tool that updates its own file while open is not another, and one that never was is.</summary>
    [Fact]
    public async Task A_tool_that_updates_its_own_file_while_open_is_the_same()
    {
        Set(Settings(new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes, Maker = "anthropic" }));
        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, _anthropic)).Method);

        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, null, CallerSignature.Invalid)).Method);
        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, null, CallerSignature.NotSigned)).Method);
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_otherRun, null, CallerSignature.Invalid)).Method);
        Assert.Equal(AuditMethod.Prompt, (await ReadAsync(_run with { Started = 1 }, null, CallerSignature.NotSigned)).Method);
    }

    /// <summary>Any program is only for a tool whose maker can't be checked here, and never helps one another maker signed.</summary>
    [Fact]
    public async Task Any_program_can_be_chosen_only_where_no_maker_can_be_checked()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes }, new KnownAgent("my-tool") { Confirmed = AgentConfirmation.Yes }] }).Saying(AccessActions.Read, AccessRule.Allow));
        var isChecked = ToolMaker.CheckedHere(_agent) is not null;
        Assert.Equal((!isChecked, true), (_server.Authority.StandingOf(_agent)!.CanBeAnyProgram, _server.Authority.StandingOf("my-tool")!.CanBeAnyProgram));

        var refused = _server.Authority.LetAnyProgram(_agent, isAny: true, "keypaste app");
        Assert.Equal(!isChecked, refused.Changed);
        Assert.True(_server.Authority.LetAnyProgram("my-tool", isAny: true, "keypaste app").Changed);
        Assert.Equal((RequestRecords.IsAnyProgram, "my-tool"), Said());

        Assert.Equal((AllowHolds.ForAnyProgram, true), (_server.Authority.StandingOf("my-tool")!.Allows, _server.Authority.StandingOf("my-tool")!.IsAnyProgram));
        Assert.Equal(AuditMethod.Allowed, (await ReadOnAsync(await AttachAsync(_otherRun, null, "my-tool"), "work/GitHub", "my-tool")).Method);

        // Ending it takes effect at once.
        Assert.True(_server.Authority.LetAnyProgram("my-tool", isAny: false, "keypaste app").Changed);
        Assert.Equal((RequestRecords.IsNotAnyProgram, "my-tool"), Said());
        Assert.Equal(AuditMethod.Prompt, (await ReadOnAsync(await AttachAsync(_otherRun, null, "my-tool"), "work/GitHub", "my-tool")).Method);

        (string?, string?) Said() => _log.Lines()[^1] is var line ? (line.GetProperty("reason").GetString(), line.GetProperty("args").GetProperty("agent").GetString()) : default;
    }

    /// <summary>A tool that also runs on Node.js can be given to any program even where its editor's maker is checked, and one another maker signed still gets nothing unasked.</summary>
    [Fact]
    public async Task A_tool_that_also_runs_on_Node_can_be_for_any_program()
    {
        Set(rules => Shown(rules.ConnectingTool("cursor", ToolMaker.CheckedHere("cursor")?.Token)));
        _channel.Answer = ApprovalAnswer.Denied;
        Assert.True(_server.Authority.StandingOf("cursor")!.CanBeAnyProgram);

        Assert.True(_server.Authority.ChangeRules("cursor", rules => rules.LettingAnyProgram("cursor", isAny: true).Saying(AccessActions.Read, AccessRule.Allow, agent: "cursor"), "keypaste app", out var said).Changed, said);

        Assert.Equal(AllowHolds.ForAnyProgram, _server.Authority.StandingOf("cursor")!.Allows);
        Assert.Equal(AuditMethod.Allowed, (await ReadOnAsync(await AttachAsync(_run, ToolMaker.Node.MacTeam, "cursor"), "work/GitHub", "cursor")).Method);
        AgentMaker another = new(MakerCheck.Differs, "Anysphere");
        Assert.False(new AgentAccess(LinkedAccess.Read(_vault, Identity, Read().Sentences), Read(), new AskingAgent("cursor", "other") { Maker = another, Run = _run }, [], DateTimeOffset.UtcNow).HasItsYeses);
    }

    /// <summary>Connecting a tool says it is the person's: a maker checked here is what it is tied to, and any other is tied to no run yet.</summary>
    [Theory]
    [InlineData("anthropic", AuditMethod.Allowed, AllowHolds.ForItsMaker)]
    [InlineData(null, AuditMethod.Prompt, AllowHolds.ForThisRun)]
    public async Task Connecting_a_tool_confirms_it(string? maker, AuditMethod method, AllowHolds allows)
    {
        Set(rules => Shown(rules.ConnectingTool(_agent, maker)).Saying(AccessActions.Read, AccessRule.Allow));

        Assert.Equal(method, (await ReadAsync(_run, _anthropic)).Method);
        Assert.Empty(_channel.ToolQuestions);
        var standing = _server.Authority.StandingOf(_agent)!;
        Assert.Equal((AgentConfirmation.Yes, maker is null ? null : "Anthropic", allows, null), (standing.Confirmed, standing.Maker, standing.Allows, standing.Run));
    }

    /// <summary>A request that gives another name than its connection is refused by every way in, and nobody is asked.</summary>
    [Fact]
    public async Task A_request_under_another_name_than_its_connections_is_refused()
    {
        Set(Settings(TestRules.Theirs(_agent)));
        var on = await AttachAsync(_run, null, "codex");

        Assert.Equal(AuditMethod.InvalidRequest, (await _server.Authority.ListAsync(new NamesRequest(["**"]) { ClientLabel = _agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token)).Refusal);
        Assert.Equal(AuditMethod.InvalidRequest, (await _server.Authority.FindAsync(new FindRequest(["**"], "GitHub", null, null, null) { ClientLabel = _agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token)).Refusal);
        Assert.Equal(AuditMethod.InvalidRequest, (await ReadOnAsync(on, "work/GitHub", _agent)).Method);
        Assert.Equal(AuditMethod.InvalidRequest, (await ReadOnAsync(on, "work/GitHub", null)).Method);
        Assert.Equal(AuditMethod.InvalidRequest, (await RunAsync(on, _agent)).Method);
        Assert.Equal(AuditMethod.InvalidRequest, (await SaveAsync(on, _agent, "work/GitHub", "API_TOKEN")).Method);
        Assert.Equal(AuditMethod.InvalidRequest, (await ChangeAsync(on, _agent, "work/Old", ItemChangeRules.MoveToRecycleBin)).Method);
        Assert.Equal((0, 0), (Cards, _channel.ToolQuestions.Count));
    }

    /// <summary>An item a tool saved can be deleted for good by the tool alone, and what another program saves under its name isn't marked as the tool's.</summary>
    [Fact]
    public async Task Only_the_tool_deletes_for_good_what_it_saved()
    {
        Set(Settings(new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes, Maker = "anthropic" }));
        var tool = await AttachAsync(_run, _anthropic, _agent);
        var stranger = await AttachAsync(_otherRun, "ANOTHERTEAM", _agent);
        Assert.Equal(AuditDecision.Granted, (await SaveAsync(tool, _agent, "work/Mine", "password")).Decision);
        Assert.Equal(AuditDecision.Granted, (await SaveAsync(stranger, _agent, "work/Theirs", "password")).Decision);
        Assert.Equal((_agent, null), (_vault.AgentThatCreated(new EntryName("work", "Mine")), _vault.AgentThatCreated(new EntryName("work", "Theirs"))));

        Assert.Equal(AuditDecision.Denied, (await ChangeAsync(stranger, _agent, "work/Mine", ItemChangeRules.Delete)).Decision);
        Assert.Equal("invalid-request", LoggedMethod());
        Assert.Equal(AuditMethod.InvalidRequest, (await ChangeAsync(tool, _agent, "work/Theirs", ItemChangeRules.Delete)).Method);
        Assert.Equal(AuditDecision.Granted, (await ChangeAsync(tool, _agent, "work/Mine", ItemChangeRules.Delete)).Decision);
    }

    /// <summary>The first item a tool nobody can check saves on a card whose Always allow is what ties its run is marked as created by it, so it can delete it for good.</summary>
    [Theory]
    [InlineData(ApprovalAnswer.AlwaysAllowed, _uncheckable)]
    [InlineData(ApprovalAnswer.ApprovedOnce, null)]
    public async Task An_item_saved_on_the_card_that_ties_a_run_is_the_tools(ApprovalAnswer answer, string? creator)
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_uncheckable) { Confirmed = AgentConfirmation.Yes }] }));
        var on = await AttachAsync(_run, null, _uncheckable);
        _channel.Answer = answer;

        Assert.Equal(AuditDecision.Granted, (await SaveAsync(on, _uncheckable, "work/Mine", "password")).Decision);

        Assert.Equal(creator, _vault.AgentThatCreated(new EntryName("work", "Mine")));
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.Equal(creator is null ? AuditDecision.Denied : AuditDecision.Granted, (await ChangeAsync(on, _uncheckable, "work/Mine", ItemChangeRules.Delete)).Decision);
    }

    /// <summary>A change that finds the settings are no longer what it was chosen for gives them back as they were: nothing is saved or counted, and the log has it as refused.</summary>
    [Fact]
    public void A_change_that_no_longer_fits_is_not_kept_or_logged_as_one()
    {
        Set(Settings(TestRules.Theirs(_agent)));
        var (kept, vault) = (File.ReadAllBytes(RulesPath), File.ReadAllBytes(VaultPath));

        var reply = _server.Authority.ChangeRules(_agent, rules => rules, "keypaste app", out _);

        Assert.False(reply.Changed);
        Assert.Equal(kept, File.ReadAllBytes(RulesPath));
        Assert.Equal(vault, File.ReadAllBytes(VaultPath));
        Assert.Equal("denied", _log.Lines()[^1].GetProperty("decision").GetString());
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
    }

    /// <summary>What a program saves under a tool's name is marked as that tool's only where the tool's yeses count for it, and no other program can delete for good what the tool saved.</summary>
    [Theory]
    [InlineData(Asker.ItsMakers, true)]
    [InlineData(Asker.ItsRun, true)]
    [InlineData(Asker.AnyProgram, true)]
    [InlineData(Asker.AnotherRun, false)]
    [InlineData(Asker.UnknownMaker, false)]
    [InlineData(Asker.AnyButDiffers, false)]
    [InlineData(Asker.NotTheirs, false)]
    [InlineData(Asker.Differs, false)]
    public async Task Only_a_program_the_yeses_count_for_saves_as_the_tool(Asker asker, bool isTheTool)
    {
        var (run, signer, agent) = Prepare(asker);
        var on = await AttachAsync(run, signer, agent);
        EntryName its = new("work", "Its");
        _vault.AddEntry(new VaultEntry { GroupPath = its.GroupPath, Title = its.Title, Password = "made up" });
        _vault.MarkAgentCreated(its, agent!);
        _vault.Save();

        Assert.Equal(AuditDecision.Granted, (await SaveAsync(on, agent, "work/Mine", "password")).Decision);

        Assert.Equal(isTheTool ? agent : null, _vault.AgentThatCreated(new EntryName("work", "Mine")));
        Assert.Equal(isTheTool ? AuditDecision.Granted : AuditDecision.Denied, (await ChangeAsync(on, agent, "work/Its", ItemChangeRules.Delete)).Decision);
    }

    /// <summary>An Allow that lifts a Never for the tool lifts it for no other program.</summary>
    [Fact]
    public async Task An_Allow_that_lifts_a_Never_lifts_it_for_the_tool_alone()
    {
        AccessPlace github = new() { Item = _vault.EntryUuid(new EntryName("work", "GitHub")) };
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes, Maker = "anthropic" }] })
            .Saying(AccessActions.Read, AccessRule.Block).SayingIn(_vault, AccessActions.Read, AccessRule.Allow, github, agent: _agent));

        Assert.Equal(AuditMethod.Allowed, (await ReadAsync(_run, _anthropic)).Method);
        Assert.Equal(AuditDecision.Denied, (await ReadAsync(_otherRun, "ANOTHERTEAM")).Decision);
        Assert.Equal("blocked", LoggedMethod());
        Assert.Equal(AuditDecision.Denied, (await ReadAsync(_otherRun, null)).Decision);
        Assert.Equal("blocked", LoggedMethod());
        Assert.Equal(0, Cards);
    }

    /// <summary>
    /// All agents are refused a project and asked in one environment of it, and the tool has a wider Allow of its own, so the tool is refused
    /// there too. A program under its name that the Allow doesn't count for is refused by every way in as well, and nobody is asked.
    /// </summary>
    [Theory]
    [InlineData(Asker.ItsMakers)]
    [InlineData(Asker.ItsRun)]
    [InlineData(Asker.AnyProgram)]
    [InlineData(Asker.AnotherRun)]
    [InlineData(Asker.UnknownMaker)]
    [InlineData(Asker.NotTheirs)]
    [InlineData(Asker.Differs)]
    [InlineData(Asker.AnyButDiffers)]
    public async Task What_the_tool_is_refused_beside_its_Allow_every_program_under_its_name_is_refused(Asker asker)
    {
        var (run, signer, agent) = Prepare(asker, allows: false);
        Set(rules => RefusedBesideAnAllow(rules, agent!));
        var on = await AttachAsync(run, signer, agent);
        List<string?> got = [];

        await ReadOnAsync(on, ProjectItem, agent, field: "API_KEY");
        got.Add(LoggedMethod());
        await ValueAsync(on, agent);
        got.Add(LoggedMethod());
        await SetAsync(on, agent, new SetItem(ProjectItem, "API_KEY"), new SetItem(ProjectItem, "OTHER_KEY"));
        got.Add(LoggedMethod());
        await RunAsync(on, agent);
        got.Add(LoggedMethod());
        await _server.Authority.SaveAsync(new SaveRequest { Project = "acme", Environment = "dev", Key = "NEW_KEY", Value = "made up", Reason = "rotate", Exposure = ["**"], ClientLabel = agent, Vault = VaultPath, Session = on.Session }, on.Connection, Token);
        got.Add(LoggedMethod());
        await ChangeAsync(on, agent, ProjectItem, ItemChangeRules.MoveToRecycleBin);
        got.Add(LoggedMethod());

        Assert.All(got, method => Assert.Equal("blocked", method));
        Assert.Equal((0, 0), (Cards, _channel.ToolQuestions.Count));
    }

    /// <summary>In a read-only vault nobody is asked whether it is still their tool, and what the tool is refused stays refused.</summary>
    [Fact]
    public async Task What_the_tool_is_refused_beside_its_Allow_stays_refused_in_a_read_only_vault()
    {
        Set(rules => RefusedBesideAnAllow(Shown(rules with { Agents = [new KnownAgent(_agent)] }), _agent));
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);
        var on = await AttachAsync(_run, _anthropic, _agent);

        Assert.Equal(AuditMethod.OutOfScope, (await ReadOnAsync(on, ProjectItem, _agent, field: "API_KEY")).Method);
        Assert.Equal(AuditMethod.OutOfScope, (await ValueAsync(on, _agent)).Method);
        Assert.Equal(AuditMethod.OutOfScope, (await RunAsync(on, _agent)).Method);
        Assert.Equal((0, 0), (Cards, _channel.ToolQuestions.Count));
    }

    /// <summary>A program without a name goes by all agents alone, so it is asked where they are.</summary>
    [Fact]
    public async Task A_program_without_a_name_is_asked_where_all_agents_are()
    {
        Set(rules => RefusedBesideAnAllow(Shown(rules with { Agents = [TestRules.Theirs(_agent)] }), _agent));
        await ValueAsync(await AttachAsync(_run, null, null), null);

        Assert.Equal(("prompt", 1), (LoggedMethod(), Cards));
    }

    /// <summary>The bridge's word on the run counts only while the system says that run goes on.</summary>
    [Fact]
    public async Task A_run_that_has_ended_is_no_run()
    {
        Set(rules => Shown(rules with { Agents = [new KnownAgent(_agent) { Confirmed = AgentConfirmation.Yes }] }));
        _ended.Add(_run);
        await AttachAsync(_run, null, _agent);

        Assert.Equal((AllowHolds.NotConnected, 1), (_server.Authority.StandingOf(_agent)!.Allows, _server.Authority.StandingOf(_agent)!.Connected));
    }

    private sealed record Attached(string Connection, string Session);

    private string ConnectionsPath => Path.Combine(_directory, "agent-connections.json");

    private string RulesPath => AgentRulesFile.For(_directory, Identity).Path;

    private (InputPeer Run, string? Signer, string? Agent) Prepare(Asker asker, bool allows = true)
    {
        KnownAgent agent = new(asker is Asker.ItsRun or Asker.AnotherRun or Asker.NotTheirs ? _uncheckable : _agent) { Confirmed = AgentConfirmation.Yes };
        agent = asker switch
        {
            Asker.ItsMakers or Asker.Differs or Asker.UnknownMaker => agent with { Maker = "anthropic" },
            Asker.AnyProgram or Asker.AnyButDiffers => agent with { IsAnyProgram = true },
            Asker.NotTheirs => agent with { Confirmed = AgentConfirmation.No },
            _ => agent with { Run = _run },
        };
        Set(allows ? Settings(agent) : rules => Shown(rules with { Agents = [agent] }));

        if (asker == Asker.NotConnected)
        {
            Set(rules => rules with { Agents = [] });
        }

        return (asker == Asker.AnotherRun ? _otherRun : _run, asker switch { Asker.ItsMakers => _anthropic, Asker.Differs or Asker.AnyButDiffers => "ANOTHERTEAM", _ => null }, asker == Asker.NoName ? null : agent.Name);
    }

    /// <summary>The agent and all agents with an Allow for each thing, and the agent refused one item.</summary>
    private Func<AgentRules, AgentRules> Settings(KnownAgent agent) => rules => new[] { AccessActions.Read, AccessActions.Commands, AccessActions.Save, AccessActions.Edit }
        .Aggregate(
            Shown(rules with { Agents = [agent] }).Saying(AccessActions.Read, AccessRule.Allow)
                .SayingIn(_vault, AccessActions.Read | AccessActions.Use, AccessRule.Block, new AccessPlace { Item = _vault.EntryUuid(new EntryName("home", "Bank")) }, agent: agent.Name),
            (held, action) => held.Saying(action, AccessRule.Allow, agent: agent.Name));

    private AgentRules RefusedBesideAnAllow(AgentRules rules, string agent)
    {
        const AccessActions every = AccessActions.Read | AccessActions.Use | AccessActions.Make | AccessActions.Save | AccessActions.Edit | AccessActions.Replace;
        ProjectVariables.Set(_vault, "acme", "OTHER_KEY", "made up");
        var dev = TestRules.Environment(_vault, "acme", "dev");
        return rules.SayingIn(_vault, every, AccessRule.Block, dev with { Stage = null })
            .SayingIn(_vault, every, AccessRule.Ask, dev)
            .SayingIn(_vault, every & ~AccessActions.WebRequests, AccessRule.Allow, new AccessPlace { Stages = StageKind.Any }, agent: agent);
    }

    /// <summary>The item that holds the project's keys.</summary>
    private static string ProjectItem => ProjectVariables.Home("acme", "dev") is var name ? $"{name.GroupPath}/{name.Title}" : string.Empty;

    private static AgentRules Shown(AgentRules rules) => rules with { Sentences = rules.Sentences.Reading().Shown() };

    private AgentRuns NewProcess() => new(run => !_ended.Contains(run));

    private void Unlock(TimeProvider? clock = null)
    {
        _lifetime?.End();
        _server?.Dispose();
        _lifetime = new SessionLifetime();
        var lifetime = _lifetime;
        _rules = new SealedAgentRules(AgentRulesFile.For(_directory, Identity), () => _vault, lifetime.RulesWrite, Saved, runs: _runs);
        _server = SessionServer.Build(new SessionServerOptions
        {
            Vault = Identity,
            Lifetime = lifetime,
            CurrentLifetime = () => lifetime,
            UnlockedFor = asked => asked.IsLive ? _vault : null,
            Channel = _channel,
            Rules = _rules,
            Runs = _runs,
            Clock = clock ?? TimeProvider.System,
            Audit = () => _log.Log,
            WriteEdit = (_, edit) => Saved(edit),
        });
    }

    private void Set(Func<AgentRules, AgentRules> change) => Assert.True(_rules.TryChange(change, out var problem), problem);

    private void AllowInTheApp(AccessActions actions, string agent = _agent) =>
        Assert.True(_server.Authority.ChangeRules(agent, rules => rules.Saying(actions, AccessRule.Allow, agent: agent), "keypaste app", out var said).Changed, said);

    private AgentRules Read()
    {
        Assert.True(_rules.TryRead(out var rules, out var problem), problem);
        Assert.Null(_rules.Ignored);
        return rules;
    }

    private async ValueTask<Attached> AttachAsync(InputPeer run, string? signer, string? agent, string? bridge = null, CallerSignature? signature = null)
    {
        PipeCaller.Current = new AuditCaller(900, "/usr/local/bin/keypaste", null, null)
        {
            Asker = new AuditCaller(run.Pid, "/opt/tool", signature ?? (signer is null ? null : CallerSignature.Valid), signer),
        };
        PipeCaller.CurrentRun = run;
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _server.Authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", agent) { Folder = "~/code/shopfront" }, Bridge = bridge }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);
        return new Attached(connection, attached.Session!);
    }

    private async ValueTask<CredentialReply> ReadAsync(InputPeer run, string? signer, CallerSignature? signature = null, string agent = _agent) =>
        await ReadOnAsync(await AttachAsync(run, signer, agent, signature: signature), "work/GitHub", agent);

    private ValueTask<CredentialReply> ReadOnAsync(Attached on, string entry, string? agent, bool waits = true, string field = "password") => _server.Authority.RequestAsync(
        new CredentialRequest { Entry = entry, Field = field, Reason = "push", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = agent, Vault = VaultPath, Session = on.Session, Waits = waits },
        on.Connection,
        Token);

    private ValueTask<ValueReply> ValueAsync(Attached on, string? agent) => _server.Authority.RequestValueAsync(
        new ValueRequest { Project = "acme", Stage = "dev", Variable = "API_KEY", Reason = "deploy", Exposure = ["**"], ClientLabel = agent, Vault = VaultPath, Session = on.Session },
        on.Connection,
        Token);

    private ValueTask<SetReply> SetAsync(Attached on, string? agent, params SetItem[] items) => _server.Authority.RequestSetAsync(
        new SetRequest { Items = items, Reason = "push", Exposure = ["**"], ClientLabel = agent, Vault = VaultPath, Session = on.Session },
        on.Connection,
        Token);

    private ValueTask<RunReply> RunAsync(Attached on, string? agent) => _server.Authority.ReleaseRunAsync(
        new RunRequest
        {
            Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
            Command = ["npm", "run", "migrate"],
            Directory = _directory,
            Project = "acme",
            Reason = "migrate",
            Exposure = ["**"],
            ClientLabel = agent,
            Vault = VaultPath,
            Session = on.Session,
        },
        on.Connection,
        Token);

    private ValueTask<SaveReply> SaveAsync(Attached on, string? agent, string item, string field) => _server.Authority.SaveAsync(
        new SaveRequest { Item = item, Field = field, Value = "a made-up token", Reason = "rotate", Exposure = ["**"], ClientLabel = agent, Vault = VaultPath, Session = on.Session },
        on.Connection,
        Token);

    private ValueTask<ItemChangeReply> ChangeAsync(Attached on, string? agent, string entry, string change) => _server.Authority.ChangeItemAsync(
        new ItemChangeRequest { Entry = entry, Change = change, Reason = "unused", Exposure = ["**"], ClientLabel = agent, Vault = VaultPath, Session = on.Session },
        on.Connection,
        Token);

    /// <summary>How the last request was decided, which a program that is told no names isn't told.</summary>
    private string? LoggedMethod() => _log.Lines()[^1].GetProperty("method").GetString();

    private static async Task WaitForAsync(Func<bool> holds)
    {
        for (var tries = 0; !holds(); tries++)
        {
            Assert.True(tries < 500, "it didn't happen in ten seconds");
            await Task.Delay(20, Token);
        }
    }

    private AgentSave Saved(Func<Vault, bool> edit)
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    }
}
