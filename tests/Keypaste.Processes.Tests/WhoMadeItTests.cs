using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// A program that takes Claude Code's name is told apart from it on the card, in Agents, in Activity and in the log alike, with a
/// built <c>keypaste mcp</c> started by this test, which Anthropic didn't sign. The test's own name is what any program can give (THREATS.md T-3).
/// </summary>
[Trait("Level", "Process")]
public sealed class WhoMadeItTests
{
    private const string _label = "claude-code";
    private const string _entry = "env/ci/DEPLOY_KEY";
    private const string _secret = "SENTINEL-MAKER-PASSWORD-7c10e4";

    // Linux has no signature to read, so nothing there can say who made a program.
    private static readonly string _maker = OperatingSystem.IsLinux() ? "Any program can use this name." : "Not signed by Anthropic. It may be something else.";

    [Fact]
    public void A_program_that_calls_itself_Claude_Code_is_told_apart_everywhere_it_is_named()
    {
        using var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        using var app = HeldApp.Hold(workspace);
        app.ConnectHere(_label);
        using var bridge = McpBridge.Start(workspace, label: _label);

        var asked = bridge.Send("ask", new JsonObject { ["ids"] = new JsonArray($"{_entry}#password"), ["reason"] = "Deploy the build" });
        Assert.Equal(_maker, Regex.Match(app.WaitFor("^agent-card client=Claude Code "), "maker=(.*?) reason=").Groups[1].Value);
        app.Send("once");
        Assert.Contains(_secret, bridge.Reply(asked).ToString(), StringComparison.Ordinal);

        app.Send("tools");
        Assert.Equal($"agent name={_label} maker={_maker}", app.WaitFor("^agent name="));
        app.Send("activity");
        app.WaitFor("^activity end");
        Assert.Contains(app.Driver.Output, line => line.StartsWith("history ", StringComparison.Ordinal) && line.Contains("Allowed once", StringComparison.Ordinal) && line.Contains(_maker, StringComparison.Ordinal));

        var lines = Workspace.Lines(workspace.OwnerLog).Where(line => line.GetProperty("actor").GetString() == "agent").ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.True(IsThisTest(line.GetProperty("caller").GetProperty("asker")), line.ToString()));
    }

    [Fact]
    public void A_line_the_bridge_writes_with_no_app_to_ask_names_the_tool_too()
    {
        using var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        using var bridge = McpBridge.Start(workspace, label: _label);

        Assert.True(McpBridge.IsError(bridge.Call("ask", new JsonObject { ["ids"] = new JsonArray($"{_entry}#password"), ["reason"] = "Deploy the build" })));

        var line = Workspace.Lines(workspace.BridgeLog)[^1];
        Assert.Equal("denied", line.GetProperty("decision").GetString());
        Assert.True(IsThisTest(line.GetProperty("caller").GetProperty("asker")), line.ToString());
    }

    private static bool IsThisTest(JsonElement asker) =>
        OperatingSystem.IsLinux() ? !asker.EnumerateObject().Any() : asker.GetProperty("pid").GetInt32() == Environment.ProcessId;
}
