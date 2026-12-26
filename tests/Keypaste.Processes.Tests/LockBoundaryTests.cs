using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// A lock is one transition across real processes: a request a real keypaste mcp has waiting at the owner is answered as a vault-locked
/// denial of the session it reached, whether the app locks or quits.
/// </summary>
/// <remarks>Idle and an expired sleep take the same transition over a real pipe with a manual clock, in Desktop.Tests' <c>LockBoundaryTests</c>.</remarks>
[Trait("Level", "Process")]
public sealed class LockBoundaryTests
{
    private const string _entry = "env/ci/DEPLOY_KEY";
    private const string _secret = "SENTINEL-LOCK-PASSWORD-7c2d95";

    [Fact]
    public void A_manual_lock_denies_the_waiting_request_and_the_next_unlock_asks_it_again()
    {
        using var workspace = Seeded();
        using var app = HeldApp.Hold(workspace, "--held-prompt");
        app.ConnectHere();
        var first = app.Session;

        using (var bridge = McpBridge.Start(workspace))
        {
            var waiting = bridge.Send("ask", Request());
            app.WaitFor("^asking");
            app.Send("lock");
            app.WaitFor("^locked");

            AssertDeniedAsLocked(workspace, bridge, bridge.Reply(waiting), first);
            app.WaitFor("^withdrawn");
        }

        app.Unlock();
        Assert.NotEqual(first, app.Session);
        using (var bridge = McpBridge.Start(workspace))
        {
            bridge.Send("ask", Request());
            app.WaitFor("^asking", 2);
        }
    }

    [Fact]
    public void Quitting_the_app_denies_the_waiting_request()
    {
        using var workspace = Seeded();
        using var app = HeldApp.Hold(workspace, "--held-prompt");
        app.ConnectHere();
        using var bridge = McpBridge.Start(workspace);

        var waiting = bridge.Send("ask", Request());
        app.WaitFor("^asking");
        app.Quit();
        app.WaitFor("^shut down");

        AssertDeniedAsLocked(workspace, bridge, bridge.Reply(waiting), app.Session);
    }

    private static Workspace Seeded()
    {
        var workspace = new Workspace();
        workspace.Add(_entry, _secret);
        return workspace;
    }

    private static void AssertDeniedAsLocked(Workspace workspace, McpBridge bridge, JsonElement reply, string session)
    {
        Assert.True(McpBridge.IsError(reply));
        Assert.DoesNotContain(_secret, string.Join('\n', bridge.Process.Output), StringComparison.Ordinal);
        var line = Workspace.Lines(workspace.OwnerLog).Last(each => each.GetProperty("tool").GetString() == "request_credential");
        Assert.Equal(
            ("denied", "vault-locked", session),
            (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString(), line.GetProperty("session").GetString()));
    }

    private static JsonObject Request() => new() { ["ids"] = new JsonArray(_entry + "#password"), ["reason"] = "ci lock probe" };

}
