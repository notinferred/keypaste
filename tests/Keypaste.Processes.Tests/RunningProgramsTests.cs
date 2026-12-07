using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>
/// The programs keypaste started, listed with Stop (D.19), across real processes: the built keypaste's <c>keypaste run</c> and
/// <c>keypaste mcp</c>'s run each list the program they start in tests/Keypaste.AppDriver, which holds the vault as the app does, under
/// the release's project and stage and with no value; Stop and a lock with Stop programs at lock end those programs and only those; and
/// a list read again after a restart finds a run only by its exact process ID and start time.
/// </summary>
[Trait("Level", "Process")]
public sealed partial class RunningProgramsTests
{
    private const string _secret = "SENTINEL-RUNNING-LIST-4f81c2";

    [Fact]
    public void A_terminal_run_is_listed_with_its_project_and_stage_and_no_value_and_Stop_ends_it()
    {
        using var workspace = Seeded();
        using var app = HeldApp.Hold(workspace);
        using var run = Run(workspace, app);

        var listed = Listed(app, program => program.Contains(" by=terminal", StringComparison.Ordinal));
        Assert.Matches("^running pid=[0-9]+ program=sh project=ci stage=dev by=terminal$", listed);
        Assert.DoesNotContain(app.Driver.Output, line => line.Contains(_secret, StringComparison.Ordinal));

        Assert.StartsWith("stopped sh", app.Act($"stop {Pid(listed)}"), StringComparison.Ordinal);
        Assert.NotEqual(0, run.WaitForExit());
        Assert.Empty(Listing(app));
    }

    [Fact]
    public void An_agents_run_is_listed_with_its_agent_while_it_runs_and_Stop_ends_it()
    {
        using var workspace = Seeded();
        var project = Path.Combine(Path.GetDirectoryName(workspace.Vault)!, "project");
        var pipe = $"keypaste-running-{Environment.ProcessId}-{Guid.NewGuid():n}"[..40];
        var environment = workspace.Environment;
        environment["KEYPASTE_APPROVER"] = pipe;
        using var app = HeldApp.Hold(workspace.Vault, environment);

        using (var agents = RunningProcess.Start(Built.Keypaste, workspace.Environment, "agents", "set", "ci-probe", "--run", "on", "--vault", workspace.Vault, "--approver", pipe))
        {
            agents.CloseInput();
            app.WaitFor("^edit-prompt command=");
            app.Send("allow");
            Assert.Equal(0, agents.WaitForExit());
        }

        using var bridge = McpBridge.Start(workspace, exposure: null, label: "ci-probe", vault: null, "--approver", pipe, "--allow-run");
        var asked = bridge.Send("run", new JsonObject
        {
            ["command"] = new JsonArray("sh", "-c", "sleep 300"),
            ["directory"] = project,
            ["project"] = "ci",
            ["reason"] = "a long run to list",
        });
        app.WaitFor("^run-prompt ");
        app.Send("once");

        var listed = Listed(app, program => program.Contains(" by=ci-probe", StringComparison.Ordinal));
        Assert.Matches("^running pid=[0-9]+ program=sh(?i:\\.exe)? project=ci stage=dev by=ci-probe$", listed);

        Assert.Matches("^stopped sh(?i:\\.exe)? whole=", app.Act($"stop {Pid(listed)}"));
        bridge.Reply(asked);
        Assert.Empty(Listing(app));
        Assert.DoesNotContain(app.Driver.Output, line => line.Contains(_secret, StringComparison.Ordinal));
        Assert.Equal(0, bridge.Close());
    }

    [Fact]
    public void A_lock_with_stop_programs_at_lock_ends_each_listed_program_and_only_those()
    {
        using var workspace = Seeded();
        using var app = HeldApp.Hold(workspace, "--stops-runs-at-lock");
        using var run = Run(workspace, app);
        using var bystander = Started(Sleeper());

        var listed = Listed(app, program => program.Contains(" by=terminal", StringComparison.Ordinal));
        app.Send("lock");

        Assert.Equal($"stopped-at-lock {Pid(listed)}", app.WaitFor("^stopped-at-lock "));
        Assert.NotEqual(0, run.WaitForExit());
        Assert.False(bystander.HasExited, "a lock stopped a program keypaste did not start");
    }

    [Fact]
    public void Stop_ends_the_program_and_the_programs_it_started_where_the_system_lets_keypaste_reach_them()
    {
        using var home = new TemporaryHome();
        var running = home.Running();
        using var child = Started(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", ["/d", "/c", "ping -n 300 127.0.0.1 >nul"])
            : new ProcessStartInfo("/bin/sh", ["-c", "sleep 300 & echo $!; wait"]) { RedirectStandardOutput = true });
        using var listing = Listing(running, "web", "dev");

        listing.Started(child);
        var program = Eventually(running, list => list.Count == 1)[0];
        var grandchild = OperatingSystem.IsWindows() ? (int?)null : int.Parse(child.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);

        var stopped = running.Stop(program);

        Assert.NotNull(stopped);
        Assert.Equal(OperatingSystem.IsWindows(), stopped.Whole);
        Core.Tests.Eventually.Holds(() => child.HasExited, RunningProcess.Wait, "Stop left the program running");

        if (grandchild is { } descendant)
        {
            Core.Tests.Eventually.Holds(() => SystemProcessTree.Instance.Of(descendant) is null, RunningProcess.Wait, $"Stop left the program's own child {descendant} running");
        }

        Assert.Empty(running.List());
    }

