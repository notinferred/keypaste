using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste agents</c> lists the rules Every agent follows, then the agents this computer knows; <c>set</c>, <c>forget</c> and
/// <c>rm</c> change them in the vault's rules, through the process holding the vault, which asks the person before Every agent's
/// run goes on; every run is still asked.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AgentsVerbTests : IDisposable
{
    private readonly CliHarness _harness = new();

    public AgentsVerbTests() => _harness.Environment[VaultLocator.EnvironmentVariable] = _harness.VaultPath;

    public void Dispose() => _harness.Dispose();

    private string Home => _harness.Environment[KeypasteHome.EnvironmentVariable];

    private AgentRulesFile Rules => RulesOf(_harness.VaultPath);

    private AgentRulesFile RulesOf(string vault) => AgentRulesFile.For(Home, VaultIdentity.Of(KeypasteHome.Resolve(Home), vault));

    /// <summary>Each vault keeps its own rules, so a change named for one vault leaves another's as they were.</summary>
    [Fact]
    public void A_change_for_one_vault_leaves_another_vaults_rules_alone()
    {
        var acme = Path.Combine(Path.GetDirectoryName(_harness.VaultPath)!, "acme.kdbx");

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "claude-code", "note=block", "--vault", acme));

        Assert.True(RulesOf(acme).TryRead(out var work, out var problem), problem);
        Assert.Equal(AccessRule.Block, work.RuleFor(new RuledType(FieldType.Note), "claude-code"));
        Assert.False(File.Exists(Rules.Path));
    }

    [Fact]
    public void With_no_vault_named_or_chosen_it_says_to_name_one()
    {
        _harness.Environment.Remove(VaultLocator.EnvironmentVariable);

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("agents"));

        Assert.Contains("vault", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void With_no_file_it_lists_every_type_at_its_default_and_writes_nothing()
    {
        _harness.AssertExit(ExitCode.Success, _harness.Run("agents"));

        Assert.Matches(@"text\s+allow\s+the value", _harness.Out);
        Assert.Matches(@"secret\s+ask\s+the value", _harness.Out);
        Assert.Matches(@"otp\s+ask\s+current code only", _harness.Out);
        Assert.Matches(@"setup-key\s+block", _harness.Out);
        Assert.Matches(@"private-key\s+block", _harness.Out);
        Assert.False(File.Exists(Rules.Path));
    }

    /// <summary>With the vault held, the owner makes and seals the change, and records it; turning a run on is asked first, turning it off is not.</summary>
    [Fact]
    public async Task Run_on_and_off_go_to_the_process_holding_the_vault()
    {
        await using var owner = SessionOwner.Start(_harness, records: true);
        owner.Asked.Change = ApprovalAnswer.ApprovedOnce;

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "claude-code", "--run", "on", "--vault", _harness.VaultPath));
        var asked = Assert.Single(owner.Asked.Changes);
        Assert.Equal(("claude-code", "keypaste agents set --run on"), (asked.Item, asked.Command));
        Assert.Equal(["run commands: Every agent's off becomes its own on, each run still asked"], asked.Changes);
        Assert.True(owner.Settings.Rules.Runs("claude-code"));
        Assert.Contains("run on; each run is still asked; sealed by the keypaste app", _harness.Err, StringComparison.Ordinal);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "claude-code", "--run", "off", "--vault", _harness.VaultPath));
        Assert.Single(owner.Asked.Changes);
        Assert.False(owner.Settings.Rules.Runs("claude-code"));
    }

    /// <summary>
    /// Setting an agent's Block to Ask would give it a kind it never got, so the process holding the vault lists what loosens and asks
    /// first; a refusal changes nothing, and an allowed set is logged as the person's answer.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Set_that_loosens_goes_on_only_once_the_person_allows_it(bool allows)
    {
        await using var owner = SessionOwner.Start(_harness, records: true);
        var rules = AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block, "claude-code");
        owner.Settings.Rules = rules;
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(rules, seal: null, out var problem), problem);
        owner.Asked.Change = allows ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _harness.AssertExit(allows ? ExitCode.Success : ExitCode.Refused, _harness.Run("agents", "set", "claude-code", "note=ask", "--vault", _harness.VaultPath));

        var asked = Assert.Single(owner.Asked.Changes);
        Assert.Equal(("claude-code", "keypaste agents set note=ask"), (asked.Item, asked.Command));
        Assert.Equal(["notes: Block becomes Ask for claude-code"], asked.Changes);
        Assert.Contains("will ask you to allow this change", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(allows ? AccessRule.Ask : AccessRule.Block, owner.Settings.Rules.RuleFor(new RuledType(FieldType.Note), "claude-code"));
        var line = Assert.Single(File.ReadAllLines(KeypasteHome.AuditPath(Home)), line => line.Contains("\"claude-code\"", StringComparison.Ordinal));
        Assert.Contains(allows ? "\"method\":\"prompt\"" : "\"decision\":\"denied\"", line, StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"terminal\"", line, StringComparison.Ordinal);
        Assert.Contains("\"args\":{\"agent\":\"claude-code\"}", line, StringComparison.Ordinal);
    }

    /// <summary>Setting an agent's Ask to Block gives it less, so it is made without asking and logged as a rules change.</summary>
    [Fact]
    public async Task Set_that_narrows_is_made_without_asking()
    {
        await using var owner = SessionOwner.Start(_harness, records: true);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "claude-code", "note=block", "--vault", _harness.VaultPath));

        Assert.Empty(owner.Asked.Changes);
        Assert.Equal(AccessRule.Block, owner.Settings.Rules.RuleFor(new RuledType(FieldType.Note), "claude-code"));
        Assert.Contains("\"method\":\"rules-changed\"", File.ReadAllText(KeypasteHome.AuditPath(Home)), StringComparison.Ordinal);
    }

    /// <summary>With nothing holding the vault nobody can be asked, so a set that loosens is refused and the file is left as it was.</summary>
    [Fact]
    public void Set_that_loosens_is_refused_with_nothing_holding_the_vault()
    {
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block, "claude-code"), seal: null, out var problem), problem);
        var before = File.ReadAllText(Rules.Path);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "note=ask"));

        Assert.Contains("holds only once you allow it in the keypaste app", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    /// <summary>With nothing holding the vault, a change another keypaste is making or left part-way through is not written over.</summary>
    [Theory]
    [InlineData(".lock", "another keypaste is changing these agent rules")]
    [InlineData(".next", "stopped part-way through")]
    public void A_change_under_way_or_stopped_is_not_written_over(string suffix, string said)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Rules.Path)!);
        Assert.True(Rules.TryWrite(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block, "claude-code"), seal: null, out var problem), problem);
        var before = File.ReadAllText(Rules.Path);

        using (new FileStream(Rules.Path + suffix, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "text=block"));
        }

        Assert.Contains(said, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    /// <summary>
    /// Every agent's run goes on only once the person at the process holding the vault allows it, asked as a terminal's edit is;
    /// a refusal changes nothing, and each answer is recorded.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_agents_run_goes_on_only_once_the_person_allows_it(bool allows)
    {
        await using var owner = SessionOwner.Start(_harness, records: true);
        owner.Asked.Change = allows ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _harness.AssertExit(allows ? ExitCode.Success : ExitCode.Refused, _harness.Run("agents", "set", "--every", "--run", "on", "--vault", _harness.VaultPath));

        var asked = Assert.Single(owner.Asked.Changes);
        Assert.Equal(("Every agent", "keypaste agents set --every --run on"), (asked.Item, asked.Command));
        Assert.Equal(allows, owner.Settings.Rules.EveryAgentRuns);
        Assert.Equal(allows, owner.Settings.Rules.Runs("claude-code"));
        Assert.Contains(allows ? "Every agent · run on" : "a person refused this change", _harness.Err, StringComparison.Ordinal);
        var line = Assert.Single(File.ReadAllLines(KeypasteHome.AuditPath(Home)), line => line.Contains("\"every agent\"", StringComparison.Ordinal));
        Assert.Contains(allows ? "\"decision\":\"granted\"" : "\"decision\":\"denied\"", line, StringComparison.Ordinal);
    }

    /// <summary>Turning Every agent's run off releases nothing, so it is made without asking anybody.</summary>
    [Fact]
    public async Task Every_agents_run_goes_off_without_asking()
    {
        await using var owner = SessionOwner.Start(_harness);
        owner.Settings.Rules = AgentRules.Defaults with { EveryAgentRuns = true };

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "--every", "--run", "off", "--vault", _harness.VaultPath));

        Assert.Empty(owner.Asked.Changes);
        Assert.False(owner.Settings.Rules.EveryAgentRuns);
    }

    /// <summary>With nothing holding the vault, nobody can be asked, so Every agent's run stays off and nothing is written.</summary>
    [Fact]
    public void Every_agents_run_is_not_turned_on_with_nothing_holding_the_vault()
    {
        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "--every", "--run", "on"));

        Assert.Contains("only the app can seal", _harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(Rules.Path));
    }

    /// <summary>The list starts with Every agent's rules, its run among them, and an agent without a switch of its own shows Every agent's; --every lists only those.</summary>
    [Fact]
    public void The_list_shows_every_agents_rules_first_and_every_narrows_it_to_them()
    {
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite((AgentRules.Defaults with { EveryAgentRuns = true }).WithRun("claude-code", run: null).WithRun("cursor", run: false), seal: null, out var problem), problem);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents"));
        var all = _harness.Out;
        _harness.ResetOutput();
        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "ls", "--every"));
        var every = _harness.Out;
        _harness.ResetOutput();
        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "--every", "--json"));

        Assert.True(all.IndexOf("EVERY AGENT", StringComparison.Ordinal) < all.IndexOf("AGENT  ", StringComparison.Ordinal), all);
        Assert.Matches(@"run commands\s+on", all);
        Assert.Matches(@"claude-code\s+on, as every agent", all);
        Assert.Matches(@"(?m)cursor\s+off\r?$", all);
        Assert.Contains("run commands", every, StringComparison.Ordinal);
        Assert.DoesNotContain("claude-code", every, StringComparison.Ordinal);
        Assert.Contains("{\"kind\":\"run\",\"rule\":\"on\"}", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("\"kind\":\"agent\"", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>With nothing holding the vault, a change for less leaves sealed rules as they are, since writing them unsealed would end them all.</summary>
    [Fact]
    public void With_nothing_holding_the_vault_sealed_rules_are_left()
    {
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block), seal: new string('a', 64), out var problem), problem);
        var before = File.ReadAllText(Rules.Path);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "text=block"));

        Assert.Contains("unlock the vault in the keypaste app", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    /// <summary>Rules that are ignored start over only once the person at the process holding the vault allows it, and never with no such process.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ignored_rules_start_over_only_once_the_person_allows_it(bool allows)
    {
        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "start-over"));
        Assert.Contains("Unlock the vault in the keypaste app", _harness.Err, StringComparison.Ordinal);

        await using var owner = SessionOwner.Start(_harness, records: true);
        owner.Settings.Rules = AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block);
        owner.Settings.Ignored = SealedAgentRules.IgnoredText;
        owner.Asked.Change = allows ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _harness.AssertExit(allows ? ExitCode.Success : ExitCode.Refused, _harness.Run("agents", "start-over", "--vault", _harness.VaultPath));

        var asked = Assert.Single(owner.Asked.Changes);
        Assert.Equal(("Every agent", "keypaste agents start-over"), (asked.Item, asked.Command));
        Assert.Contains(asked.Changes, change => change.Contains("the old rules file is kept", StringComparison.Ordinal));
        Assert.Equal(allows ? null : SealedAgentRules.IgnoredText, owner.Settings.Ignored);
        Assert.Equal(allows ? AccessRule.Ask : AccessRule.Block, owner.Settings.Rules.ForTarget(new RuledType(FieldType.Note)).Rule);
    }

    /// <summary>With nothing holding the vault, nothing can be sealed: turning run on is refused, and a change for less is written unsealed, which no owner follows.</summary>
    [Fact]
    public void With_nothing_holding_the_vault_only_less_is_written_and_unsealed()
    {
        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "--run", "on"));
        Assert.Contains("only the app can seal", _harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(Rules.Path));

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "claude-code", "--run", "off"));
        Assert.True(Rules.TryReadFile(out var read, out var problem), problem);
        Assert.Null(read.Seal);
        Assert.Contains("written unsealed", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("\"method\":\"rules-changed\"", File.ReadAllText(KeypasteHome.AuditPath(Home)), StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"terminal\"", File.ReadAllText(KeypasteHome.AuditPath(Home)), StringComparison.Ordinal);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents"));
        Assert.Contains("is not sealed, so keypaste ignores it", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>An app that is there and turns the command away may hold the vault and its sealed rules, so not even a change for less is written.</summary>
    [Theory]
    [InlineData("set", "claude-code", "--run", "off")]
    [InlineData("set", "claude-code", "--run", "on")]
    [InlineData("rm", "claude-code")]
    public void With_the_app_out_of_reach_nothing_is_written(params string[] change)
    {
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Allow, "claude-code"), seal: null, out var problem), problem);
        var before = File.ReadAllText(Rules.Path);
        var pipe = ServedOwner.NewPipeName();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = pipe;
        using var app = new RefusingPipe(pipe);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run(["agents", .. change]));

        Assert.Contains("can't reach the keypaste app, so nothing was changed", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("no keypaste app", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    /// <summary>An app that has the vault and isn't listening where the command looks holds its sealed rules as much as one that turns it away.</summary>
    [Fact]
    public void With_the_vault_held_by_an_app_that_is_not_listening_nothing_is_written()
    {
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Allow, "claude-code"), seal: null, out var problem), problem);
        var before = File.ReadAllText(Rules.Path);
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = ServedOwner.NewPipeName();
        using var held = _harness.HoldAsTheApp();

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "--run", "off"));

        Assert.Contains("can't reach the keypaste app, so nothing was changed", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    /// <summary>A socket a crash left where a locked app listens is no app within reach, so the claim still counts.</summary>
    [Fact]
    public void With_the_vault_held_by_an_app_and_a_dead_socket_for_a_locked_one_nothing_is_written()
    {
        var before = WrittenRules();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = ServedOwner.NewPipeName();
        using var held = _harness.HoldAsTheApp();
        using var left = new LeftSocket(LockedAppEndpoint.NameFor(held.Vault));

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "--run", "off"));

        Assert.Contains("can't reach the keypaste app, so nothing was changed", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    /// <summary>An app within reach that is still unlocking the vault, or saving after a lock, holds it: its sealed rules are not replaced here.</summary>
    [Fact]
    public void With_the_vault_held_by_an_app_still_unlocking_it_nothing_is_written()
    {
        var before = WrittenRules();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = ServedOwner.NewPipeName();
        using var held = _harness.HoldAsTheApp();
        using var app = LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(held.Vault), held.Vault, new WaitingToUnlock(TimeProvider.System), _ => { }, _ => { }, TimeProvider.System);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "--run", "off"));

        Assert.Contains("the keypaste app still has this vault, so nothing was changed", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    /// <summary>What a crashed app leaves, its name, its freed claim and its sockets, holds nobody back.</summary>
    [Fact]
    public void With_only_what_a_crashed_app_left_a_change_for_less_is_written()
    {
        var before = WrittenRules();
        var held = _harness.HoldAsTheApp();
        var name = Path.Combine(Home, VaultClaim.DirectoryName, held.Vault.Key + ".owner");
        var said = File.ReadAllText(name);
        held.Dispose();
        File.WriteAllText(name, said);
        var pipe = ServedOwner.NewPipeName();
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = pipe;
        using var left = new LeftSocket(pipe);
        using var leftLocked = new LeftSocket(LockedAppEndpoint.NameFor(held.Vault));

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "claude-code", "--run", "off"));

        Assert.NotEqual(before, File.ReadAllText(Rules.Path));
    }

    private string WrittenRules()
    {
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Allow, "claude-code"), seal: null, out var problem), problem);
        return File.ReadAllText(Rules.Path);
    }

    /// <summary>The list shows each agent's own rules and the answers kept for it, each by the key forget takes.</summary>
    [Fact]
    public void The_list_shows_an_agents_own_rules_and_kept_answers_by_their_keys()
    {
        var answer = new RememberedAnswer("claude-code", "0123456789abcdef0123456789abcdef", "password", AccessRule.Allow);
        var pick = new RememberedPick("claude-code", "services/Mail", "password", "fedcba9876543210fedcba9876543210");
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(AgentRules.Defaults.Ruling(FieldType.Note, AccessRule.Block, "claude-code").Remembering(answer, confirmed: true).Remembering(pick, confirmed: true), seal: null, out var problem), problem);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents"));
        var text = _harness.Out;
        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "--json"));

        Assert.Matches(@"note\s+claude-code\s+every\s+every\s+block", text);
        Assert.Contains($"{AgentRules.KeyOf(answer)}  always allows password of item 0123456789abcdef0123456789abcdef", text, StringComparison.Ordinal);
        Assert.Contains($"{AgentRules.KeyOf(pick)}  always picks item fedcba9876543210fedcba9876543210 for password of services/Mail", text, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"rule\",\"type\":\"note\",\"agent\":\"claude-code\",\"project\":null,\"this_vault\":false,\"rule\":\"block\"", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("{\"kind\":\"type\",\"type\":\"otp\",\"rule\":\"ask\",\"release\":\"current-code\"}", _harness.Out, StringComparison.Ordinal);
        Assert.Contains($"\"key\":\"{AgentRules.KeyOf(pick)}\"", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>An answer for an attachment and one for a text field spelled like it say which they are, in words and in JSON.</summary>
    [Fact]
    public void The_list_says_whether_an_answer_is_for_an_attachment_or_a_field_spelled_like_it()
    {
        const string item = "0123456789abcdef0123456789abcdef";
        Directory.CreateDirectory(Home);
        var rules = AgentRules.Defaults
            .Remembering(new RememberedAnswer("claude-code", item, RequestSubject.OfAttachment("notes.txt"), AccessRule.Allow), confirmed: true)
            .Remembering(new RememberedAnswer("claude-code", item, "attachment:notes.txt", AccessRule.Allow), confirmed: true);
        Assert.True(Rules.TryWrite(rules, seal: null, out var problem), problem);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents"));
        var text = _harness.Out;
        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "--json"));

        Assert.Contains($"always allows attachment notes.txt of item {item}", text, StringComparison.Ordinal);
        Assert.Contains($"always allows field attachment:notes.txt of item {item}", text, StringComparison.Ordinal);
        Assert.Contains("\"field\":\"attachment:notes.txt\",\"attachment\":true", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("\"field\":\"attachment:notes.txt\",\"attachment\":false", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>With the vault held, a set and a forget are made by the owner; one that would give more is refused.</summary>
    [Fact]
    public async Task Set_and_forget_go_to_the_process_holding_the_vault_and_give_less_only()
    {
        await using var owner = SessionOwner.Start(_harness, records: true);
        var answer = new RememberedAnswer("claude-code", "0123456789abcdef0123456789abcdef", "password", AccessRule.Allow);
        owner.Settings.Rules = AgentRules.Defaults.Allowing(FieldType.OneTimeCode).Remembering(answer, confirmed: true);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "set", "claude-code", "otp=block", "--vault", _harness.VaultPath));
        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "otp=every", "--vault", _harness.VaultPath));
        Assert.Contains("only the app sets", _harness.Err, StringComparison.Ordinal);
        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "forget", "claude-code", AgentRules.KeyOf(answer), "--vault", _harness.VaultPath));

        Assert.Equal(AccessRule.Block, owner.Settings.Rules.RuleFor(new RuledType(FieldType.OneTimeCode), "claude-code"));
        Assert.Empty(owner.Settings.Rules.Answers);
        Assert.Contains("sealed by the keypaste app", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("set", "password=allow")]
    [InlineData("set", "notes=block")]
    [InlineData("set", "private-key=ask")]
    [InlineData("set", "password")]
    [InlineData("forget", "0123456789ab")]
    public void A_set_or_forget_that_cannot_be_made_from_a_terminal_writes_nothing(string verb, string value)
    {
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("agents", verb, "claude-code", value));

        Assert.False(File.Exists(Rules.Path));
    }

    /// <summary>
    /// Removing an agent whose own Block stands under Every agent's Allow would release that kind unasked, so the process holding
    /// the vault lists what loosens and asks first; a refusal changes nothing, and an allowed removal is logged as the person's answer.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Remove_that_loosens_goes_on_only_once_the_person_allows_it(bool allows)
    {
        await using var owner = SessionOwner.Start(_harness, records: true);
        var rules = AgentRules.Defaults.Allowing(FieldType.Note).Ruling(FieldType.Note, AccessRule.Block, "claude-code");
        owner.Settings.Rules = rules;
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(rules, seal: null, out var problem), problem);
        owner.Asked.Change = allows ? ApprovalAnswer.ApprovedOnce : ApprovalAnswer.Denied;

        _harness.AssertExit(allows ? ExitCode.Success : ExitCode.Refused, _harness.Run("agents", "rm", "claude-code", "--vault", _harness.VaultPath));

        var asked = Assert.Single(owner.Asked.Changes);
        Assert.Equal(("claude-code", "keypaste agents rm"), (asked.Item, asked.Command));
        Assert.Contains("notes: its own Block becomes Allow", asked.Changes);
        Assert.Contains("will ask you to allow this change", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(allows ? null : AccessRule.Block, owner.Settings.Rules.RuleFor(new RuledType(FieldType.Note), "claude-code"));
        Assert.Equal(!allows, owner.Settings.Rules.Agents.Any(agent => agent.Name == "claude-code"));
        var line = Assert.Single(File.ReadAllLines(KeypasteHome.AuditPath(Home)), line => line.Contains("\"claude-code\"", StringComparison.Ordinal));
        Assert.Contains(allows ? "\"method\":\"prompt\"" : "\"decision\":\"denied\"", line, StringComparison.Ordinal);
    }

    /// <summary>Removing an agent that holds nothing stricter than Every agent's rules gives it nothing more, so it is made without asking.</summary>
    [Fact]
    public async Task Remove_that_loosens_nothing_is_made_without_asking()
    {
        await using var owner = SessionOwner.Start(_harness, records: true);
        var rules = AgentRules.Defaults.WithRun("claude-code", run: true).Ruling(FieldType.Note, AccessRule.Ask, "claude-code");
        owner.Settings.Rules = rules;
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite(rules, seal: null, out var problem), problem);

        _harness.AssertExit(ExitCode.Success, _harness.Run("agents", "rm", "claude-code", "--vault", _harness.VaultPath));

        Assert.Empty(owner.Asked.Changes);
        Assert.Empty(owner.Settings.Rules.Agents);
        Assert.Contains("\"method\":\"rules-changed\"", File.ReadAllText(KeypasteHome.AuditPath(Home)), StringComparison.Ordinal);
    }

    /// <summary>With nothing holding the vault nobody can be asked, so a removal that loosens is refused and the file is left as it was.</summary>
    [Fact]
    public void Remove_that_loosens_is_refused_with_nothing_holding_the_vault()
    {
        Directory.CreateDirectory(Home);
        Assert.True(Rules.TryWrite((AgentRules.Defaults with { EveryAgentRuns = true }).WithRun("claude-code", run: false), seal: null, out var problem), problem);
        var before = File.ReadAllText(Rules.Path);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "rm", "claude-code"));

        Assert.Contains("holds only once you allow it in the keypaste app", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Rules.Path));
    }

    [Fact]
    public void Remove_refuses_an_agent_this_computer_does_not_know()
    {
        _harness.AssertExit(ExitCode.UsageError, _harness.Run("agents", "rm", "claude-code"));
        Assert.Contains("knows no agent named claude-code", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("set", "claude-code")]
    [InlineData("set", "claude-code", "--run", "maybe")]
    [InlineData("set", "claude-code", "note=block", "--run", "on")]
    [InlineData("set", "*", "--run", "on")]
    [InlineData("set", "--run", "on")]
    [InlineData("set", "--every")]
    [InlineData("set", "--every", "note=block")]
    [InlineData("set", "claude-code", "--every", "--run", "on")]
    [InlineData("--run", "on")]
    [InlineData("rm")]
    public void An_unusable_change_is_refused_and_writes_nothing(params string[] arguments)
    {
        _harness.AssertExit(ExitCode.UsageError, _harness.Run(["agents", .. arguments]));

        Assert.False(File.Exists(Rules.Path));
    }

    [Fact]
    public void A_file_keypaste_cannot_read_is_named_and_left_as_it_is()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Rules.Path)!);
        File.WriteAllText(Rules.Path, "[[rules]]\npassword = \"sometimes\"\n");

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("agents", "set", "claude-code", "--run", "on"));

        Assert.Contains("line 2", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste agents start-over", _harness.Err, StringComparison.Ordinal);
        Assert.Equal("[[rules]]\npassword = \"sometimes\"\n", File.ReadAllText(Rules.Path));
    }
}
