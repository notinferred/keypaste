using Keypaste.Core.Agents;
using Keypaste.Core.Ownership;

namespace Keypaste.Core.Approval;

/// <summary>An Always allow that lasts until the vault locks: one agent gets one item's field without asking, or the item it picked for a name.</summary>
/// <param name="Agent">The agent's name, its bridge's label.</param>
/// <param name="Item">The item's UUID as hex: the one allowed, or the one picked.</param>
/// <param name="Field">What a request names within the item, as <see cref="RememberedAnswer.Field"/>.</param>
/// <param name="Name">For a pick, the name exactly as the agent's request gave it; null for an item's field.</param>
public sealed record UntilLockedAnswer(string Agent, string Item, string Field, string? Name = null);

/// <summary>An answer that ended, with its item as the prompt showed it, since the vault may no longer be open to name it.</summary>
/// <param name="Answer">The answer.</param>
/// <param name="Shown">The item as the prompt showed it.</param>
public sealed record UntilLockedEnd(UntilLockedAnswer Answer, string Shown);

/// <summary>Answers that ended, and why, as their audit lines say.</summary>
/// <param name="Ended">The answers.</param>
/// <param name="Because">Why they ended.</param>
public sealed record UntilLockedEnding(IReadOnlyList<UntilLockedEnd> Ended, string Because)
{
    /// <summary>Whether the person ended them, rather than keypaste at a lock or a change of rules.</summary>
    public bool ByPerson => UntilLockedAnswers.EndedByThePerson(Because);
}

/// <summary>
/// The Always allows that last until the vault locks, each with the agent's rules it was given under, for one unlock only.
/// </summary>
/// <remarks>
/// Held in the owner's memory alone, never in the rules file, the vault or anywhere else on disk. The end of the unlock it
/// serves ends every one, a change to an agent's rules ends that agent's, and each end is reported through <see cref="Ending"/>
/// so it is recorded.
/// </remarks>
public sealed class UntilLockedAnswers
{
    /// <summary>keypaste's own sentence for a release a person approved and allowed until the vault locks, which the activity log reads.</summary>
    public const string ApprovedUntilLocked = "a person approved this request and allows this item's field to this agent until the vault locks";

    /// <summary>keypaste's own sentence for a pick a person made and gave until the vault locks, which the activity log reads.</summary>
    public const string PickedUntilLocked = "a person picked this item and gives it to this agent for that name until the vault locks";

    /// <summary>Why an answer ended at the vault's lock.</summary>
    public const string EndedAtLock = "the vault locked, which ends an Always allow that lasts until the vault locks";

    /// <summary>Why an answer ended as keypaste quit.</summary>
    public const string EndedAtQuit = "keypaste quit, which ends an Always allow that lasts until the vault locks";

    /// <summary>Why an answer ended when a rule changed.</summary>
    public const string EndedByRuleChange = "a rule for this agent changed, which ends its Always allows that last until the vault locks";

    /// <summary>Why an answer ended when the person forgot it.</summary>
    public const string EndedByForget = "the person forgot it on the agent's page";

    /// <summary>Why an answer ended when the person ended the agent's access from the app's access strip.</summary>
    public const string EndedByPerson = "the person ended this agent's access until the vault locks";

    /// <summary>Why an answer ended when its field's type changed.</summary>
    public const string EndedByTypeChange = "the field's type changed, which ends an Always allow given for its earlier type";

