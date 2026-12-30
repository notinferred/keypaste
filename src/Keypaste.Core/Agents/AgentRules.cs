using Keypaste.Messages.Requests;

namespace Keypaste.Core.Agents;

/// <summary>One agent this computer knows by the name <c>setup</c> or Connect gave its bridge.</summary>
/// <param name="Name">The name, the bridge's <c>--client-label</c>.</param>
public sealed record KnownAgent(string Name)
{
    /// <summary>Its ID in <see cref="AgentConnections"/> when it was connected here; null where the rules are from a keypaste that kept none, or until they are written.</summary>
    internal string? Connection { get; init; }

    /// <summary>The maker its settings are for, as <see cref="Clients.ToolMaker.Token"/> names it, or null for none. A token this keypaste doesn't know is no program's.</summary>
    public string? Maker { get; init; }

    /// <summary>Whether the person said that it is their tool, since an agent was no longer known by its name alone.</summary>
    public bool IsConfirmed { get; init; }

    /// <summary>Whether the person lets any program that uses its name have what is set for it.</summary>
    public bool IsAnyProgram { get; init; }

    /// <summary>Whether it saw less than a newly connected agent does when its vault last kept that, for as long as the rules that said so aren't used.</summary>
    internal bool SawLess { get; init; }
}

/// <summary>
/// What agents get on this computer from one vault: the sentences the person wrote, the agents connected in it, and the field types this
/// computer's app confirmed. Kept in <c>agents.toml</c> under the keypaste home and never in a vault, so a synced or edited vault releases
/// nothing more.
/// </summary>
public sealed record AgentRules
{
    /// <summary>The most agents the file keeps.</summary>
    public const int MaximumAgents = 64;

    /// <summary>The most field types the file records; past it, <see cref="RecordsFull"/> decides every unrecorded field as at least a Secret.</summary>
    public const int MaximumRecords = 8192;

    private readonly IReadOnlyList<KnownAgent> _agents = [];

    /// <summary>What holds before the person sets anything, with no agent connected.</summary>
    public static AgentRules Defaults { get; } = new();

    /// <summary>What the person said agents may do and see, as sentences.</summary>
    public AccessSentences Sentences { get; init; } = AccessSentences.Defaults;

    /// <summary>The agents this computer knows, by name.</summary>
    /// <exception cref="ArgumentException">Two share a name, or there are more than <see cref="MaximumAgents"/>.</exception>
    public IReadOnlyList<KnownAgent> Agents
    {
        get => _agents;
        init
        {
            ArgumentNullException.ThrowIfNull(value);

            if (value.Select(agent => agent.Name).Distinct(StringComparer.Ordinal).Count() != value.Count || value.Count > MaximumAgents)
            {
                throw new ArgumentException($"agents need distinct names, at most {MaximumAgents}", nameof(value));
            }

            _agents = [.. value];
        }
    }

    /// <summary>
    /// The type this computer last knew each item's field by, keyed by <see cref="RecordKey"/>: the type the person set or confirmed in this
    /// app, or, for a type stricter than Text, the strictest it was seen with; a looser type stored since is decided as the recorded one.
    /// </summary>
    public IReadOnlyDictionary<string, FieldType> Records { get; private init; } = new Dictionary<string, FieldType>(StringComparer.Ordinal);

    /// <summary>Whether a record could not be kept because <see cref="MaximumRecords"/> are, so every unrecorded field counts as at least a Secret.</summary>
    public bool RecordsFull { get; private init; }

    /// <summary>Whether the rules a person set can't be followed, so every value not blocked is asked about, one marked "not secret" too.</summary>
    internal bool AsksUnlessBlocked { get; private init; }

    /// <summary>Whether all agents saw less than a newly connected one does when the vault last kept that, for as long as the rules that said so aren't used.</summary>
    internal bool AllSawLess { get; init; }

    /// <summary>The type this computer recorded for an item's field, or null; a Secret for any unrecorded field once <see cref="RecordsFull"/>.</summary>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The custom field's name.</param>
    /// <returns>The type, or null.</returns>
    public FieldType? ConfirmedFor(string item, string field) =>
        Records.TryGetValue(RecordKey(item, field), out var type) ? FieldTypes.OfText(type) : RecordsFull ? FieldType.Secret : null;

    /// <summary>Whether this computer recorded a stricter type for a field than the vault now stores, so a looser one set elsewhere waits for the person.</summary>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The custom field's name.</param>
    /// <param name="type">The type the vault stores.</param>
    /// <returns>True until the type is confirmed here.</returns>
    public bool WaitsFor(string item, string field, FieldType type) => ConfirmedFor(item, field) is { } recorded && FieldTypes.Strictness(recorded) > FieldTypes.Strictness(type);

