namespace Keypaste.Model;

/// <summary>What a write does to one key of an environment.</summary>
public enum EnvWriteChange
{
    /// <summary>The environment has no such key, and it would be added as a field.</summary>
    New = 0,

    /// <summary>The environment has it with another value, which would be replaced where it lives and kept in history.</summary>
    Replaces = 1,

    /// <summary>The environment already has it with the same value, and it would not be written.</summary>
    Unchanged = 2,
}

/// <summary>One key of a write plan: its name, what happens to it and where it lives or goes, never its value.</summary>
/// <param name="Key">The variable's name.</param>
/// <param name="Change">What the write does to it.</param>
/// <param name="Entry">The entry holding it, or the one it is added to.</param>
/// <param name="Field">The field holding it, named as the key.</param>
public sealed record EnvKeyWrite(string Key, EnvWriteChange Change, EntryName Entry, string Field)
{
    /// <summary>
    /// The other environments, of this project or another, that <see cref="Entry"/> is tagged into, in ordinal order:
    /// each one gains or changes this key too when it is written.
    /// </summary>
    public IReadOnlyList<ProjectMembership> AlsoIn { get; init; } = [];

    /// <summary>
    /// Whether <see cref="Entry"/> is one of the project's own items, in its group under <c>env</c> as <see cref="EnvConvention.IsHomeGroup"/>
    /// reads the groups' own names, never a group whose one name is <c>env/&lt;project&gt;</c>.
    /// </summary>
    /// <remarks>Left out of equality, since it follows from <see cref="Entry"/> within one project's plan.</remarks>
    public bool IsOwnItem { get; init; }

    /// <summary>Whether <see cref="Entry"/> is the variable's own item, which the write creates, titled with its name and tagged into the stage.</summary>
    public bool CreatesItem { get; init; }

    /// <summary>The type the write stores for the field, or null to keep the one it has.</summary>
    public FieldType? Type { get; init; }

    /// <summary>Whether <see cref="Type"/> is keypaste's guess, kept marked until the person confirms it.</summary>
    public bool TypeGuessed { get; init; }

    /// <summary>Whether the write protects the value, which every one but a marked key's is (<c>Projects.NotSecretKeys</c>).</summary>
    /// <remarks>Left out of equality, since it follows from the key's mark and <see cref="Type"/>.</remarks>
    public bool IsProtected { get; init; } = true;

    /// <summary>The type the field has now, or null for a new variable.</summary>
    /// <remarks>Left out of equality: a write that keeps the type is the same write whatever that type is.</remarks>
    public FieldType? HeldType { get; init; }

    /// <inheritdoc/>
    public bool Equals(EnvKeyWrite? other) =>
        other is not null
        && string.Equals(Key, other.Key, StringComparison.Ordinal)
        && Change == other.Change
        && Entry == other.Entry
        && string.Equals(Field, other.Field, StringComparison.Ordinal)
        && CreatesItem == other.CreatesItem
        && Type == other.Type
        && TypeGuessed == other.TypeGuessed
        && AlsoIn.SequenceEqual(other.AlsoIn);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Key, Change, Entry, Field, CreatesItem, Type, AlsoIn.Count);
}
