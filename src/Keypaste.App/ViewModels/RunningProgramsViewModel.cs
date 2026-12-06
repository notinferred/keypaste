using System.Collections.ObjectModel;
using System.Globalization;
using Keypaste.App.Resources;
using Keypaste.Core.Launch;

namespace Keypaste.App.ViewModels;

/// <summary>One program keypaste started that still runs, as Activity lists it: what it is and where its values came from, never a value.</summary>
internal sealed class RunningProgramRow
{
    internal RunningProgramRow(RunningProgram program, TimeZoneInfo zone, Action<RunningProgramRow> stop)
    {
        Program = program;
        Name = program.Program;
        Stage = string.Create(CultureInfo.InvariantCulture, $"{program.Project} · {program.Stage}");
        Started = UseText.Started(TimeZoneInfo.ConvertTime(program.StartedAt, zone));
        By = program.Agent ?? Strings.FromATerminal;
        StopCommand = new RelayCommand(() => stop(this));
    }

    internal RunningProgram Program { get; }

    /// <summary>The program's file name.</summary>
    public string Name { get; }

    /// <summary>Its project and stage.</summary>
    public string Stage { get; }

    /// <summary>When the app listed it.</summary>
    public string Started { get; }

    /// <summary>The agent that started it, or that a terminal did.</summary>
    public string By { get; }

    /// <summary>What Stop's button says to a screen reader.</summary>
    public string StopName => UseText.Stop(Name);

    public RelayCommand StopCommand { get; }
}

/// <summary>
/// Activity's Running now: the programs keypaste started with values that still run, each with Stop, which ends it and what it started.
/// </summary>
/// <remarks>
/// The app starts none of them; it lists what a terminal's <c>keypaste run</c> or an agent's run told it about, and Stop ends only a
/// program that still matches its ID and start time (<see cref="RunningPrograms"/>). A Stop says when a program it started may be out
/// of reach.
/// </remarks>
internal sealed partial class RunningProgramsViewModel : ObservableObject
{
    private readonly RunningPrograms _running;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private string _said = string.Empty;

    /// <param name="running">The app's list.</param>
    /// <param name="clock">The clock start times are shown against.</param>
    /// <param name="post">Runs an action on the screen's thread, where the list changes.</param>
    internal RunningProgramsViewModel(RunningPrograms running, TimeProvider clock, Action<Action> post)
    {
        _running = running ?? throw new ArgumentNullException(nameof(running));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _post = post ?? throw new ArgumentNullException(nameof(post));
        Follow(_running, new WeakReference<RunningProgramsViewModel>(this));
        Refresh();
    }

    /// <summary>The programs, oldest first.</summary>
    public ObservableCollection<RunningProgramRow> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    /// <summary>What the last Stop did, or empty.</summary>
    public string Said
    {
        get => _said;
        private set
        {
            if (SetProperty(ref _said, value))
            {
                OnPropertyChanged(nameof(HasSaid));
            }
        }
    }

    public bool HasSaid => _said.Length > 0;

    /// <summary>Reads the list again, which drops any program that has ended.</summary>
    internal void Refresh()
    {
        Rows.Clear();

        foreach (var program in _running.List())
        {
            Rows.Add(new RunningProgramRow(program, _clock.LocalTimeZone, Stop));
        }

        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>What a Stop says: that it stopped the program and what it started, or that some of those may still run.</summary>
    internal static string Stopped(StoppedProgram stopped) => UseText.Stopped(stopped.Program.Program, stopped.Whole);

    /// <summary>What a lock that stopped programs says: each one, with its project and stage.</summary>
    internal static string StoppedAtLock(IReadOnlyList<StoppedProgram> stopped) =>
        UseText.LockStopped(string.Join(", ", stopped.Select(one => string.Create(CultureInfo.InvariantCulture, $"{one.Program.Program} ({one.Program.Project} · {one.Program.Stage})"))));


    private void Stop(RunningProgramRow row)
    {
        Said = _running.Stop(row.Program) is { } stopped
            ? Stopped(stopped)
            : UseText.HadEnded(row.Name);
        Refresh();
    }

    /// <summary>Reads the list again as it changes, for as long as the screen lives: the list outlives every screen that shows it.</summary>
    private static void Follow(RunningPrograms running, WeakReference<RunningProgramsViewModel> screen)
    {
        void OnChanged(object? sender, EventArgs e)
        {
            if (screen.TryGetTarget(out var shown))
            {
                shown._post(shown.Refresh);
            }
            else
            {
                running.Changed -= OnChanged;
            }
        }

        running.Changed += OnChanged;
    }
}
