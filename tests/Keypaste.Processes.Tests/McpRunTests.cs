using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// The built run tool end to end, across real processes: tests/Keypaste.AppDriver holds the vault as the app does and draws its
/// prompt windows, which a person answers, and
/// keypaste mcp starts the command with the approved value in its environment and returns its output scrubbed. An agent's
/// commands get nothing until the person connects it in the vault, which seals the change, and every run is then asked.
/// </summary>
/// <remarks>The run's rules and its scrubbing are Mcp.Tests' and Core.Tests' run tool tests, in one process.</remarks>
[Trait("Level", "Process")]
public sealed class McpRunTests
{
    private const string _core = "SENTINEL-RUN-GATE-7c31f9";

    // Every character the common dumps escape differently: a quote, an apostrophe, a backslash, a dollar, a line break, a non-ASCII letter and a percent-escape.
    private const string _secret = _core + "\"q'x\\y$z\né%40end";

    [Fact]
    public void A_run_is_refused_until_the_agent_is_connected_in_the_vault_and_then_each_is_asked_and_scrubbed()
    {
        using var workspace = new Workspace();
        var project = Path.Combine(Path.GetDirectoryName(workspace.Vault)!, "project");
        Directory.CreateDirectory(project);
        EnvSet(workspace, $"DEPLOY_KEY={_secret}");
        // {S:} names a field of its own item, so the spliced variable is written on DEPLOY_KEY's item, not an item of its own.
        EnvSet(workspace, "DATABASE_URL=pre-{S:DEPLOY_KEY}-post", "--entry", "env/ci/DEPLOY_KEY");
        var pipe = $"keypaste-run-e2e-{Environment.ProcessId}-{Guid.NewGuid():n}"[..40];

        var environment = workspace.Environment;
        environment["KEYPASTE_APPROVER"] = pipe;
        using var app = HeldApp.Hold(workspace.Vault, environment);
        var session = app.Session;
        var earlyMarker = Path.Combine(project, "early-run-ran");
        var deniedMarker = Path.Combine(project, "denied-run-ran");

        using (var bridge = Bridge(workspace, pipe))
        {
            Assert.True(McpBridge.IsError(bridge.Call("run", Run(project, ["sh", "-c", $"printf ran > \"{earlyMarker}\""]))));
            Assert.Equal(0, bridge.Close());
        }

        Assert.False(File.Exists(earlyMarker), "a run started before its agent was connected in the vault");
        Assert.Equal(0, Prompts(app));

        app.ConnectHere();

        RunAnswer printed, again, spliced;
        JsonElement denied;
        using (var bridge = Bridge(workspace, pipe))
        {
            string[] prints = ["sh", "-c", "printf %s \"$DEPLOY_KEY\"; printf %s \"$DEPLOY_KEY\" >&2; exit 3"];
            printed = Result(Answered(app, bridge, Run(project, prints), "once", 1), workspace, app);
            again = Result(Answered(app, bridge, Run(project, prints), "once", 2), workspace, app);
            spliced = Result(Answered(app, bridge, Run(project, ["sh", "-c", "v=${DATABASE_URL#pre-}; v=${v%-post}; printf %s \"$v\"; printf %s \"$v\" >&2"], keys: ["DATABASE_URL"]), "once", 3), workspace, app);
            denied = Answered(app, bridge, Run(project, ["sh", "-c", $"printf ran > \"{deniedMarker}\""]), "deny", 4);
            Assert.DoesNotContain(_core, string.Join('\n', bridge.Process.Output.Concat(bridge.Process.Error)), StringComparison.Ordinal);
            Assert.Equal(0, bridge.Close());
        }

        Assert.Equal((3, "[keypaste:DEPLOY_KEY]", "[keypaste:DEPLOY_KEY]"), (printed.Exit, printed.Stdout, printed.Stderr));
        Assert.Equal(3, again.Exit);
        Assert.Equal(4, Prompts(app));
        Assert.Equal(["DATABASE_URL"], spliced.Used);
        Assert.Equal(("[keypaste:DATABASE_URL]", "[keypaste:DATABASE_URL]"), (spliced.Stdout, spliced.Stderr));
        Assert.Contains("denied this request", denied.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(deniedMarker), "the denied run started its command");

        Assert.DoesNotContain(_core, Workspace.Text(workspace.BridgeLog), StringComparison.Ordinal);
        Assert.DoesNotContain(_core, Workspace.Text(workspace.OwnerLog), StringComparison.Ordinal);
        // The owner's signed unlock marker lands among the lines as its writer gets to it, so it is counted apart.
        var logged = Workspace.Lines(workspace.OwnerLog);
        Assert.Single(logged, line => line.GetProperty("tool").GetString() == "audit_unlocked" && line.GetProperty("session").GetString() == session);
        var lines = logged.Where(line => line.GetProperty("tool").GetString() != "audit_unlocked").ToList();
        Assert.Equal(6, lines.Count);
        Assert.Equal(("run", "denied", session), (lines[0].GetProperty("tool").GetString(), lines[0].GetProperty("decision").GetString(), lines[0].GetProperty("session").GetString()));
        Assert.Equal(("access_change", "granted", "ci-probe"), (lines[1].GetProperty("tool").GetString(), lines[1].GetProperty("decision").GetString(), lines[1].GetProperty("args").GetProperty("agent").GetString()));
        foreach (var run in lines.Skip(2))
        {
            Assert.Equal(("run", session, 16), (run.GetProperty("tool").GetString(), run.GetProperty("session").GetString(), run.GetProperty("vault").GetString()!.Length));
        }

        foreach (var allowed in lines.Skip(2).Take(3))
        {
            Assert.Equal(("granted", "prompt", "env/ci/DEPLOY_KEY"), (allowed.GetProperty("decision").GetString(), allowed.GetProperty("method").GetString(), Assert.Single(allowed.GetProperty("entries").EnumerateArray()).GetString()));
        }

        Assert.StartsWith("sh -c", lines[2].GetProperty("command").GetString(), StringComparison.Ordinal);
        Assert.Equal(("denied", "prompt"), (lines[5].GetProperty("decision").GetString(), lines[5].GetProperty("method").GetString()));
    }

