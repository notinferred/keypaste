using Keypaste.Core.Clients;
using Keypaste.Local;

namespace Keypaste.Core.Agents;

/// <summary>
/// The run each agent without a maker was confirmed or allowed something in, kept in this process alone. What it is allowed holds only
/// while that run does: a lock keeps it, and the end of the run or of keypaste ends it.
/// </summary>
/// <remarks>
/// The rules file can't say that a run has ended, and after a crash nobody could write it. So each reading of the rules leaves out every yes
/// of such an agent that this process didn't see kept for a run that still goes on, and the next change leaves them out of the file. A
/// keypaste started again has seen none, so none comes back to life, not even for a run that goes on.
/// </remarks>
/// <param name="isLive">Whether a run still goes on, or null to ask the system.</param>
public sealed class AgentRuns(Func<InputPeer, bool>? isLive = null)
{
    private readonly Func<InputPeer, bool> _isLive = isLive ?? (run => RunningProgram.Of(run, SystemProcessTree.Instance, signatures: null) is not null);
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Vault, string Agent, string? Connection), Tie> _ties = [];
    private readonly Dictionary<(string Agent, InputPeer Run), AgentMaker> _makers = [];

    /// <summary>The runs this process knows of.</summary>
    public static AgentRuns OfThisProcess { get; } = new();

    /// <summary>Whether a run goes on, and is the one its number names now.</summary>
    /// <param name="run">The run.</param>
    internal bool IsLive(InputPeer run) => _isLive(run);

    private sealed record Tie(InputPeer Run, IReadOnlySet<string> Yeses);

    /// <summary>The rules with each such agent's run, and without what it was allowed in one that has ended.</summary>
    /// <param name="vault">The vault's key.</param>
    /// <param name="rules">The rules as they were kept.</param>
    internal AgentRules Of(string vault, AgentRules rules)
    {
        foreach (var agent in rules.Agents.Where(agent => agent.IsForARun))
        {
            var tie = TieOf((vault, agent.Name, agent.Connection));
            rules = rules.WithoutYeses(agent.Name, but: tie?.Yeses).With(agent with { Run = tie?.Run });
        }

        return rules;
    }

    /// <summary>Remembers the runs and yeses of rules once they are kept.</summary>
    /// <param name="vault">The vault's key.</param>
    /// <param name="rules">The rules that hold now.</param>
    internal void Keep(string vault, AgentRules rules)
    {
        var yeses = rules.Sentences.Access.Where(sentence => sentence.Answer == AccessRule.Allow).Select(sentence => sentence.Id).ToHashSet(StringComparer.Ordinal);

        lock (_gate)
        {
            foreach (var kept in _ties.Keys.Where(key => key.Vault == vault).ToList())
            {
                _ties.Remove(kept);
            }

            foreach (var agent in rules.Agents.Where(agent => agent is { IsForARun: true, Run: not null }))
            {
                _ties.Add((vault, agent.Name, agent.Connection), new Tie(agent.Run!, yeses));
            }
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

    private Tie? TieOf((string Vault, string Agent, string? Connection) key)
    {
        lock (_gate)
        {
            if (!_ties.TryGetValue(key, out var tie))
            {
                return null;
            }

            if (_isLive(tie.Run))
            {
                return tie;
            }

            _ties.Remove(key);
            return null;
        }
    }
}