    [Fact]
    public void A_program_that_already_exited_leaves_the_list()
    {
        using var home = new TemporaryHome();
        var running = home.Running();
        using var child = Started(Sleeper());
        using var listing = Listing(running, "web", "dev");

        listing.Started(child);
        Eventually(running, list => list.Count == 1);
        child.Kill();
        child.WaitForExit();

        Eventually(running, list => list.Count == 0);
    }

    [Fact]
    public void After_a_restart_a_run_is_found_again_only_by_an_exact_ID_and_start_time()
    {
        using var home = new TemporaryHome();
        var before = home.Running();
        using var child = Started(Sleeper());
        using var listing = Listing(before, "web", "dev");

        listing.Started(child);
        var listed = Eventually(before, list => list.Count == 1)[0];

        var found = Assert.Single(home.Running().List());
        Assert.Equal((listed.Pid, listed.Started, "web", "dev"), (found.Pid, found.Started, found.Project, found.Stage));

        // The file names the same ID with another start time, as a reused ID would read: it is dropped, not found.
        File.WriteAllText(home.File, File.ReadAllText(home.File).Replace(
            $"\"started\": {listed.Started}",
            $"\"started\": {listed.Started + 1}",
            StringComparison.Ordinal));
        Assert.Empty(home.Running().List());

        child.Kill();
    }

    private static Workspace Seeded()
    {
        var workspace = new Workspace();
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(workspace.Vault)!, "project"));
        workspace.Keypaste("project", Workspace.Master, _secret, "set", "ci", "DEPLOY_KEY", "--stage", "dev", "--vault", workspace.Vault);
        return workspace;
    }

    /// <summary>Starts <c>keypaste run --session</c> with a child that waits, answers the app's prompt once, and returns once the child runs.</summary>
    private static RunningProcess Run(Workspace workspace, HeldApp app)
    {
        var run = RunningProcess.Start(
            Built.Keypaste,
            workspace.Environment,
            Path.Combine(Path.GetDirectoryName(workspace.Vault)!, "project"),
            ["run", "--session", "--vault", workspace.Vault, "ci", "--", "sh", "-c", "echo started; sleep 300"]);
        run.CloseInput();
        app.WaitFor("^env-prompt project=");
        app.Send("once");
        run.WaitForOutput("^started$");
        return run;
    }

    /// <summary>The app's list as Activity reads it, one line per program.</summary>
    private static List<string> Listing(HeldApp app)
    {
        // Counted before the command, since its answer can arrive before a count taken after it.
        var before = app.Driver.Output.Count;
        var ends = app.Driver.Output.Count(line => line == "running-end");
        app.Send("running");
        app.WaitFor("^running-end$", ends + 1);
        return [.. app.Driver.Output.Skip(before).TakeWhile(line => line != "running-end").Where(line => line.StartsWith("running pid=", StringComparison.Ordinal))];
    }

    /// <summary>The one program the app lists that <paramref name="which"/> picks, once its starter has told the app.</summary>
    private static string Listed(HeldApp app, Func<string, bool> which)
    {
        string? listed = null;
        Core.Tests.Eventually.Holds(() => (listed = Listing(app).SingleOrDefault(which)) is not null, RunningProcess.Wait, "the app never listed the program");
        return listed!;
    }

    private static int Pid(string listed) => int.Parse(PidPattern().Match(listed).Groups[1].Value, CultureInfo.InvariantCulture);

    private static List<RunningProgram> Eventually(RunningPrograms running, Func<IReadOnlyList<RunningProgram>, bool> holds)
    {
        IReadOnlyList<RunningProgram> list = [];
        Core.Tests.Eventually.Holds(() => holds(list = running.List()), RunningProcess.Wait, () => $"the list held {list.Count} program(s)");
        return [.. list];
    }

    /// <summary>What a release's runner does for a child this test process started, so the test process is its starter.</summary>
    private static RunListing Listing(RunningPrograms running, string project, string stage)
    {
        var word = running.Issue(project, stage, "/vault.kdbx", agent: null);
        return new RunListing(
            (pid, started) => Task.FromResult(running.Add(word, pid, started, "sleeper", Environment.ProcessId)),
            (pid, started) => Task.FromResult(running.End(pid, started)),
            joinsJob: true);
    }

    private static ProcessStartInfo Sleeper() => OperatingSystem.IsWindows()
        ? new ProcessStartInfo("ping.exe", ["-n", "300", "127.0.0.1"]) { RedirectStandardOutput = true }
        : new ProcessStartInfo("/bin/sleep", ["300"]);

    private static Process Started(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        return Process.Start(start)!;
    }

    [GeneratedRegex("pid=([0-9]+)")]
    private static partial Regex PidPattern();

    /// <summary>A home of the test's own, whose list a test reads as an app restarting would.</summary>
    private sealed class TemporaryHome : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-running-").FullName;

        internal string File => Path.Combine(_directory, "running.json");

        internal RunningPrograms Running() => new(File, SystemProcessTree.Instance, SystemProgramStopper.Instance, TimeProvider.System);

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