    /// <summary>Whether answers that ended for a reason were ended by the person, rather than by keypaste at a lock or a change of rules.</summary>
    /// <param name="because">Why they ended, as their lines say it.</param>
    /// <returns>Whether the person ended them.</returns>
    public static bool EndedByThePerson(string because)
    {
        ArgumentNullException.ThrowIfNull(because);

        return because.StartsWith(EndedByForget, StringComparison.Ordinal) || because.StartsWith(EndedByPerson, StringComparison.Ordinal);
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<UntilLockedAnswer, (string Governing, string Shown, FieldType? Type)> _held = [];
    private SessionLifetime? _unlock;
    private bool _served;

    /// <summary>Raised, on the thread that ended them, with the answers that ended and why; never while the store's lock is held.</summary>
    public event EventHandler<UntilLockedEnding>? Ending;

    /// <summary>Raised, on the thread that made the change, after an answer is held or any end; never while the store's lock is held.</summary>
    public event EventHandler? Changed;

    /// <summary>Whether another answer can be held, at most as many as the rules file keeps.</summary>
    public bool HasRoom
    {
        get
        {
            lock (_gate)
            {
                return _held.Count < AgentRules.MaximumRemembered;
            }
        }
    }

    /// <summary>The answers one agent holds, in no order.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Its answers.</returns>
    public IReadOnlyList<UntilLockedAnswer> Of(string agent)
    {
        lock (_gate)
        {
            return [.. _held.Keys.Where(held => string.Equals(held.Agent, agent, StringComparison.Ordinal))];
        }
    }

    /// <summary>Every answer held, in no order.</summary>
    /// <returns>The answers.</returns>
    public IReadOnlyList<UntilLockedAnswer> All()
    {
        lock (_gate)
        {
            return [.. _held.Keys];
        }
    }

    /// <summary>Serves one unlock: ends every answer another unlock held, and every answer this one holds as it ends.</summary>
    /// <param name="lifetime">The unlock a request was admitted under.</param>
    public void Serve(SessionLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(lifetime);

        UntilLockedEnding? ended = null;

        lock (_gate)
        {
            if (ReferenceEquals(_unlock, lifetime))
            {
                return;
            }

            ended = Take(_ => true, EndedAtLock);
            _unlock = lifetime;
            _served = true;
        }

        Report(ended);

        // Registered outside the lock: a lifetime already ended runs the callback here, at once.
        lifetime.Ended.Register(() => EndUnlock(lifetime));
    }

    /// <summary>Holds an answer the person gave, under the rules for its agent then.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="governing">What <see cref="AgentRules.GoverningAgent"/> said for its agent when the person gave it.</param>
    /// <param name="shown">The item as the prompt showed it.</param>
    /// <param name="type">The field's type when the person gave it, or null; a request under another type ends it.</param>
    /// <returns>Whether it is held; false when there is no room, or the unlock it was given in has ended, so every answer held is one whose end is reported.</returns>
    public bool Keep(UntilLockedAnswer answer, string governing, string shown, FieldType? type = null)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(governing);
        ArgumentNullException.ThrowIfNull(shown);

        var held = answer with { Item = answer.Item.ToLowerInvariant() };

        lock (_gate)
        {
            if ((_served && _unlock is not { IsLive: true }) || (!_held.ContainsKey(held) && _held.Count >= AgentRules.MaximumRemembered))
            {
                return false;
            }

            _held[held] = (governing, shown, type);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The answer that releases an agent's request unasked under the rules that hold now, ending it first when they moved.</summary>
    /// <param name="answer">The answer a request would be released under.</param>
    /// <param name="rules">The rules now.</param>
    /// <param name="type">The field's type now, or null to leave the type unweighed; another type than the one it was given under ends it.</param>
    /// <returns>Whether it holds.</returns>
    public bool Holds(UntilLockedAnswer answer, AgentRules rules, FieldType? type = null)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(rules);

        var key = answer with { Item = answer.Item.ToLowerInvariant() };
        UntilLockedEnding? retyped = null;

        lock (_gate)
        {
            if (!_held.TryGetValue(key, out var held))
            {
                return false;
            }

            if (type is not null && held.Type is not null && type != held.Type)
            {
                retyped = Take(other => other == key, EndedByTypeChange);
            }
            else if (string.Equals(held.Governing, rules.GoverningAgent(answer.Agent), StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (retyped is not null)
        {
            Report(retyped);
            return false;
        }

        EndMoved(rules);
        return false;
    }

    /// <summary>The item a held pick names for an agent's request, or null.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="name">The name exactly as the request gave it.</param>
    /// <param name="field">What the request names within the item.</param>
    /// <returns>The pick, or null.</returns>
    public UntilLockedAnswer? PickFor(string agent, string name, string field)
    {
        lock (_gate)
        {
            return _held.Keys.FirstOrDefault(held =>
                held.Name is not null
                && string.Equals(held.Agent, agent, StringComparison.Ordinal)
                && string.Equals(held.Name, name, StringComparison.Ordinal)
                && string.Equals(held.Field, field, StringComparison.Ordinal));
        }
    }

    /// <summary>Ends every answer whose agent's rules moved from those it was given under.</summary>
    /// <param name="rules">The rules now.</param>
    public void EndMoved(AgentRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        UntilLockedEnding? ended;

        lock (_gate)
        {
            ended = Take(held => !string.Equals(_held[held].Governing, rules.GoverningAgent(held.Agent), StringComparison.Ordinal), EndedByRuleChange);
        }

        Report(ended);
    }

    /// <summary>Ends every answer one agent holds, as a change made for that agent does.</summary>
    /// <param name="agent">The agent's name.</param>
    public void EndAgent(string agent)
    {
        UntilLockedEnding? ended;

        lock (_gate)
        {
            ended = Take(held => string.Equals(held.Agent, agent, StringComparison.Ordinal), EndedByRuleChange);
        }

        Report(ended);
    }

    /// <summary>Ends every answer one agent holds because the person ended its access; its saved rules are not answers here and stay.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>How many ended.</returns>
    public int EndByPerson(string agent)
    {
        UntilLockedEnding? ended;

        lock (_gate)
        {
            ended = Take(held => string.Equals(held.Agent, agent, StringComparison.Ordinal), EndedByPerson);
        }

        Report(ended);
        return ended?.Ended.Count ?? 0;
    }

    /// <summary>Ends one answer the person forgot.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>Whether it was held.</returns>
    public bool Forget(UntilLockedAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        var key = answer with { Item = answer.Item.ToLowerInvariant() };
        UntilLockedEnding? ended;

        lock (_gate)
        {
            ended = Take(held => held == key, EndedByForget);
        }

        Report(ended);
        return ended is not null;
    }

    private void EndUnlock(SessionLifetime lifetime)
    {
        UntilLockedEnding? ended;

        lock (_gate)
        {
            if (!ReferenceEquals(_unlock, lifetime))
            {
                return;
            }

            ended = Take(_ => true, lifetime.EndedByQuit ? EndedAtQuit : EndedAtLock);
            _unlock = null;
        }

        Report(ended);
    }

    /// <summary>Removes the answers that match, under the store's lock, and says why they ended; null when none did.</summary>
    private UntilLockedEnding? Take(Func<UntilLockedAnswer, bool> ends, string because)
    {
        List<UntilLockedEnd> ended = [.. _held.Where(held => ends(held.Key)).Select(held => new UntilLockedEnd(held.Key, held.Value.Shown))];
        ended.ForEach(end => _held.Remove(end.Answer));
        return ended.Count > 0 ? new UntilLockedEnding(ended, because) : null;
    }

    private void Report(UntilLockedEnding? ended)
    {
        if (ended is not null)
        {
            Ending?.Invoke(this, ended);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
