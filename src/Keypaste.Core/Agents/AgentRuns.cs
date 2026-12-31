using Keypaste.Core.Clients;
using Keypaste.Local;

namespace Keypaste.Core.Agents;

/// <summary>
/// The run each agent without a maker was confirmed or allowed something in, kept in this process alone. What it is allowed holds only
/// while that run does: a lock keeps it, and the end of the run or of keypaste ends it.
/// </summary>
/// <remarks>
/// The rules file can't say that a run has ended, and after a crash nobody could write it. So each reading of the rules leaves out every yes
/// that ends with a run (<see cref="AgentRules.RunEnding"/>) and that this process didn't see kept for one that still goes on, and the next
/// change leaves them out of the file. Each yes keeps the run it was given for, whatever is allowed or connected after. A keypaste started again has seen none, so none comes back to life, not even for a run that goes on.
/// </remarks>
/// <param name="isLive">Whether a run still goes on, or null to ask the system.</param>
public sealed class AgentRuns(Func<InputPeer, bool>? isLive = null)
{
    private readonly Func<InputPeer, bool> _isLive = isLive ?? RunningProgram.IsLive;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Tied> _tied = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Agent, InputPeer Run), AgentMaker> _makers = [];

    /// <summary>The runs this process knows of.</summary>
    public static AgentRuns OfThisProcess { get; } = new();

    /// <summary>Whether a run goes on, and is the one its number names now.</summary>
    /// <param name="run">The run.</param>
    internal bool IsLive(InputPeer run) => _isLive(run);

    /// <summary>What holds for a run in one vault.</summary>
    /// <param name="Agents">Each such agent's run, by its name and its ID.</param>
    /// <param name="Yeses">Each yes's run, by the yes's ID.</param>
    private sealed record Tied(IReadOnlyDictionary<(string Agent, string? Connection), InputPeer> Agents, IReadOnlyDictionary<string, InputPeer> Yeses)
    {
        internal static Tied Nothing { get; } = new(new Dictionary<(string, string?), InputPeer>(), new Dictionary<string, InputPeer>(StringComparer.Ordinal));

        internal Tied While(Func<InputPeer, bool> isLive)
        {
            var ended = Agents.Values.Concat(Yeses.Values).Distinct().Where(run => !isLive(run)).ToHashSet();
            return ended.Count == 0 ? this : new Tied(Agents.Where(tie => !ended.Contains(tie.Value)).ToDictionary(), Yeses.Where(tie => !ended.Contains(tie.Value)).ToDictionary(StringComparer.Ordinal));
        }
    }

    /// <summary>The rules with each such agent's run, and without what it was allowed in one that has ended.</summary>
    /// <param name="vault">The vault's key.</param>
    /// <param name="rules">The rules as they were kept.</param>
    internal AgentRules Of(string vault, AgentRules rules)
    {
        var tied = LiveIn(vault);

        foreach (var agent in rules.Agents.Where(agent => agent.IsForARun))
        {
            rules = rules.With(agent with { Run = tied.Agents.GetValueOrDefault((agent.Name, agent.Connection)) });
        }

        return rules.Without(rules.Sentences.Access.Where(sentence => rules.RunEnding(sentence) is not null && !tied.Yeses.ContainsKey(sentence.Id)));
    }

    /// <summary>Remembers the runs and yeses of rules once they are kept.</summary>
    /// <param name="vault">The vault's key.</param>
    /// <param name="rules">The rules that hold now.</param>
    internal void Keep(string vault, AgentRules rules)
    {
        lock (_gate)
        {
            var before = _tied.GetValueOrDefault(vault, Tied.Nothing);
            Dictionary<string, InputPeer> yeses = new(StringComparer.Ordinal);

            foreach (var sentence in rules.Sentences.Access)
            {
                if (rules.RunEnding(sentence) is { } agent && (before.Yeses.GetValueOrDefault(sentence.Id) ?? rules.Agents.FirstOrDefault(each => each.Name == agent)?.Run) is { } run)
                {
                    yeses[sentence.Id] = run;
                }
            }

            // One that nobody can say is connected now is read without its run, and has it again once that can be said.
            _tied[vault] = new Tied(
                rules.Agents.Where(agent => agent.IsForARun).Select(agent => (Key: (agent.Name, agent.Connection), Run: agent.Run ?? before.Agents.GetValueOrDefault((agent.Name, agent.Connection))))
                    .Where(tie => tie.Run is not null).ToDictionary(tie => tie.Key, tie => tie.Run!),
                yeses);
        }
    }

    /// <summary>
    /// Who made the program that asks, by what was found once in its run: a tool that updates its own file while it is open no longer
    /// matches that file, and is the same program.
    /// </summary>
    /// <param name="agent">The name it gives, or null.</param>
    /// <param name="run">Its run, or null.</param>
    /// <param name="found">What was found of it now.</param>
    internal AgentMaker MakerOf(string? agent, InputPeer? run, AgentMaker found)
    {
        if (agent is null || run is null)
        {
            return found;
        }

        lock (_gate)
        {
            if (found.Check != MakerCheck.Matches)
            {
                return _makers.GetValueOrDefault((agent, run), found);
            }

            foreach (var ended in _makers.Keys.Where(known => !_isLive(known.Run)).ToList())
            {
                _makers.Remove(ended);
            }

            _makers[(agent, run)] = found;
            return found;
        }
    }

    // A run that was once found to have ended is let go, so nothing it had comes back.
    private Tied LiveIn(string vault)
    {
        lock (_gate)
        {
            return !_tied.TryGetValue(vault, out var tied) ? Tied.Nothing : _tied[vault] = tied.While(_isLive);
        }
    }
}
