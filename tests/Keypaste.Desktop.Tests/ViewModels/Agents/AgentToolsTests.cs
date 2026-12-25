using Keypaste.Core.Clients;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>Adding keypaste to a real tool's settings on a made-up computer: what is shown first is what then happens.</summary>
[Trait("Level", "Integration")]
public sealed class AgentToolsTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly FakeTools _computer;
    private readonly AppVaultSession _session;
    private readonly AgentTools _tools;
    private int _changes;

    public AgentToolsTests()
    {
        _computer = new FakeTools(_fixture.Home);
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_computer.Home, ".keypaste"));
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        _tools = new AgentTools(_session, _computer.Connector(), () => _changes++);
    }

    [Fact]
    public async Task The_command_shown_is_the_one_that_runs_and_nothing_runs_before()
    {
        _computer.ClaudeCode(connected: false);
        var (plan, problem) = await _tools.PlanAsync(Tool(McpClient.ClaudeCodeId));
        Assert.Null(problem);
        Assert.Empty(_computer.Runner.Changes);
        Assert.StartsWith("claude mcp add --scope user --transport stdio keypaste ", plan!.Lines, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', plan.Lines);
        Assert.Equal(plan.Lines, plan.Shown.Replace(" \\\n ", string.Empty, StringComparison.Ordinal).Replace("\n ", string.Empty, StringComparison.Ordinal));

        await plan.RunAsync();

        Assert.Equal(1, _changes);
        Assert.Equal(plan.Lines, Assert.Single(_computer.Runner.Changes));
    }

    [Fact]
    public async Task An_earlier_entry_is_cleared_first_and_that_is_shown()
    {
        _computer.ClaudeCode(connected: true);
        var (plan, _) = await _tools.PlanAsync(Tool(McpClient.ClaudeCodeId));
        Assert.StartsWith("claude mcp remove --scope user keypaste\nclaude mcp add ", plan!.Lines, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_repair_takes_keypaste_out_and_adds_it_again_reaching_every_vault()
    {
        _computer.ClaudeCode(connected: true, "mcp", "--vault", _fixture.Path_, "--client-label", McpClient.ClaudeCodeId, "--expose", "work/**");
        var (plan, _) = await _tools.PlanRepairAsync(Tool(McpClient.ClaudeCodeId));
        Assert.Empty(_computer.Runner.Changes);
        Assert.Null(await plan!.RunAsync());
        Assert.Equal(plan.Lines.Split('\n'), _computer.Runner.Changes);
        Assert.StartsWith("claude mcp remove ", _computer.Runner.Changes[0], StringComparison.Ordinal);
        Assert.EndsWith(" --client-label claude-code", _computer.Runner.Changes[1], StringComparison.Ordinal);
        Assert.DoesNotContain("work/", _computer.Runner.Changes[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tools_own_question_is_stopped_by_the_lines_shown_and_asked_again_without_them()
    {
        _computer.ClaudeCode(connected: true);
        var settings = _computer.Seed(Path.Combine(".claude", "settings.json"), """{"model": "opus", "permissions": {"allow": ["Read"]}}""");
        var question = await _tools.QuestionAsync(Tool(McpClient.ClaudeCodeId));
        Assert.EndsWith("settings.json", question!.File, StringComparison.Ordinal);
        Assert.False(question.IsStopped);
        Assert.DoesNotContain("keypaste", await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken), StringComparison.Ordinal);

        Assert.Null(await question.ChangeAsync());

        using var shown = System.Text.Json.JsonDocument.Parse($"{{{question.Lines}}}");
        Assert.Equal(["Read", .. Allowed(shown)], Allowed(await Written()));

        var stopped = await _tools.QuestionAsync(Tool(McpClient.ClaudeCodeId));
        Assert.True(stopped!.IsStopped);
        Assert.Equal("\"mcp__keypaste__find\"\n\"mcp__keypaste__ask\"", stopped.Lines);
        Assert.Null(await stopped.ChangeAsync());

        using var left = await Written();
        Assert.Equal(["Read"], Allowed(left));
        Assert.Equal("opus", left.RootElement.GetProperty("model").GetString());
        Assert.False((await _tools.QuestionAsync(Tool(McpClient.ClaudeCodeId)))!.IsStopped);

        async Task<System.Text.Json.JsonDocument> Written() => System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken));

        static IEnumerable<string?> Allowed(System.Text.Json.JsonDocument of) => of.RootElement.GetProperty("permissions").GetProperty("allow").EnumerateArray().Select(rule => rule.GetString());
    }

    [Theory]
    [InlineData("""{"permissions": {"allow": ["mcp__keypaste__find", "mcp__keypaste__ask"]}}""", true)]
    [InlineData("""{"permissions": {"allow": ["mcp__keypaste__find"]}}""", false)]
    public async Task A_line_put_in_or_taken_out_by_hand_is_seen(string text, bool isStopped)
    {
        _computer.ClaudeCode(connected: true);
        _computer.Seed(Path.Combine(".claude", "settings.json"), text);
        Assert.Equal(isStopped, (await _tools.QuestionAsync(Tool(McpClient.ClaudeCodeId)))!.IsStopped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_that_cant_be_read_are_left_alone_and_the_reason_is_given(bool isStopped)
    {
        const string Broken = "{ not json";
        _computer.ClaudeCode(connected: true);
        var settings = _computer.Seed(Path.Combine(".claude", "settings.json"), isStopped ? """{"permissions": {"allow": ["mcp__keypaste__find", "mcp__keypaste__ask"]}}""" : Broken);
        var question = await _tools.QuestionAsync(Tool(McpClient.ClaudeCodeId));
        Assert.Equal(isStopped, question!.IsStopped);
        await File.WriteAllTextAsync(settings, Broken, TestContext.Current.CancellationToken);

        Assert.Contains("settings.json", await question.ChangeAsync(), StringComparison.Ordinal);
        Assert.Equal(Broken, await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Disconnecting_takes_out_the_command_and_the_lines_shown_and_leaves_the_rest()
    {
        _computer.ClaudeCode(connected: true);
        var settings = _computer.Seed(Path.Combine(".claude", "settings.json"), """{"permissions": {"allow": ["Read", "mcp__keypaste__find", "mcp__keypaste__ask"]}}""");
        var (removal, _) = await _tools.PlanRemovalAsync(Tool(McpClient.ClaudeCodeId));
        Assert.Empty(_computer.Runner.Changes);
        Assert.Equal("claude mcp remove --scope user keypaste", removal!.Command);
        Assert.Equal("\"mcp__keypaste__find\"\n\"mcp__keypaste__ask\"", Assert.Single(removal.Files).Lines);

        Assert.Null(await removal.RunAsync());

        Assert.Equal([removal.Command!], _computer.Runner.Changes);
        var left = await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken);
        Assert.Contains("Read", left, StringComparison.Ordinal);
        Assert.DoesNotContain("keypaste", left, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disconnecting_a_tool_kept_in_a_file_shows_the_entry_that_is_there()
    {
        _computer.Cursor(connected: true, "mcp", "--vault", "/v.kdbx", "--client-label", "cursor");
        var (removal, _) = await _tools.PlanRemovalAsync(Tool("cursor"));
        Assert.Null(removal!.Command);
        Assert.Equal(
            "\"keypaste\": {\n  \"command\": \"k\",\n  \"args\": [\"mcp\", \"--vault\", \"/v.kdbx\",\n           \"--client-label\", \"cursor\"]\n}",
            Assert.Single(removal.Files).Lines);
        Assert.Null(await removal.RunAsync());
        Assert.DoesNotContain("keypaste", await File.ReadAllTextAsync(Path.Combine(_computer.Home, ".cursor", "mcp.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal((null, null), await _tools.PlanRemovalAsync(Tool("cursor")));
    }

    [Fact]
    public async Task A_tool_without_a_question_of_its_own_offers_none_to_stop()
    {
        _computer.Cursor(connected: true);
        Assert.Null(await _tools.QuestionAsync(Tool("cursor")));
    }

    [Fact]
    public void A_tool_keypaste_doesnt_know_gets_lines_that_start_it_under_the_name_given()
    {
        var (plan, problem) = _tools.PlanByHand("my-helper");
        Assert.Null(problem);
        using var shown = System.Text.Json.JsonDocument.Parse($"{{{plan!.Lines}}}");
        var entry = shown.RootElement.GetProperty("mcpServers").GetProperty("keypaste");
        Assert.Equal(Path.Combine(_computer.Bin, "keypaste"), entry.GetProperty("command").GetString());
        Assert.Contains("my-helper", entry.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()));
        Assert.Contains(plan.Lines, plan.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lines_go_into_the_file_that_was_named()
    {
        _computer.Cursor(connected: false);
        var file = Path.Combine(_computer.Home, ".cursor", "mcp.json");
        var before = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        var (plan, _) = await _tools.PlanAsync(Tool("cursor"));
        Assert.EndsWith("mcp.json", plan!.File, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));

        await plan.RunAsync();

        using var shown = System.Text.Json.JsonDocument.Parse($"{{{plan.Lines}}}");
        using var written = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.True(System.Text.Json.JsonElement.DeepEquals(
            shown.RootElement.GetProperty("mcpServers").GetProperty("keypaste"),
            written.RootElement.GetProperty("mcpServers").GetProperty("keypaste")));
        Assert.Contains($"ask me before you add them to {file}.", plan.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connecting_leaves_the_tools_own_question_as_it_was()
    {
        _computer.ClaudeCode(connected: false);
        var settings = Path.Combine(_computer.Home, ".claude", "settings.json");
        var before = File.Exists(settings) ? await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken) : null;
        var (plan, _) = await _tools.PlanAsync(Tool(McpClient.ClaudeCodeId));

        await plan!.RunAsync();

        Assert.Equal(before, File.Exists(settings) ? await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken) : null);
    }

    [Fact]
    public async Task A_tool_that_refuses_says_why()
    {
        _computer.ClaudeCode(connected: false);
        _computer.Runner.Refuses = "claude mcp add";
        var (plan, _) = await _tools.PlanAsync(Tool(McpClient.ClaudeCodeId));
        Assert.Equal("Claude Code refused: its settings are locked", await plan!.RunAsync());
    }

    [Fact]
    public async Task A_tool_that_isnt_here_has_no_plan_and_says_why()
    {
        var (plan, problem) = await _tools.PlanAsync(Tool("codex"));
        Assert.Null(plan);
        Assert.Contains("Codex", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_a_tool_whose_agent_can_reach_its_settings_gets_a_prompt()
    {
        using Views.Agents.AgentsSample sample = new();
        List<string> without = [];

        foreach (var tool in sample.Tools)
        {
            if ((await sample.PlanAsync(tool)).Plan!.Prompt is null)
            {
                without.Add(tool.Name);
            }
        }

        Assert.Equal(["Claude Desktop"], without);
    }

    [Fact]
    public void A_command_no_Windows_terminal_reads_alike_can_only_be_run_by_keypaste()
    {
        var client = McpClientCatalog.Find(McpClient.ClaudeCodeId)!;
        McpSetupPlan plan = new(client, McpSetupAction.Connect, [new McpClientCommand(new McpClientProgram("claude.exe", []), "claude", ["mcp", "add", "C:\\100% mine\\keypaste.exe"], MayFail: false) { Platform = McpClientPlatform.Windows }]);
        var described = AgentTools.Describe(plan, McpClientMachine.From(_ => null, McpClientPlatform.Windows), () => Task.FromResult<string?>(null));
        Assert.False(described.CanCopy);
        Assert.Null(described.Prompt);
        Assert.Contains("100% mine", described.Lines, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _tools.Dispose();
        _session.Dispose();
        _fixture.Dispose();
    }

    private AgentTool Tool(string id) => _tools.Tools.Single(tool => tool.Id == id);
}
