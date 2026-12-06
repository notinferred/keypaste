using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The app's list of the programs keypaste started (D.19): only a program a release's starter started is listed, under the release's
/// project and stage; a program that ended leaves; Stop ends only a program that still matches its ID and start time; and after a
/// restart the file finds a run again only by an exact ID and start time.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RunningProgramsTests : IDisposable
{
    private const int _starter = 4100;
    private const int _child = 4200;
    private const long _started = 777_000;
    private const string _vault = "/home/you/work.kdbx";

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-running-tests-").FullName;
    private readonly FakeTree _tree = new();
    private readonly FakeStopper _stopper = new();
    private readonly ManualClock _clock = new();

    public RunningProgramsTests()
    {
        _tree.Set(new ProcessFacts(_starter, "/usr/local/bin/keypaste", 1, 1_000));
        _tree.Set(new ProcessFacts(_child, "/usr/bin/npm", _starter, _started));
    }

    private string FilePath => Path.Combine(_home, "running.json");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void A_program_its_releases_starter_started_is_listed_under_the_releases_project_and_stage_with_no_value()
    {
        var running = List();
        var listing = running.Issue("web", "dev", _vault, agent: null);

        var (listed, reason) = running.Add(listing, _child, _started, "/usr/local/bin/npm", _starter);

        Assert.True(listed, reason);
        var program = Assert.Single(running.List());
        Assert.Equal(("npm", "web", "dev", (string?)null, _vault), (program.Program, program.Project, program.Stage, program.Agent, program.Vault));

        // The file holds the listing's names and the process, and nothing a release carried.
        var written = File.ReadAllText(FilePath);
        Assert.Contains("\"project\": \"web\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain(listing, written, StringComparison.Ordinal);
    }

    [Fact]
    public void An_agents_run_is_listed_with_the_agent_the_release_named()
    {
        var running = List();
        var (listed, _) = running.Add(running.Issue("api", "prod", _vault, "claude-code"), _child, _started, "node", _starter);

        Assert.True(listed);
        Assert.Equal("claude-code", Assert.Single(running.List()).Agent);
    }

    [Fact]
    public void Nothing_is_listed_that_keypaste_did_not_start()
    {
        var running = List();
        _tree.Set(new ProcessFacts(5000, "/usr/bin/vim", 1, 3_000));

        Assert.False(running.Add("not-issued-here", _child, _started, "npm", _starter).Listed);
        Assert.False(running.Add(running.Issue("web", "dev", _vault, null), 5000, 3_000, "vim", _starter).Listed);
        Assert.False(running.Add(running.Issue("web", "dev", _vault, null), _child, _started + 1, "npm", _starter).Listed);
        Assert.False(running.Add(running.Issue("web", "dev", _vault, null), _child, _started, "npm", starter: null).Listed);

        var spent = running.Issue("web", "dev", _vault, null);
        Assert.True(running.Add(spent, _child, _started, "npm", _starter).Listed);
        Assert.Single(running.List());

        _tree.Set(new ProcessFacts(_child + 1, "/usr/bin/node", _starter, _started));
        Assert.False(running.Add(spent, _child + 1, _started, "node", _starter).Listed);

        var late = running.Issue("web", "dev", _vault, null);
        _clock.Advance(RunningPrograms.ListingLasts);
        Assert.False(running.Add(late, _child + 1, _started, "node", _starter).Listed);
        Assert.Single(running.List());
    }

    [Fact]
    public void A_program_that_ended_leaves_the_list_whether_or_not_its_starter_said_so()
    {
        var running = List();
        running.Add(running.Issue("web", "dev", _vault, null), _child, _started, "npm", _starter);
        _tree.Set(new ProcessFacts(_child + 1, "/usr/bin/node", _starter, _started + 5));
        running.Add(running.Issue("web", "dev", _vault, null), _child + 1, _started + 5, "node", _starter);

        Assert.True(running.End(_child, _started));
        _tree.Remove(_child + 1);

        Assert.Empty(running.List());
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Stop_ends_a_program_only_while_its_ID_and_start_time_still_match()
    {
        var running = List();
        running.Add(running.Issue("web", "dev", _vault, null), _child, _started, "npm", _starter);
        var program = Assert.Single(running.List());

        Assert.NotNull(running.Stop(program));
        Assert.Equal([_child], _stopper.Stopped);
        Assert.Empty(running.List());

        // The ID now names another process: it is dropped, never ended.
        running.Add(running.Issue("web", "dev", _vault, null), _child, _started, "npm", _starter);
        var reused = Assert.Single(running.List());
        _tree.Set(new ProcessFacts(_child, "/usr/bin/other", _starter, _started + 99));

        Assert.Null(running.Stop(reused));
        Assert.Equal([_child], _stopper.Stopped);
        Assert.Empty(running.List());
    }

    [Fact]
    public void Stop_where_ends_each_program_it_selects_and_only_those()
    {
        var running = List();
        _tree.Set(new ProcessFacts(_child + 1, "/usr/bin/node", _starter, _started + 5));
        running.Add(running.Issue("web", "dev", _vault, null), _child, _started, "npm", _starter);
        running.Add(running.Issue("api", "prod", "/home/you/other.kdbx", null), _child + 1, _started + 5, "node", _starter);

        var stopped = running.StopWhere(program => program.Vault == _vault);

        Assert.Equal(["npm"], stopped.Select(one => one.Program.Program));
        Assert.Equal([_child], _stopper.Stopped);
        Assert.Equal(["node"], running.List().Select(program => program.Program));
    }

    [Fact]
    public void After_a_restart_a_run_is_found_again_only_by_an_exact_ID_and_start_time()
    {
        var before = List();
        _tree.Set(new ProcessFacts(_child + 1, "/usr/bin/node", _starter, _started + 5));
        before.Add(before.Issue("web", "dev", _vault, null), _child, _started, "npm", _starter);
        before.Add(before.Issue("api", "prod", _vault, "claude-code"), _child + 1, _started + 5, "node", _starter);

        // The first still runs; the second's ID now names a newer process.
        _tree.Set(new ProcessFacts(_child + 1, "/usr/bin/sshd", 1, _started + 500));
        var after = List();

        var found = Assert.Single(after.List());
        Assert.Equal((_child, _started, "npm", "web", "dev"), (found.Pid, found.Started, found.Program, found.Project, found.Stage));
        Assert.DoesNotContain("node", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_damaged_file_reads_as_empty()
    {
        File.WriteAllText(FilePath, "{\"running\": [{\"pid\": \"x\"}");

        Assert.Empty(List().List());
    }

    private RunningPrograms List() => new(FilePath, _tree, _stopper, _clock);

    private sealed class FakeTree : IProcessTree
    {
        private readonly Dictionary<int, ProcessFacts> _processes = [];

        internal void Set(ProcessFacts process) => _processes[process.Pid] = process;

        internal void Remove(int pid) => _processes.Remove(pid);

        public ProcessFacts? Of(int pid) => _processes.GetValueOrDefault(pid);
    }

    private sealed class FakeStopper : IProgramStopper
    {
        internal List<int> Stopped { get; } = [];

        public bool Stop(int pid, long started)
        {
            Stopped.Add(pid);
            return false;
        }
    }
}
