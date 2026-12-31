using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;

namespace Keypaste.Desktop.Tests.Views.Cards;

/// <summary>The question whether a tool is still the person's, by what a yes ties its settings to.</summary>
internal static class ToolQuestionSample
{
    private const string _long = "customer-notifications-gateway-integration-testing-helper-number";

    internal static ToolQuestion Signed { get; } = new(McpClient.ClaudeCodeId, "Claude Code", new AgentMaker(MakerCheck.Matches, "Anthropic"), ToolYes.ToItsMaker)
    {
        Tool = McpClient.ClaudeCodeId,
        Program = "/Users/sam/.local/bin/claude",
        Pid = 4000,
        Folder = "~/code/keypaste-services",
        Allows = 2,
        Runs = 1,
    };

    internal static ToolQuestion Unchecked { get; } = new("gemini-cli", "Gemini CLI", AgentMaker.Unknown, ToolYes.ToThisRun) { Tool = "gemini-cli", Program = "/opt/homebrew/bin/gemini", Folder = "~/code/keypaste-services", Pid = 4001, Allows = 1, SharedAllows = 2, Runs = 1 };

    /// <summary>The same with another run of it open.</summary>
    internal static ToolQuestion Several { get; } = Unchecked with { Runs = 2 };

    internal static ToolQuestion Untied { get; } = new("my-helper", "my-helper", AgentMaker.Unknown, ToolYes.ToNothing);

    /// <summary>A name of the most characters, which the card's title cuts.</summary>
    internal static ToolQuestion LongName { get; } = Unchecked with { Name = _long, Agent = AskWords.AgentName(_long), Tool = null };
}
