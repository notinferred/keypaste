using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Local;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>Which runs of an agent are connected to the vault now.</summary>
/// <param name="Only">Its one run, or null where there is none, there are several, or the system doesn't say which program it is.</param>
/// <param name="Count">How many there are.</param>
internal readonly record struct ConnectedRuns(InputPeer? Only, int Count);

/// <summary>What the person answered about a tool, once it was kept or could not be.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="IsTheirs">Whether it is their tool.</param>
/// <param name="Problem">Why the answer wasn't kept, or null.</param>
internal sealed record ToolAnswered(string Agent, bool IsTheirs, string? Problem);

// Whether an agent is still the person's tool, asked once and before anything of its request is decided, and which program an Allow is for.
public sealed partial class ApproverHandler
{
    private readonly Lock _confirmingLock = new();
    private readonly Dictionary<string, Task<CredentialReply?>> _confirming = new(StringComparer.Ordinal);

    /// <summary>Raised, on the thread that kept it, once the person answered about a tool.</summary>
    internal event EventHandler<ToolAnswered>? ToolAnswered;

    /// <summary>The runs of an agent that are connected to the vault, by its name.</summary>
    internal Func<string, ConnectedRuns> Connected { get; set; } = _ => default;

    /// <summary>What withdraws a question about a tool, which outlasts the request that raised it: a lock or a reload.</summary>
    internal Func<CancellationToken> Waiting { get; init; } = () => CancellationToken.None;

    /// <summary>
    /// What one agent sees of the open vault and may do in it, once the person has said whether it is their tool. A request that waited for
    /// that goes on from here within the time it had from the start.
    /// </summary>
    /// <param name="asker">Who asks.</param>
    /// <param name="line">The patterns its setup line gives the bridge, which limit only an agent without a name.</param>
    /// <param name="cancellationToken">Cancelled when nobody waits for the request any more; the question stays up for the others.</param>
    /// <returns>What decides its request, or why it is refused.</returns>
    internal async ValueTask<(AgentAccess? Access, CredentialReply? Refusal)> AccessAsync(AskingAgent asker, IReadOnlyList<string> line, CancellationToken cancellationToken)
    {
        if (!TryAccess(asker, line, out var access, out var refusal))
        {
            return (null, refusal);
        }

        // Nothing is asked whose answer couldn't be kept, so in a read-only vault such an agent asks each time.
        while (access.NeedsConfirming && _source.KeepsRules)
        {
            if (await ConfirmedAsync(asker, line, cancellationToken).ConfigureAwait(false) is { } unconfirmed)
            {
                return (null, unconfirmed);
            }

            if (!TryAccess(asker, line, out access, out refusal))
            {
                return (null, refusal);
            }
        }

        return (access, null);
    }

    private async ValueTask<CredentialReply?> ConfirmedAsync(AskingAgent asker, IReadOnlyList<string> line, CancellationToken cancellationToken)
    {
        Task<CredentialReply?> asked;

        // One question for every request and window of the agent, whichever comes first.
        lock (_confirmingLock)
        {
            if (!_confirming.TryGetValue(asker.Name!, out asked!))
            {
                // It may have been answered since the rules were read.
                if (!TryAccess(asker, line, out var now, out var refusal) || !now.NeedsConfirming)
                {
                    return refusal;
                }

                asked = Task.Run(() => AskAboutToolAsync(asker, now), CancellationToken.None);
                _confirming.Add(asker.Name!, asked);
            }
        }

        var late = LateAsk.Current;

        if (late is { AgentWaits: false } && !asked.IsCompleted)
        {
            return Refused(AuditMethod.TimedOut, Ownership.SessionAuthority.NotAnsweredYet);
        }

        try
        {
            var answered = await asked.WaitAsync(late?.Call.Remaining(_gate.Clock) ?? _gate.Limits.Window, _gate.Clock, cancellationToken).ConfigureAwait(false);

            if (late is not null)
            {
                late.HasWaited = true;
            }

            return answered;
        }
        catch (TimeoutException)
        {
            return Refused(AuditMethod.TimedOut, "nobody said inside the window whether this is still their tool");
        }
        catch (OperationCanceledException)
        {
            return Refused(AuditMethod.Cancelled, ApprovalAnswers.StoppedWaiting);
        }
    }

