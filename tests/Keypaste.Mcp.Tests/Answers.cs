using System.Text.Json;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>Reads a tool's answer, which is text alone.</summary>
internal static class Answers
{
    internal static string TextOf(CallToolResult result)
    {
        Assert.Null(result.StructuredContent);
        return Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
    }

    /// <summary>The answer's JSON, which for a run is its first line.</summary>
    internal static JsonElement JsonOf(CallToolResult result)
    {
        using var parsed = JsonDocument.Parse(TextOf(result).Split('\n')[0]);
        return parsed.RootElement.Clone();
    }

    internal static string[] Strings(JsonElement element, string property) =>
        [.. element.GetProperty(property).EnumerateArray().Select(each => each.GetString()!)];

    private const string _stderr = "\n--- stderr ---\n";

    /// <summary>What a run's command printed to its standard output, as the agent reads it.</summary>
    internal static string StdoutOf(CallToolResult result) => Printed(result).Split(_stderr)[0];

    /// <summary>What a run's command printed to its standard error, as the agent reads it.</summary>
    internal static string StderrOf(CallToolResult result) => Printed(result).Split(_stderr) is [_, var stderr] ? stderr : string.Empty;

    private static string Printed(CallToolResult result) => TextOf(result).Split(ToolText.OutputFollows + "\n", 2)[1];
}
