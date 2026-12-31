using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// The desktop owns the vault it unlocks, across real processes: the built keypaste and keypaste mcp, and tests/Keypaste.AppDriver
/// serving the vault as the app does.
/// </summary>
/// <remarks>A stale session and an unattached bridge are <c>SessionAuthorityTests</c>' in Core.Tests, over a real pipe in one process.</remarks>
[Trait("Level", "Process")]
public sealed class SessionAuthorityTests
{
    private const string _entry = "env/ci/DEPLOY_KEY";
    private const string _secret = "SENTINEL-SESSION-PASSWORD-4e81c7";

    [Fact]
    public void A_request_reaches_the_apps_session_is_put_to_the_person_and_only_the_app_logs_it()
    {
        using var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        using var app = HeldApp.Hold(workspace);
        app.ConnectHere();
        using var bridge = McpBridge.Start(workspace);

        var listing = bridge.Call("find", new JsonObject { ["text"] = "deploy" });
        var asked = bridge.Send("ask", Request());
        app.WaitFor("^agent-card client=");
        app.Send("deny");
        var denied = bridge.Reply(asked);

        Assert.False(McpBridge.IsError(listing));
        Assert.Contains("DEPLOY_KEY", listing.ToString(), StringComparison.Ordinal);
        Assert.Contains("denied this request", denied.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_secret, string.Join('\n', bridge.Process.Output), StringComparison.Ordinal);
        Assert.Equal(0, bridge.Close());

        // The person's connecting it comes first, and the line that says the vault is open.
        List<JsonElement> lines = [.. Workspace.Lines(workspace.OwnerLog).SkipWhile(line => line.GetProperty("tool").GetString() != "find_access")];
        Assert.Equal(2, lines.Count);
        Assert.Equal(("find_access", "granted", app.Session), (lines[0].GetProperty("tool").GetString(), lines[0].GetProperty("decision").GetString(), lines[0].GetProperty("session").GetString()));
        Assert.Equal(("request_credential", "denied", "prompt", app.Session), (lines[1].GetProperty("tool").GetString(), lines[1].GetProperty("decision").GetString(), lines[1].GetProperty("method").GetString(), lines[1].GetProperty("session").GetString()));
        Assert.Empty(Workspace.Lines(workspace.BridgeLog));
    }

    [Fact]
    public void While_the_app_has_the_vault_open_a_saving_command_and_a_second_app_are_refused_by_name_before_any_password()
    {
        using var workspace = new Workspace();
        using var app = HeldApp.Hold(workspace);
        var holder = $"already unlocked in the keypaste desktop app (process {app.Process})";

        using (var access = RunningProcess.Start(Built.Keypaste, workspace.Environment, "access", "--password", "--vault", workspace.Vault))
        {
            access.Send(Workspace.Master);
            access.CloseInput();
            Assert.NotEqual(0, access.WaitForExit());
            var said = string.Join('\n', access.Error);
            Assert.Contains(holder, said, StringComparison.Ordinal);
            Assert.DoesNotContain("Master password", said, StringComparison.Ordinal);
        }

        var environment = workspace.Environment;
        environment["KEYPASTE_DRIVER_PASSWORD"] = Workspace.Master;
        using var second = RunningProcess.Start(Built.AppDriver, environment, "open", workspace.Vault);
        Assert.Equal(1, second.WaitForExit());
        Assert.Contains(second.Output.Concat(second.Error), line => line.Contains(holder, StringComparison.Ordinal));
    }

    [Fact]
    public void Locked_the_app_answers_nothing_and_the_bridge_logs_each_refusal_as_reaching_no_session()
    {
        using var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        using var app = HeldApp.Hold(workspace);
        app.Send("lock");
        app.WaitFor("^locked");

        using var bridge = McpBridge.Start(workspace);
        Assert.True(McpBridge.IsError(bridge.Call("find")));
        Assert.True(McpBridge.IsError(bridge.Call("ask", Request())));
        Assert.Equal(0, bridge.Close());

        var lines = Workspace.Lines(workspace.BridgeLog);
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.Equal("denied", line.GetProperty("decision").GetString()));
        Assert.All(lines, line => Assert.False(line.TryGetProperty("session", out _)));
        Assert.Empty(Workspace.Lines(workspace.OwnerLog));
    }

    [Fact]
    public void Unlocking_again_starts_a_new_session_and_a_killed_app_leaves_nothing_holding_the_vault()
    {
        using var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        using (var app = HeldApp.Hold(workspace))
        {
            app.ConnectHere();
            var first = app.Session;
            app.Send("lock");
            app.WaitFor("^locked");
            app.Unlock();
            Assert.NotEqual(first, app.Session);

            using (var bridge = McpBridge.Start(workspace))
            {
                Assert.False(McpBridge.IsError(bridge.Call("find")));
                Assert.Equal(0, bridge.Close());
            }

            Assert.Equal(app.Session, Workspace.Lines(workspace.OwnerLog)[^1].GetProperty("session").GetString());
            app.Kill();
        }

        var environment = workspace.Environment;
        environment["KEYPASTE_DRIVER_PASSWORD"] = Workspace.Master;
        using var after = RunningProcess.Start(Built.AppDriver, environment, "open", workspace.Vault);
        Assert.Equal(0, after.WaitForExit());
    }

    private static JsonObject Request() => new() { ["ids"] = new JsonArray(_entry + "#password"), ["reason"] = "ci session probe" };
}