    /// <summary>A bridge without a name starts no command and asks nobody; its tool is told that the person connects it in keypaste.</summary>
    [Fact]
    public void A_tool_without_a_name_runs_no_command_and_is_told_to_be_connected()
    {
        using var workspace = new Workspace();
        var project = Path.Combine(Path.GetDirectoryName(workspace.Vault)!, "project");
        Directory.CreateDirectory(project);
        EnvSet(workspace, $"DEPLOY_KEY={_core}");
        var pipe = $"keypaste-run-e2e-{Environment.ProcessId}-{Guid.NewGuid():n}"[..40];
        var environment = workspace.Environment;
        environment["KEYPASTE_APPROVER"] = pipe;
        using var app = HeldApp.Hold(workspace.Vault, environment);
        app.ConnectHere();
        var marker = Path.Combine(project, "unnamed-run-ran");

        using (var bridge = McpBridge.Start(workspace, exposure: null, label: null, vault: null, "--approver", pipe))
        {
            var refused = bridge.Call("run", Run(project, ["sh", "-c", $"printf ran > \"{marker}\""]));

            Assert.True(McpBridge.IsError(refused));
            Assert.Contains("Ask the person to connect it in keypaste, under Agents.", McpBridge.Text(refused), StringComparison.Ordinal);
            Assert.Equal(0, bridge.Close());
        }

        Assert.False(File.Exists(marker), "a tool without a name started a command");
        Assert.Equal(0, Prompts(app));
        var logged = Assert.Single(Workspace.Lines(workspace.OwnerLog), line => line.GetProperty("tool").GetString() == "run");
        Assert.Equal(("denied", "run-off"), (logged.GetProperty("decision").GetString(), logged.GetProperty("method").GetString()));
    }

    internal static void EnvSet(Workspace workspace, string assignment, params string[] options)
    {
        using var set = RunningProcess.Start(Built.Keypaste, workspace.Environment, ["project", "set", "ci", assignment, .. options, "--vault", workspace.Vault]);
        set.Send(Workspace.Master);
        set.CloseInput();
        Assert.Equal(0, set.WaitForExit());
    }

    private static McpBridge Bridge(Workspace workspace, string pipe) =>
        McpBridge.Start(workspace, exposure: null, label: "ci-probe", vault: null, "--approver", pipe);

    internal static JsonObject Run(string directory, string[] command, string[]? keys = null)
    {
        var arguments = new JsonObject
        {
            ["command"] = new JsonArray([.. command.Select(part => (JsonNode)part)]),
            ["directory"] = directory,
            ["project"] = "ci",
            ["reason"] = "ci run probe",
        };
        if (keys is not null)
        {
            arguments["keys"] = new JsonArray([.. keys.Select(key => (JsonNode)key)]);
        }

        return arguments;
    }

    // #66: a refusal's words name no cause, so a failure quotes the owner's line, whose reason does, and the app's errors.
    internal static RunAnswer Result(JsonElement reply, Workspace workspace, HeldApp app)
    {
        if (McpBridge.IsError(reply))
        {
            Assert.Fail(
                $"an approved run was refused: {reply}\n" +
                $"the owner's log:\n{Workspace.Text(workspace.OwnerLog)}\n" +
                $"the app's standard error:\n{string.Join('\n', app.Driver.Error)}");
        }

        return RunAnswer.Read(McpBridge.Text(reply));
    }

    private static int Prompts(HeldApp app) => app.Driver.Output.Count(line => line.StartsWith("agent-card client=", StringComparison.Ordinal));

    /// <summary>Sends a run, answers the <paramref name="nth"/> run prompt the app draws for it, and returns the bridge's reply.</summary>
    internal static JsonElement Answered(HeldApp app, McpBridge bridge, JsonObject run, string answer, int nth)
    {
        var asked = bridge.Send("run", run);
        app.WaitFor("^agent-card client=", nth);
        app.Send(answer);
        return bridge.Reply(asked);
    }
}

/// <summary>What a run's answer says: how it ended and what it used on its first line, then what the command printed.</summary>
internal sealed record RunAnswer(int Exit, string[] Used, string Stdout, string Stderr)
{
    private const string _stderr = "\n--- stderr ---\n";

    internal static RunAnswer Read(string text)
    {
        var lines = text.Split('\n', 3);
        var said = JsonElement.Parse(lines[0]);
        var printed = lines[2].Split(_stderr);

        return new(said.GetProperty("exit").GetInt32(), [.. said.GetProperty("used").EnumerateArray().Select(name => name.GetString()!)], printed[0], printed is [_, var stderr] ? stderr : string.Empty);
    }
}