    // Its answer is kept even when every request that waited for it has ended.
    private async Task<CredentialReply?> AskAboutToolAsync(AskingAgent asker, AgentAccess access)
    {
        var name = asker.Name!;

        // The question is nobody's request, so no call is told its place in the line and none ends it.
        LateAsk.Current = null;
        LinePlaces.Told = null;

        try
        {
            var maker = ToolMaker.Proven(asker.Maker);
            var allows = access.Rules.YesesOf(name).Where(Holds).ToList();
            ToolQuestion question = new(name, McpClientCatalog.Find(name)?.DisplayName ?? AskWords.AgentName(name), asker.Maker, maker is not null ? ToolYes.ToItsMaker : asker.Run is not null ? ToolYes.ToThisRun : ToolYes.ToNothing)
            {
                Tool = McpClientCatalog.Find(name)?.Id,
                Program = asker.Program,
                Pid = asker.Run?.Pid,
                Folder = asker.Folder,
                Allows = allows.Count,
                SharedAllows = access.Rules.Sentences.Access.Count(sentence => sentence is { Answer: AccessRule.Allow, IsDefault: false } && sentence.Who == Who.AllAgents && Holds(sentence) && !allows.Contains(sentence)),
                Runs = Connected(name).Count,
                At = _gate.Now,
            };
            var cooldownKey = $"tool\0{name}";
            var (said, why) = await _gate.AskAsync(cooldownKey, question, asker.Key, Waiting()).ConfigureAwait(false);

            if (said == ToolAnswer.Unanswered)
            {
                return Refused(why.ToAuditMethod(), why switch
                {
                    ApprovalAnswer.Cooldown => _gate.RefusedLately([cooldownKey], "the question whether this is still the person's tool"),
                    ApprovalAnswer.Cancelled => "the person hasn't said whether this is still their tool",
                    ApprovalAnswer.TimedOut => "nobody said inside the window whether this is still their tool",
                    _ => Explain(why, [cooldownKey]),
                });
            }

            var isTheirs = said == ToolAnswer.Yes;
            var isOutdated = false;
            var problem = Remember(rules =>
            {
                isOutdated = !rules.AwaitsAnswer(name, access.Connection);
                return isOutdated ? throw new InvalidOperationException("its settings changed while the question was up")
                    : isTheirs ? rules.Confirming(name, maker?.Token, asker.Run) : rules.Rejecting(name);
            });
            ToolAnswered?.Invoke(this, new ToolAnswered(name, isTheirs, problem));
            _narrate?.Invoke(problem is null ? $"the person said {name} {(isTheirs ? "is" : "isn't")} their tool" : $"could not keep what the person said of {name}: {problem}");
            return isOutdated ? null
                : problem is not null ? Refused(AuditMethod.Failed, $"what the person said of this tool could not be kept: {problem}")
                : isTheirs ? null
                : Refused(AuditMethod.Prompt, "the person said this isn't their tool");
        }
        finally
        {
            lock (_confirmingLock)
            {
                _confirming.Remove(name);
            }
        }

        bool Holds(AccessSentence sentence) => !sentence.HasEnded && sentence.End?.HasPassed(access.Now) != true;
    }

    /// <summary>What the page of an agent says of which program its settings are for.</summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="agent">The agent's name.</param>
    /// <returns>It, or null for one that isn't connected.</returns>
    internal AgentStanding? StandingOf(AgentRules rules, string agent)
    {
        if (rules.Agents.FirstOrDefault(each => string.Equals(each.Name, agent, StringComparison.Ordinal)) is not { } known)
        {
            return null;
        }

        var runs = RunsFor(known);
        var holds = known.IsAnyProgram ? AllowHolds.ForAnyProgram
            : !known.IsConfirmed ? AllowHolds.NotConfirmed
            : known.Maker is not null ? AllowHolds.ForItsMaker
            : runs.Only is not null ? AllowHolds.ForThisRun
            : runs.Count > 1 ? AllowHolds.SeveralConnected
            : AllowHolds.NotConnected;

        return new AgentStanding(agent, known.Confirmed, holds)
        {
            Maker = ToolMaker.OfToken(known.Maker)?.Name ?? known.Maker,
            IsAnyProgram = known.IsAnyProgram,
            CanBeAnyProgram = ToolMaker.CanBeAnyProgram(agent),
            IsChecked = ToolMaker.CheckedHere(agent) is not null,
            Run = known.Run?.Pid,
            NextRun = holds == AllowHolds.ForThisRun ? runs.Only : null,
            Connected = Connected(agent).Count,
        };
    }

    // A run that holds the agent's Allows and isn't connected counts beside a connected one, since an Allow for that one would end them.
    private ConnectedRuns RunsFor(KnownAgent known)
    {
        var runs = Connected(known.Name);
        return runs.Only is { } only && known.Run is { } holder && holder != only ? new ConnectedRuns(null, runs.Count + 1) : runs;
    }

    /// <summary>Whether an Always allow on this agent's card would hold for the program that asks. While the rules aren't used none is kept, and the answer says why.</summary>
    private bool CanKeepFor(AgentAccess access) =>
        access.Who.Name is not { } name || access.HasItsYeses || access.Rules.AsksUnlessBlocked || (access.IsForAnotherRun && access.Asker.Run is { } run && RunsFor(access.Rules.Agents.First(agent => agent.Name == name)).Only == run);

    /// <summary>
    /// The rules a change comes to, each Allow it adds for an agent without a maker holding for one run: the one that asked, or the agent's one
    /// connected run where the person set it in the app.
    /// </summary>
    /// <param name="held">The rules before.</param>
    /// <param name="changed">The rules after.</param>
    /// <param name="asker">Who asked for what the person allowed on a card, or null for a change made in the app.</param>
    /// <exception cref="ArgumentException">An Allow it adds would hold for no program.</exception>
    private AgentRules Tied(AgentRules held, AgentRules changed, AskingAgent? asker)
    {
        var before = held.Sentences.Access.Select(sentence => sentence.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var agent in changed.Agents)
        {
            if (agent.IsAnyProgram)
            {
                if (!ToolMaker.CanBeAnyProgram(agent.Name) && !held.Agents.Any(was => was.Name == agent.Name && was.IsAnyProgram))
                {
                    throw new ArgumentException($"keypaste checks that {ToolMaker.CheckedHere(agent.Name)!.Name} made this tool, so its settings aren't for any program");
                }

                continue;
            }

            var isAskers = asker?.Name == agent.Name;

            if (!isAskers && !changed.YesesOf(agent.Name).Any(sentence => !before.Contains(sentence.Id)))
            {
                continue;
            }

            if (!agent.IsConfirmed)
            {
                throw new ArgumentException("say first that this is still your tool");
            }

            if (agent.IsForARun)
            {
                var runs = RunsFor(agent);
                changed = changed.Tying(
                    agent.Name,
                    (!isAskers ? runs.Only : agent.Run is null || agent.Run == asker!.Run ? asker!.Run : null) ?? throw new ArgumentException(runs.Count > 1
                        ? "several runs of this tool are open, and keypaste can't tell which one you mean"
                        : "no run of this tool is connected that keypaste can tell from another program"),
                    held);

                // A card's yes says already which run it ends with, by what the person read there.
                changed = isAskers ? changed : changed.EndingAsItsOwn(agent.Name, held);
            }
        }

        return changed;
    }
}
