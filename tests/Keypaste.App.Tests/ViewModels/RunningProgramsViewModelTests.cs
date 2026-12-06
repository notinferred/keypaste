using Keypaste.App.Session;
using Keypaste.App.ViewModels;
using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.ViewModels;

/// <summary>
/// Activity's Running now (D.19): each program keypaste started shows its program, project and stage, start and who started it, never a
/// value; Stop says when what it started may be out of reach; and a lock with Stop programs at lock stops only the locked vault's.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RunningProgramsViewModelTests : IDisposable
{
    private const int _starter = 300;
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-running-vm-").FullName;
    private readonly Tree _tree = new();
    private readonly Stopper _stopper = new();
    private readonly ManualClock _clock = new() { Zone = TimeZoneInfo.Utc };

    private string Work => Path.Combine(_home, "work.kdbx");

    private string Other => Path.Combine(_home, "other.kdbx");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void Each_row_names_the_program_its_project_and_stage_its_start_and_who_started_it()
    {
        var running = Listed((401, "web", "dev", Work, null), (402, "api", "prod", Work, "claude-code"));
        var screen = new RunningProgramsViewModel(running, _clock, action => action());

        Assert.True(screen.HasRows);
        Assert.Equal(
            [("npm", "web · dev", "Started 14:03", "From a terminal"), ("npm", "api · prod", "Started 14:03", "claude-code")],
            screen.Rows.Select(row => (row.Name, row.Stage, row.Started, row.By)));
    }

    [Fact]
    public void Stop_ends_the_program_says_what_may_still_run_and_the_row_leaves()
    {
        var running = Listed((401, "web", "dev", Work, null));
        var screen = new RunningProgramsViewModel(running, _clock, action => action());

        screen.Rows[0].StopCommand.Execute(null);

        Assert.Equal([401], _stopper.Stopped);
        Assert.Equal("Stopped npm; programs it moved out of its group may still run.", screen.Said);
        Assert.False(screen.HasRows);
    }

    [Fact]
    public void A_lock_stops_only_the_programs_whose_vault_is_no_longer_unlocked()
    {
        var running = Listed((401, "web", "dev", Work, null), (402, "api", "prod", Other, null));

        var stopped = RunsAtLock.Stop(running, _home, [Other]);

        Assert.Equal([401], stopped.Select(one => one.Program.Pid));
        Assert.Equal([402], running.List().Select(program => program.Pid));
        Assert.Equal("keypaste locked and stopped the programs it started: npm (web · dev).", RunningProgramsViewModel.StoppedAtLock(stopped));
    }

    private RunningPrograms Listed(params (int Pid, string Project, string Stage, string Vault, string? Agent)[] programs)
    {
        var running = new RunningPrograms(Path.Combine(_home, "running.json"), _tree, _stopper, _clock);

        foreach (var (pid, project, stage, vault, agent) in programs)
        {
            _tree.Add(new ProcessFacts(pid, "/usr/bin/npm", _starter, pid * 10L));
            Assert.True(running.Add(running.Issue(project, stage, vault, agent), pid, pid * 10L, "npm", _starter).Listed);
        }

        return running;
    }

    private sealed class Tree : IProcessTree
    {
        private readonly Dictionary<int, ProcessFacts> _processes = [];

        internal void Add(ProcessFacts process) => _processes[process.Pid] = process;

        public ProcessFacts? Of(int pid) => _processes.GetValueOrDefault(pid);
    }

    private sealed class Stopper : IProgramStopper
    {
        internal List<int> Stopped { get; } = [];

        public bool Stop(int pid, long started)
        {
            Stopped.Add(pid);
            return false;
        }
    }
}
