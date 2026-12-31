namespace Keypaste.Projects;

/// <summary>Another ID of a project or stage, as its record keeps it.</summary>
/// <param name="Id">The other ID.</param>
/// <param name="Is">The ID it stands for now, or empty for a project or stage that was deleted.</param>
internal sealed record ProjectAlias(string Id, string Is);

/// <summary>One stage of a project as its record names it.</summary>
/// <param name="Id">The stage's ID.</param>
/// <param name="Name">The stage's name, as its tags spell it.</param>
public sealed record ProjectStageId(string Id, string Name)
{
    /// <summary>Its names before a rename, so a merge that keeps the copy without the rename still finds it.</summary>
    public IReadOnlyList<string> Formerly { get; init; } = [];

    /// <summary>The stage's parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    /// <summary>The stage under another name, its own kept as a former one.</summary>
    internal ProjectStageId RenamedTo(string name) => string.Equals(Name, name, StringComparison.Ordinal) ? this : this with
    {
        Name = name,
        Formerly = [.. Formerly.Append(Name).Where(former => !string.Equals(former, name, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
    };

    /// <summary>Whether <paramref name="other"/>, of the same stage, was renamed from this one's name, and this one not from its.</summary>
    internal bool WasReplacedBy(ProjectStageId other) =>
        other.Formerly.Contains(Name, StringComparer.Ordinal) && !Formerly.Contains(other.Name, StringComparer.Ordinal);
}

/// <summary>One variable as its record names it: the item and the field that hold its value.</summary>
/// <param name="Id">The variable's ID, which a reference's <c>?id=</c> carries.</param>
/// <param name="Item">The item's UUID, as hex.</param>
/// <param name="Field">The field holding the value, which is the variable's name.</param>
public sealed record ProjectVariableId(string Id, string Item, string Field)
{
    /// <summary>The variable's parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    /// <summary>Whether this names one item's field.</summary>
    internal bool Names(string item, string field) =>
        string.Equals(Item, item, StringComparison.OrdinalIgnoreCase) && string.Equals(Field, field, StringComparison.Ordinal);
}

/// <summary>The person's pick of which item answers for a variable in one stage, where two items hold it with different values.</summary>
/// <param name="Stage">The stage's ID.</param>
/// <param name="Variable">The ID of the variable that wins: one item's field.</param>
public sealed record ProjectPick(string Stage, string Variable)
{
    /// <summary>When it was picked, or null for one an earlier keypaste kept, which is older than any with a time.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>The pick's parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }
}

/// <summary>A project's record: its ID, its name, and the IDs of its stages and variables.</summary>
/// <param name="Id">The project's ID.</param>
/// <param name="Name">The project's name, as its tags spell it.</param>
/// <param name="Stages">Each stage the record has given an ID.</param>
/// <param name="Variables">Each variable the record has given an ID.</param>
public sealed record ProjectRecord(string Id, string Name, IReadOnlyList<ProjectStageId> Stages, IReadOnlyList<ProjectVariableId> Variables)
{
    /// <summary>The record entry's UUID, or null for a record not written yet.</summary>
    internal Guid? Entry { get; init; }

    /// <summary>A new ID from the system's random generator, none of <paramref name="taken"/>, which it joins.</summary>
    internal static string NewId(ISet<string> taken)
    {
        string id;

        do
        {
            id = RandomNumberGenerator.GetString(ProjectIds.Alphabet, ProjectIds.Length);
        }
        while (!taken.Add(id));

        return id;
    }

    /// <summary>When the record entry was created, which orders two records of one project.</summary>
    internal DateTime Created { get; init; }

    /// <summary>When the record entry last changed, which settles two names of one project.</summary>
    internal DateTime Modified { get; init; }

    /// <summary>The IDs of variables removed from the project, kept so a reference carrying one is refused rather than resolved by its name.</summary>
    public IReadOnlyList<string> Removed { get; init; } = [];

    /// <summary>The names the project had before a rename, so a reference spelling one still follows its IDs here.</summary>
    public IReadOnlyList<string> Formerly { get; init; } = [];

    /// <summary>Each stage's picks between two items holding one variable with different values.</summary>
    public IReadOnlyList<ProjectPick> Picks { get; init; } = [];

    /// <summary>What the person said of the project's keys: which are not secret, and which no longer are.</summary>
    internal IReadOnlyList<ProjectKeyMark> Marks { get; init; } = [];

    /// <summary>Other IDs of the same project or of one of its stages, as another copy of the vault gave them; everything follows them.</summary>
    internal IReadOnlyList<ProjectAlias> Same { get; init; } = [];

    /// <summary>IDs the project or a stage no longer goes by; only references and refusals follow them.</summary>
    internal IReadOnlyList<ProjectAlias> Earlier { get; init; } = [];

    /// <summary>The ID the record gives one item's field, or null.</summary>
    /// <param name="item">The item's UUID.</param>
    /// <param name="field">The field.</param>
    /// <returns>The variable's ID, or null when the record names no such variable.</returns>
    public string? VariableId(string? item, string field) =>
        item is null ? null : Variables.FirstOrDefault(variable => variable.Names(item, field))?.Id;
}

/// <summary>A project record entry as the vault holds it: its UUID, its creation time and its <c>keypaste.</c> fields.</summary>
internal sealed record StoredProjectRecord(Guid Entry, DateTime Created, IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>When the entry last changed.</summary>
    public DateTime Modified { get; init; }

    /// <summary>The <c>keypaste.</c> fields of each of the entry's history versions, which hold IDs a merge of two edits may have dropped.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> History { get; init; } = [];
}