    /// <summary>The key a field's record is kept under: a short hash of its item and name, so the file names neither.</summary>
    /// <param name="item">The item's UUID as hex, in any case.</param>
    /// <param name="field">The field's name.</param>
    /// <returns>Sixteen lower-case hex characters.</returns>
    public static string RecordKey(string item, string field)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{item.ToLowerInvariant()}\n{field}")))[..16];
    }

    /// <summary>These rules recording a field's type as the person set or confirmed it in this computer's app, in place of any earlier record for that field.</summary>
    /// <param name="confirmed">The item's field and its type.</param>
    /// <returns>The new rules; when <see cref="MaximumRecords"/> are kept and the field has none, <see cref="RecordsFull"/>, never a record let go.</returns>
    /// <exception cref="ArgumentException">The record names no item or field.</exception>
    public AgentRules Confirming(ConfirmedType confirmed)
    {
        ArgumentNullException.ThrowIfNull(confirmed);

        if (!IsItem(confirmed.Item) || confirmed.Field.Length == 0 || !Enum.IsDefined(confirmed.Type))
        {
            throw new ArgumentException("a confirmed type names an item, a field and a type", nameof(confirmed));
        }

        return Recording(RecordKey(confirmed.Item, confirmed.Field), confirmed.Type);
    }

    /// <summary>
    /// These rules recording types seen in the vault, each only where it is stricter than Text and than what is recorded, so a looser type
    /// written later by another program or a synced copy keeps the stricter rule.
    /// </summary>
    /// <param name="seen">Types by <see cref="RecordKey"/>.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Seeing(IReadOnlyDictionary<string, FieldType> seen)
    {
        ArgumentNullException.ThrowIfNull(seen);

        var rules = this;

        foreach (var (key, type) in seen.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (FieldTypes.Strictness(type) > 0 && (!rules.Records.TryGetValue(key, out var held) || FieldTypes.Strictness(type) > FieldTypes.Strictness(held)))
            {
                rules = rules.Recording(key, type);
            }
        }

        return rules;
    }

    /// <summary>These rules recording the types this computer's keypaste decided for values it wrote, each in place of the one recorded, looser or stricter.</summary>
    /// <param name="decided">Types by <see cref="RecordKey"/>.</param>
    /// <returns>The new rules.</returns>
    internal AgentRules Deciding(IReadOnlyDictionary<string, FieldType> decided) =>
        decided.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Where(pair => Records.ContainsKey(pair.Key))
            .Aggregate(this, (rules, pair) => rules.Recording(pair.Key, pair.Value));

    private AgentRules Recording(string key, FieldType type)
    {
        if (!Records.ContainsKey(key) && Records.Count >= MaximumRecords)
        {
            return this with { RecordsFull = true };
        }

        return this with { Records = new Dictionary<string, FieldType>(Records, StringComparer.Ordinal) { [key] = type } };
    }

    /// <inheritdoc/>
    public bool Equals(AgentRules? other) =>
        other is not null
        && _agents.SequenceEqual(other._agents)
        && RecordsFull == other.RecordsFull
        && AsksUnlessBlocked == other.AsksUnlessBlocked
        && AllSawLess == other.AllSawLess
        && Records.Count == other.Records.Count
        && Records.All(record => other.Records.TryGetValue(record.Key, out var type) && type == record.Value)
        && (ReferenceEquals(Sentences, other.Sentences) || string.Equals(AgentRulesFile.Canonical(Defaults with { Sentences = Sentences }), AgentRulesFile.Canonical(Defaults with { Sentences = other.Sentences }), StringComparison.Ordinal));

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(_agents.Count, Records.Count, Sentences.Access.Count);

    /// <summary>These rules as a file holds them, its sections read in turn, nothing confirmed by a person.</summary>
    internal AgentRules Read(IReadOnlyDictionary<string, FieldType> records, bool recordsFull) => this with { Records = records, RecordsFull = recordsFull };

    /// <summary>These rules with every field type unrecorded counting as at least a Secret, as when the file's seal does not hold.</summary>
    internal AgentRules WithRecordsFull() => this with { RecordsFull = true };

    /// <summary>
    /// What any of several rules refuse, over the defaults, with every type not recorded counted as at least a Secret: every never, the
    /// agents they know, and each recorded type no looser than a Secret, the strictest where they differ; nothing they allow is left.
    /// </summary>
    /// <param name="several">The rules.</param>
    internal static AgentRules OnlyBlocks(IReadOnlyList<AgentRules> several)
    {
        var refused = AccessSentences.OnlyRefusing([.. several.Select(each => each.Sentences)]);

        var agents = several.SelectMany(each => each.Agents).GroupBy(agent => agent.Name, StringComparer.Ordinal)
            .Select(same => new KnownAgent(same.Key) { Connection = same.Select(agent => agent.Connection).FirstOrDefault(id => id is not null) })
            .Take(MaximumAgents);

        // Of two as strict, the one a never names; a Secret is what an unrecorded field counts as.
        var records = several.SelectMany(each => each.Records)
            .Where(record => record.Value != FieldType.Secret && FieldTypes.Strictness(record.Value) >= FieldTypes.Strictness(FieldType.Secret))
            .GroupBy(record => record.Key, record => record.Value, StringComparer.Ordinal)
            .Select(same => (same.Key, Type: same.OrderByDescending(type => FieldTypes.Strictness(type)).ThenByDescending(type => refused.Access.Any(sentence => sentence.Answer == AccessRule.Block && sentence.Kind == new RuledType(type))).First()))
            .OrderByDescending(record => FieldTypes.Strictness(record.Type))
            .Take(MaximumRecords)
            .ToDictionary(record => record.Key, record => record.Type, StringComparer.Ordinal);

        return Defaults.WithRecordsFull() with { Agents = [.. agents], Records = records, Sentences = refused };
    }

    /// <summary>These rules with other agents connected as well.</summary>
    /// <param name="agents">The agents, whose IDs count over the rules' own.</param>
    internal AgentRules AlsoKnowing(IReadOnlyList<KnownAgent> agents) =>
        this with { Agents = [.. agents.Concat(_agents).DistinctBy(agent => agent.Name, StringComparer.Ordinal).Take(MaximumAgents)] };

    /// <summary>
    /// These rules once they start over: each agent that saw less, and all agents where they did, is shown nothing until the person says what,
    /// unless they still say what is hidden from it. The only agent's page sets that for all agents, so there it is said for them alone.
    /// </summary>
    internal AgentRules KeepingLessSeen() => this with
    {
        AllSawLess = false,
        Agents = [.. _agents.Select(agent => agent with { SawLess = false })],
        Sentences = Sentences with
        {
            Seen =
            [
                .. Sentences.Seen,
                .. (AllSawLess ? [Who.AllAgents] : (IEnumerable<Who>)[])
                    .Concat(AllSawLess && _agents.Count == 1 ? [] : _agents.Where(agent => agent.SawLess).Select(agent => Who.Agent(agent.Name)))
                    .Where(who => !SeenChoice.IsLessThanNew(Sentences, who))
                    .Select(who => new SightSentence(AccessStatement.NewId(), who, AccessPlace.Everywhere, Sight.Unlisted)),
            ],
        },
    };

    /// <summary>These rules asking about every value a never doesn't refuse, while the rules a person set can't be followed.</summary>
    internal AgentRules AskingByDefault() => this with { AsksUnlessBlocked = true };

    private static bool Same(string left, string? right) => string.Equals(left, right, StringComparison.Ordinal);

    /// <summary>Whether a value is an item's UUID as hex.</summary>
    internal static bool IsItem(string item) => item.Length == 32 && item.All(char.IsAsciiHexDigit);

    /// <summary>These rules with an agent connected in the vault: one that isn't gets nothing of it.</summary>
    /// <param name="name">A named agent's label.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">The name is not one agent's.</exception>
    public AgentRules Connecting(string name)
    {
        if (!AgentNames.IsNamed(name))
        {
            throw new ArgumentException("an agent's name is the one setup or Connect gave its bridge", nameof(name));
        }

        return _agents.Any(agent => Same(agent.Name, name)) ? this : this with { Agents = [.. _agents, new KnownAgent(name)] };
    }

    /// <summary>
    /// These rules with an agent no longer connected in the vault: what it may do without asking, what it was shown and more values at once than it would get without its own number end, and what refuses it or hides something from it stays. The last
    /// agent takes what all agents may do without asking, and were shown, with it, since the only agent's page sets that.
    /// </summary>
    /// <param name="name">Its label.</param>
    /// <returns>The new rules.</returns>
    public AgentRules Disconnecting(string name)
    {
        var isLast = _agents.All(agent => Same(agent.Name, name));

        // Without its own number it gets all agents', or the default once theirs goes with the last agent.
        var most = Sentences.MostTogether(Who.AllAgents);
        most = isLast ? Math.Min(most, SetRequestRules.DefaultFields) : most;

        return this with
        {
            Agents = [.. _agents.Where(agent => !Same(agent.Name, name))],
            Sentences = Sentences with
            {
                Access = [.. Sentences.Access.Where(sentence => sentence.Answer != AccessRule.Allow || !IsIts(sentence.Who))],
                Seen = [.. Sentences.Seen.Where(sentence => sentence.IsDefault || sentence.Sight != Sight.Shown || !IsIts(sentence.Who))],
                Together = [.. Sentences.Together.Where(sentence => sentence.Most <= most || !IsIts(sentence.Who))],
            },
        };

        bool IsIts(Who who) => (who.Name is { } one && Same(one, name)) || (isLast && who == Who.AllAgents);
    }
}
