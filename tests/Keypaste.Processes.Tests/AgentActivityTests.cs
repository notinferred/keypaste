using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// Agents shows what the app's session holds and History what agents asked for, when the asking is a built keypaste mcp in
/// another process: tests/Keypaste.AppDriver's <c>activity</c> prints what the screens' own view models read from the authority and the log.
/// </summary>
/// <remarks>How the page and the prompt behave is Desktop.Tests' <c>AgentsViewModelTests</c> and <c>DesktopApprovalTests</c>.</remarks>
[Trait("Level", "Process")]
public sealed class AgentActivityTests
{
    private const string _entry = "env/ci/DEPLOY_KEY";
    private const string _label = "ci-activity-probe";
    private const string _secret = "SENTINEL-ACTIVITY-PASSWORD-2d7a51";

    [Fact]
    public void A_request_waiting_from_another_process_is_listed_its_prompt_brought_forward_disarmed_and_its_release_is_in_History()
    {
        using var workspace = Seeded();
        using var app = HeldApp.Hold(workspace);
        var shown = new Shown(app);
        var before = shown.Activity();
        Assert.Contains(before, line => line.StartsWith("history-message Nothing has asked", StringComparison.Ordinal));
        Assert.DoesNotContain(before, line => line.StartsWith("waiting ", StringComparison.Ordinal) || line.StartsWith("history ", StringComparison.Ordinal));

        app.ConnectHere(_label);
        using var bridge = McpBridge.Start(workspace, label: _label);
        var asked = bridge.Send("ask", Request("password"));
        app.WaitFor("^agent-card client=");
        Assert.Contains(shown.Activity(), line => line.StartsWith($"waiting n=1 client={_label} keys=DEPLOY_KEY password", StringComparison.Ordinal));

        app.Send("show-prompt");
        Assert.Equal("prompt raised armed=false focus=none", app.WaitFor("^prompt raised "));
        app.Send("once");
        Assert.Contains(_secret, bridge.Reply(asked).ToString(), StringComparison.Ordinal);

        var after = shown.Activity();
        Assert.DoesNotContain(after, line => line.StartsWith("waiting ", StringComparison.Ordinal));
        Assert.Contains(after, line => line.StartsWith("history ", StringComparison.Ordinal) && line.Contains("DEPLOY_KEY", StringComparison.Ordinal) && line.Contains("Allowed once", StringComparison.Ordinal));
        Assert.DoesNotContain(app.Driver.Output, line => line.Contains(_secret, StringComparison.Ordinal));
    }

    [Fact]
    public void A_lock_answers_the_waiting_request_and_empties_the_list_and_History_reads_the_whole_file_after_the_next_unlock()
    {
        using var workspace = Seeded();
        using var app = HeldApp.Hold(workspace);
        app.ConnectHere(_label);
        var shown = new Shown(app);
        var first = app.Session;
        using (var bridge = McpBridge.Start(workspace, label: _label))
        {
            var allowed = bridge.Send("ask", Request("password"));
            app.WaitFor("^agent-card client=");
            app.Send("once");
            bridge.Reply(allowed);

            var waiting = bridge.Send("ask", Request("password"));
            app.WaitFor("^agent-card client=", 2);
            Assert.Contains(shown.Activity(), line => line.StartsWith("waiting n=1 ", StringComparison.Ordinal));
            app.Send("lock");
            app.WaitFor("^locked");
            Assert.True(McpBridge.IsError(bridge.Reply(waiting)));
            var line = Workspace.Lines(workspace.OwnerLog).Last(written => written.GetProperty("method").GetString() != "checkpoint");
            Assert.Equal(("vault-locked", first), (line.GetProperty("method").GetString(), line.GetProperty("session").GetString()));
        }

        var locked = shown.Activity();
        Assert.Contains(locked, line => line.StartsWith("unavailable ", StringComparison.Ordinal));
        Assert.DoesNotContain(locked, line => line.StartsWith("waiting ", StringComparison.Ordinal));

        app.Unlock();
        var unlocked = shown.Activity();
        Assert.DoesNotContain(unlocked, line => line.StartsWith("unavailable ", StringComparison.Ordinal) || line.StartsWith("waiting ", StringComparison.Ordinal));
        Assert.Contains(unlocked, line => line.StartsWith("history ", StringComparison.Ordinal) && line.Contains("Allowed once", StringComparison.Ordinal));
    }

    [Fact]
    public void An_agent_gets_nothing_until_connected_and_a_never_set_on_its_page_is_sealed_and_refuses_it_unasked()
    {
        using var workspace = Seeded();
        using var app = HeldApp.Hold(workspace);
        using var bridge = McpBridge.Start(workspace, label: _label);
        GivesNothing(bridge.Reply(bridge.Send("ask", Request("password"))));

        app.ConnectHere(_label);
        var asked = bridge.Send("ask", Request("password"));
        app.WaitFor("^agent-card client=");
        app.Send("once");
        Assert.Contains(_secret, bridge.Reply(asked).ToString(), StringComparison.Ordinal);

        app.Send($"answer {_label} Read values into the conversation=Never");
        Assert.Equal("answered ", app.WaitFor("^answered "));
        Assert.Contains("[[seal]]", File.ReadAllText(Directory.GetFiles(Path.Combine(workspace.Home, "agents"), "*.toml").Single()), StringComparison.Ordinal);
        GivesNothing(bridge.Reply(bridge.Send("ask", Request("password"))));
        Assert.Single(app.Driver.Output, line => line.StartsWith("agent-card client=", StringComparison.Ordinal));
    }

    [Fact]
    public void History_says_plainly_when_the_log_could_not_be_read_and_shows_no_record_from_it()
    {
        using var workspace = Seeded();
        Directory.CreateDirectory(workspace.OwnerLog);
        using var app = HeldApp.Hold(workspace);

        var shown = new Shown(app).Activity();

        Assert.Contains(shown, line => line.StartsWith("history-message That log couldn't be read", StringComparison.Ordinal));
        Assert.DoesNotContain(shown, line => line.StartsWith("history ", StringComparison.Ordinal));
    }

    private static Workspace Seeded()
    {
        var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        return workspace;
    }

    private static void GivesNothing(JsonElement reply)
    {
        Assert.Contains("Nothing was given.", reply.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_secret, reply.ToString(), StringComparison.Ordinal);
    }

    private static JsonObject Request(string field) => new() { ["ids"] = new JsonArray($"{_entry}#{field}"), ["reason"] = "ci activity probe" };

    /// <summary>What the driver's <c>activity</c> prints, one block per call.</summary>
    private sealed class Shown(HeldApp app)
    {
        private int _blocks;

        internal IReadOnlyList<string> Activity()
        {
            app.Send("activity");
            app.WaitFor("^activity end", ++_blocks);
            var output = app.Driver.Output;
            var ends = output.Select((line, index) => (line, index)).Where(pair => pair.line.StartsWith("activity end", StringComparison.Ordinal)).Select(pair => pair.index).ToList();
            var start = _blocks > 1 ? ends[_blocks - 2] + 1 : 0;
            return [.. output.Skip(start).Take(ends[_blocks - 1] - start)
                .Where(line => line.StartsWith("unavailable", StringComparison.Ordinal) || line.StartsWith("waiting", StringComparison.Ordinal) || line.StartsWith("history", StringComparison.Ordinal))];
        }
    }
}
