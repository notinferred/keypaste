namespace Keypaste.Core.Approval;

/// <summary>What one typed value is held for: the agent that asked, and the project, stage and variable it asked for.</summary>
/// <param name="Agent">The agent's name, its bridge's label, which a run must come from to receive it.</param>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
/// <param name="Variable">The variable.</param>
public sealed record OneUseBinding(string Agent, string Project, string Stage, string Variable);

/// <summary>
/// A value the person typed with Use once for an agent's request, held in the owner's memory for the one run that agent starts
/// next through its bridge's <c>run</c> tool for the same project, stage and variable, within <see cref="ValueRequestRules.OneUseWindow"/>.
/// </summary>
/// <remarks>
/// <para>
/// The value never goes back to the agent: the bridge receives it only inside a run's set, which goes into the child's environment
/// and is scrubbed from what the run prints, as every value of a run is. The first run that matches takes it, whatever that run's
/// answer, so it is used at most once, and keeps it only with its own question while that stays open; an unmatched value expires at the end of its window, and every value ends with the unlock.
/// </para>
/// <para>
/// Held only in memory, never in the vault, the rules file or anywhere on disk. A string cannot be wiped, so the reference is
/// dropped at once and the memory is the garbage collector's, as a released value's is.
/// </para>
/// </remarks>
public sealed class OneUseValues
{
    private readonly Lock _gate = new();
    private readonly Dictionary<OneUseBinding, (string Value, Deadline Until, string Lifetime)> _held = [];
    private readonly TimeProvider _clock;
    private readonly TimeSpan _window;

    /// <summary>Holds values for one owner.</summary>
    /// <param name="clock">What the window runs on.</param>
    /// <param name="window">How long a value waits for its run; <see cref="ValueRequestRules.OneUseWindow"/> unless a test gives another.</param>
    public OneUseValues(TimeProvider clock, TimeSpan? window = null)
    {
        ArgumentNullException.ThrowIfNull(clock);

        _clock = clock;
        _window = window ?? ValueRequestRules.OneUseWindow;
    }

    /// <summary>How many values wait for their run, expired ones not counted.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                Expire();
                return _held.Count;
            }
        }
    }

    /// <summary>Holds one value for its run, replacing one held for the same binding.</summary>
    /// <param name="binding">Who may use it, and for what.</param>
    /// <param name="value">The value the person typed.</param>
    /// <param name="lifetime">The unlock it was typed under, which alone may use it.</param>
    public void Hold(OneUseBinding binding, string value, string lifetime)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentException.ThrowIfNullOrEmpty(value);
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            Expire();
            _held[binding] = (value, Deadline.Starting(_clock, _window), lifetime);
        }
    }

    /// <summary>Takes every value held for one agent's run of one project's stage, so none of them can be used again.</summary>
    /// <param name="agent">The agent the run comes from.</param>
    /// <param name="project">The run's project.</param>
    /// <param name="stage">The run's stage.</param>
    /// <param name="lifetime">The unlock the run was admitted under.</param>
    /// <returns>Each variable and its value, in name order; empty when none waits.</returns>
    public IReadOnlyList<EnvVariable> TakeFor(string agent, string project, string stage, string lifetime)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            Expire();

            var taken = _held
                .Where(pair => string.Equals(pair.Key.Agent, agent, StringComparison.Ordinal)
                    && string.Equals(pair.Key.Project, project, StringComparison.Ordinal)
                    && string.Equals(pair.Key.Stage, stage, StringComparison.Ordinal))
                .ToList();

            foreach (var (binding, _) in taken)
            {
                _held.Remove(binding);
            }

            return
            [
                .. taken
                    .Where(pair => string.Equals(pair.Value.Lifetime, lifetime, StringComparison.Ordinal))
                    .OrderBy(pair => pair.Key.Variable, StringComparer.Ordinal)
                    .Select(pair => new EnvVariable(pair.Key.Variable, pair.Value.Value)),
            ];
        }
    }

    /// <summary>Drops every value, as a lock does.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _held.Clear();
        }
    }

    // Under the gate: a value whose window ended on either clock is gone.
    private void Expire()
    {
        foreach (var binding in _held.Where(pair => pair.Value.Until.HasExpired(_clock)).Select(pair => pair.Key).ToList())
        {
            _held.Remove(binding);
        }
    }
}

/// <summary>
/// The names a person denied in this unlock, by who asked: an agent's or a terminal's request for one of them is refused without
/// a prompt until the vault locks, so a requester cannot keep reaching the person by asking again (THREATS.md T-11).
/// </summary>
/// <remarks>Held in the owner's memory for one unlock; a new unlock starts with none.</remarks>
public sealed class ValueDenials
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTimeOffset At, string Lifetime)> _denied = new(StringComparer.Ordinal);

    /// <summary>Records a denial.</summary>
    /// <param name="key">Who asked and for what, from <see cref="ValueRequestRules.DeniedKey"/>.</param>
    /// <param name="at">When.</param>
    /// <param name="lifetime">The unlock it was denied under.</param>
    public void Deny(string key, DateTimeOffset at, string lifetime)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            _denied[key] = (at, lifetime);
        }
    }

    /// <summary>Lets requesters ask again for a name the person denied, as Activity's Let it ask again does.</summary>
    /// <param name="where">The project and stage, or the item, as <see cref="ValueRequestRules.DeniedKey"/> took it.</param>
    /// <param name="variable">The variable or field.</param>
    /// <param name="requester">Whether a requester's key, as <see cref="ValueRequestRules.DeniedKey"/> took it, is one to let ask again.</param>
    /// <param name="recorded">Writes the line that names the change, before anything ends, answering whether it was written; none end when it was not.</param>
    /// <returns>How many denials ended.</returns>
    public int Forget(string where, string variable, Func<string, bool> requester, Func<bool> recorded)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(recorded);

        // A key is DeniedKey's "value", the requester, the place and the name, joined by NULs.
        const string prefix = "value\0";
        var suffix = $"\0{where}\0{variable}";

        lock (_gate)
        {
            var ended = _denied.Keys
                .Where(key => key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith(suffix, StringComparison.Ordinal) && key.Length >= prefix.Length + suffix.Length
                    && requester(key[prefix.Length..^suffix.Length]))
                .ToList();

            if (ended.Count == 0 || !recorded())
            {
                return 0;
            }

            ended.ForEach(key => _denied.Remove(key));
            return ended.Count;
        }
    }

    /// <summary>When the person denied this request in this unlock, or null when they did not.</summary>
    /// <param name="key">Who asks and for what.</param>
    /// <param name="lifetime">The unlock asked under.</param>
    /// <returns>The time of the denial.</returns>
    public DateTimeOffset? DeniedAt(string key, string lifetime)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (_gate)
        {
            return _denied.TryGetValue(key, out var denied) && string.Equals(denied.Lifetime, lifetime, StringComparison.Ordinal) ? denied.At : null;
        }
    }
}
