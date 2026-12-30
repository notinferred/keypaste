namespace Keypaste.Core;

/// <summary>What writing keys to one environment of a project would do, planned before anything is written.</summary>
/// <remarks>
/// <see cref="EnvStore.Plan"/> checks everything that could refuse a key, so a plan without a
/// <see cref="Refusal"/> either writes whole or not at all. It holds the values it would write and
/// never shows one.
/// </remarks>
public sealed class EnvWritePlan
{
    private readonly IReadOnlyDictionary<string, string> _values;

    internal EnvWritePlan(
        string project,
        string environment,
        IReadOnlyList<EnvKeyWrite> keys,
        IReadOnlyDictionary<string, string> values,
        string tag,
        string? refusal)
    {
        Project = project;
        Environment = environment;
        Keys = keys;
        _values = values;
        Tag = tag;
        Refusal = refusal;
    }

    /// <summary>The project written to.</summary>
    public string Project { get; }

    /// <summary>The environment written to.</summary>
    public string Environment { get; }

    /// <summary>Every key, ordinal-sorted by name.</summary>
    public IReadOnlyList<EnvKeyWrite> Keys { get; }

    /// <summary>Why nothing can be written, naming each key and entry concerned; null when the plan can be applied.</summary>
    public string? Refusal { get; }

    /// <summary>Whether applying creates an item of its own for a new variable (<see cref="EnvKeyWrite.CreatesItem"/>).</summary>
    public bool CreatesItems => Refusal is null && Keys.Any(key => key.CreatesItem && key.Change == EnvWriteChange.New);

    /// <summary>The names that would be added, ordinal-sorted.</summary>
    public IReadOnlyList<string> Created => Named(EnvWriteChange.New);

    /// <summary>The names whose value would be replaced, ordinal-sorted.</summary>
    public IReadOnlyList<string> Updated => Named(EnvWriteChange.Replaces);

    /// <summary>How many keys already hold the value.</summary>
    public int Unchanged => Keys.Count(key => key.Change == EnvWriteChange.Unchanged);

    /// <summary>Whether applying would write anything.</summary>
    public bool WritesAnything => Refusal is null && Keys.Any(key => key.Change != EnvWriteChange.Unchanged);

    /// <summary>The environment's member tag, which a created item carries.</summary>
    internal string Tag { get; }

    /// <summary>The keys to write, grouped by the entry they are written on.</summary>
    internal IEnumerable<IGrouping<EntryName, EnvKeyWrite>> ToWrite =>
        Keys.Where(key => key.Change != EnvWriteChange.Unchanged).GroupBy(key => key.Entry);

    /// <summary>The keys to write, grouped by their entry and what the write does to them, in the order each group's first key comes.</summary>
    internal IEnumerable<IGrouping<(EntryName Entry, EnvWriteChange Change), EnvKeyWrite>> ToWriteByChange =>
        Keys.Where(key => key.Change != EnvWriteChange.Unchanged).GroupBy(key => (key.Entry, key.Change));

    /// <summary>Whether it plans exactly these keys, as a plan shown before did, so applying it does what was shown.</summary>
    /// <param name="shown">The keys of the plan shown.</param>
    /// <returns><see langword="true"/> when every key, its change, entry, field and other environments are the same, in the same order.</returns>
    public bool Matches(IReadOnlyList<EnvKeyWrite> shown) => Keys.SequenceEqual(shown);

    /// <summary>The plan for one key, or null when it has none.</summary>
    internal EnvKeyWrite? For(string key) =>
        Keys.FirstOrDefault(write => string.Equals(write.Key, key, StringComparison.Ordinal));

    /// <summary>The field each key on an entry is held in or added as, changed or not.</summary>
    internal IEnumerable<string> FieldsOn(EntryName entry) =>
        Keys.Where(key => key.Entry == entry).Select(key => key.Field);

    internal string Value(string key) => _values[key];

    internal static EnvWritePlan Refused(string project, string environment, string refusal) =>
        new(project, environment, [], new Dictionary<string, string>(StringComparer.Ordinal), string.Empty, refusal);

    private List<string> Named(EnvWriteChange change) =>
        [.. Keys.Where(key => key.Change == change).Select(key => key.Key)];
}

/// <summary>What removing one key of an environment did.</summary>
public enum EnvRemoveOutcome
{
    /// <summary>The environment has no such key on the entry asked for, and nothing changed.</summary>
    NothingMatched = 0,

    /// <summary>The key is on more than one entry and none was named; nothing changed.</summary>
    Ambiguous = 1,

    /// <summary>The key cannot be removed by keypaste, as <see cref="EnvRemoval.Refusal"/> says; nothing changed.</summary>
    Refused = 2,

    /// <summary>The field was removed from its entry, whose history keeps it.</summary>
    FieldRemoved = 3,

    /// <summary>The item held nothing but the variable and moved to Trash, where it can be restored with its value.</summary>
    ItemTrashed = 4,
}

/// <summary>What <see cref="EnvStore.Remove"/> did and where.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Source">Where the key lived, when one entry held it.</param>
/// <param name="Refusal">Why nothing was removed, naming the entries concerned; empty otherwise.</param>
public sealed record EnvRemoval(EnvRemoveOutcome Outcome, EnvSource? Source, string Refusal);
