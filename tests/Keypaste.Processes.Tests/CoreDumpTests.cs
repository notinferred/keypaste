using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>keypaste lowers its core dump limit to zero as it starts, so a crash writes none of its memory to disk.</summary>
[Trait("Level", "Process")]
public sealed class CoreDumpTests
{
    [Fact]
    public void A_command_an_agent_runs_starts_under_a_core_dump_limit_of_zero_raised_back_by_choice()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no core dump limit.");

        using var workspace = new Workspace();
        var project = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(workspace.Vault)!, "project")).FullName;
        McpRunTests.EnvSet(workspace, "KEY=value");
        var pipe = $"keypaste-core-dump-{Environment.ProcessId}-{Guid.NewGuid():n}"[..40];
        var environment = workspace.Environment;
        environment["KEYPASTE_APPROVER"] = pipe;
        using var app = HeldApp.Hold(workspace.Vault, environment);
        McpRunTests.TurnRunsOn(workspace, app, pipe);

        using var bridge = McpBridge.Initialized(RunningProcess.Start(
            "/bin/sh",
            workspace.Environment,
            "-c",
            "ulimit -S -c \"$(ulimit -H -c)\" && ulimit -S -c >&2 && exec \"$@\"",
            "sh",
            Built.Keypaste,
            "mcp",
            "--vault",
            workspace.Vault,
            "--audit-log",
            workspace.BridgeLog,
            "--client-label",
            "ci-probe",
            "--approver",
            pipe,
            "--allow-run"));
        var started = bridge.Process.Error[0];
        Assert.SkipWhen(started == "0", "The hard core dump limit here is zero, so keypaste has no limit to lower.");

        var run = McpRunTests.Result(
            McpRunTests.Answered(app, bridge, McpRunTests.Run(project, ["sh", "-c", "ulimit -S -c; ulimit -S -c \"$(ulimit -H -c)\" && ulimit -S -c"]), "once", 1),
            workspace,
            app);
        Assert.Equal($"0\n{started}\n", run.GetProperty("stdout").GetString());
        Assert.Equal(0, bridge.Close());
    }
}
