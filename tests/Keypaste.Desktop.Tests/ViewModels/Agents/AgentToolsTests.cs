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
        _tools = new AgentTools(_session, _computer.Connector(), () => _changes++, _ => { }, _ => { });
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

        await plan.RunAsync(false);

        Assert.Equal(1, _changes);
        Assert.Equal(Words(plan.Lines), Words(Assert.Single(_computer.Runner.Changes)));
    }

    [Fact]
    public async Task An_earlier_entry_is_cleared_first_and_that_is_shown()
    {
        _computer.ClaudeCode(connected: true);
        var (plan, _) = await _tools.PlanAsync(Tool(McpClient.ClaudeCodeId));
        Assert.StartsWith("claude mcp remove --scope user keypaste\nclaude mcp add ", plan!.Lines, StringComparison.Ordinal);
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

        await plan.RunAsync(false);

        using var shown = System.Text.Json.JsonDocument.Parse($"{{{plan.Lines}}}");
        using var written = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.True(System.Text.Json.JsonElement.DeepEquals(
            shown.RootElement.GetProperty("mcpServers").GetProperty("keypaste"),
            written.RootElement.GetProperty("mcpServers").GetProperty("keypaste")));
        Assert.Contains(file, plan.Prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_tools_own_question_stops_only_for_a_person_who_chose_it(bool stops)
    {
        _computer.ClaudeCode(connected: false);
        var settings = Path.Combine(_computer.Home, ".claude", "settings.json");
        var (plan, _) = await _tools.PlanAsync(Tool(McpClient.ClaudeCodeId));
        Assert.Contains("mcp__keypaste__find", plan!.OwnQuestion!.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("mcp__keypaste__find", plan.Lines + plan.Prompt, StringComparison.Ordinal);

        await plan.RunAsync(stops);

        Assert.Equal(stops, File.Exists(settings) && (await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken)).Contains("mcp__keypaste__find", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tool_that_refuses_says_why()
    {
        _computer.ClaudeCode(connected: false);
        _computer.Runner.Refuses = "claude mcp add";
        var (plan, _) = await _tools.PlanAsync(Tool(McpClient.ClaudeCodeId));
        Assert.Equal("Claude Code refused: its settings are locked", (await plan!.RunAsync(false)).Problem);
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
        McpSetupPlan plan = new(client, McpSetupAction.Connect, [new McpClientCommand(new McpClientProgram("claude.exe", []), "claude", ["mcp", "add", "C:\\100% mine\\keypaste.exe"], MayFail: false)]);
        var described = AgentTools.Describe(plan, McpClientMachine.From(_ => null, McpClientPlatform.Windows), null, _ => Task.FromResult(new ToolSetUp(null)));
        Assert.NotNull(described.CopyProblem);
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

    // The runner's record quotes for reading and the shown line for pasting, so only the words are compared.
    private static string[] Words(string line) => line.Replace("'", string.Empty, StringComparison.Ordinal).Replace("\"", string.Empty, StringComparison.Ordinal).Split(' ');
}
