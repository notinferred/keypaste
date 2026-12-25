using Keypaste.Core.Clients;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>What a screen says an agent is doing, from its card.</summary>
[Trait("Level", "Unit")]
public sealed class ConnectedAgentTests
{
    private static readonly DateTimeOffset _seen = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, true, McpToolState.Connected, nameof(AgentPresence.InSession))]
    [InlineData(0, true, McpToolState.Connected, nameof(AgentPresence.Seen))]
    [InlineData(0, false, McpToolState.Connected, nameof(AgentPresence.NotLoaded))]
    [InlineData(0, false, McpToolState.NotConnected, null)]
    [InlineData(0, false, McpToolState.CannotTell, null)]
    public void A_tool_that_holds_keypaste_and_never_asked_has_not_loaded_it(int connections, bool asked, McpToolState state, string? expected)
    {
        var agent = ConnectedAgent.From(Card(McpClient.ClaudeCodeId, connections, asked) with { Tool = McpClientCatalog.Find(McpClient.ClaudeCodeId), Presence = new McpToolPresence(state, null) });
        Assert.Equal(expected, agent?.Presence.ToString());
    }

    [Fact]
    public void Its_settings_follow_the_name_its_requests_carry_and_the_screen_shows_the_tools_name()
    {
        var agent = ConnectedAgent.From(Card(McpClient.ClaudeCodeId, 1, true))!;
        Assert.Equal(("claude-code", "claude-code", "Claude Code"), (agent.Name, agent.Tool, agent.Title));
        var own = ConnectedAgent.From(Card("my-agent", 1, true))!;
        Assert.Equal(("my-agent", null, "my-agent"), (own.Name, own.Tool, own.Title));
    }

    [Fact]
    public void One_that_gives_no_name_of_its_own_has_no_settings_to_show() => Assert.Null(ConnectedAgent.From(Card(null, 1, true)));

    private static McpClientCard Card(string? label, int connections, bool asked) =>
        new(label ?? "name:something", label ?? "something", label, McpClientCards.StdioKind, connections > 0 ? ClientStatus.Connected : ClientStatus.Idle, connections, asked ? _seen : null, Run: false);
}
