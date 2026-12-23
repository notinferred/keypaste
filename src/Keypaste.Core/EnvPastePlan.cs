namespace Keypaste.Core;

/// <summary>What saving one pasted line does to its key.</summary>
public enum EnvPasteChange
{
    /// <summary>The stage has no such key, and it would be added.</summary>
    New = 0,

    /// <summary>The stage has it with another value, which would be replaced where it lives and kept in history.</summary>
    Replaces = 1,

    /// <summary>The stage already has it with the same value, and nothing would be written.</summary>
    Unchanged = 2,

    /// <summary>It would not be saved, as <see cref="EnvPasteRow.Reason"/> says.</summary>
    Refused = 3,
}

/// <summary>One line of a paste as its preview shows it: a name and what saving does to it, never a value.</summary>
/// <param name="Key">The variable's name; empty for a line that could not be read as one.</param>
/// <param name="Line">The line of the paste it starts on, from 1.</param>
/// <param name="Change">What saving does to it.</param>
/// <param name="Reason">Why it is refused, naming entries and never a value; empty otherwise.</param>
public sealed record EnvPasteRow(string Key, int Line, EnvPasteChange Change, string Reason)
{
    /// <summary>The other environments that change with it, because the item it is written on is tagged into them too.</summary>
    public IReadOnlyList<ProjectMembership> AlsoIn { get; init; } = [];

    /// <summary>The item it is written on, when it is not refused.</summary>
    public EntryName? Entry { get; init; }

    /// <summary>Whether <see cref="Entry"/> is one of the project's own items, as <see cref="EnvKeyWrite.IsOwnItem"/> says.</summary>
    public bool IsOwnItem { get; init; }

    /// <summary>The type the save stores for it, or null to keep the one it has.</summary>
    public FieldType? Type { get; init; }

    /// <summary>Whether <see cref="Type"/> is keypaste's guess, kept marked until the person confirms it.</summary>
    public bool TypeGuessed { get; init; }

    /// <summary>The type the variable has now, as <see cref="EnvKeyWrite.HeldType"/> says; null for a new or refused one.</summary>
    public FieldType? HeldType { get; init; }

    /// <summary>The one other item's field holding the same value, which Link to stores a reference to rather than a copy; null when none or several do.</summary>
    public EntryReference? LinkTo { get; init; }

    /// <summary>Whether the save links it to <see cref="LinkTo"/>.</summary>
    public bool IsLinked { get; init; }

    /// <summary>Whether the person left it out, so the save writes nothing for it.</summary>
    public bool IsLeftOut { get; init; }

    /// <summary>What the reader changed or left as it is in the line's value, such as a removed inline comment.</summary>
    public IReadOnlyList<DotEnvNoteKind> Notes { get; init; } = [];

    /// <inheritdoc/>
    public bool Equals(EnvPasteRow? other) =>
        other is not null
        && string.Equals(Key, other.Key, StringComparison.Ordinal)
        && Line == other.Line
        && Change == other.Change
        && string.Equals(Reason, other.Reason, StringComparison.Ordinal)
        && AlsoIn.SequenceEqual(other.AlsoIn)
        && Entry == other.Entry
        && Type == other.Type
        && TypeGuessed == other.TypeGuessed
        && LinkTo == other.LinkTo
        && IsLinked == other.IsLinked
        && IsLeftOut == other.IsLeftOut
        && Notes.SequenceEqual(other.Notes);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Key, Line, Change, Reason, AlsoIn.Count, Entry, Type, IsLinked);
}

/// <summary>What saving a pasted <c>.env</c>, or one <c>NAME=value</c>, into a stage would do, planned before anything is written.</summary>
/// <remarks>
/// Every row is judged on its own, so a preview can name each refused line while the rest are saved; <see cref="Write"/>
/// holds only the rows nothing refused and nobody left out, and every new variable gets its own item. It holds the
/// values it would write and never shows one.
/// </remarks>
public sealed class EnvPastePlan
{
    internal EnvPastePlan(IReadOnlyList<EnvPasteRow> rows, IReadOnlyList<DotEnvNote> notes, EnvWritePlan write, string? refusal)
    {
        Rows = rows;
        Notes = notes;
        Write = write;
        Refusal = refusal;
    }

    /// <summary>Every line that names a variable or could not be read, in the paste's order.</summary>
    public IReadOnlyList<EnvPasteRow> Rows { get; }

    /// <summary>What the reader interpreted in the paste, such as a removed inline comment.</summary>
    public IReadOnlyList<DotEnvNote> Notes { get; }

    /// <summary>How many of the paste's lines hold only a comment, which no save keeps.</summary>
    public int CommentLines { get; init; }

    /// <summary>
    /// The write of every row neither refused nor left out, which <see cref="EnvStore.TryApply"/> applies whole; refused with
    /// <see cref="Refusal"/> when nothing can be saved.
    /// </summary>
    public EnvWritePlan Write { get; }

    /// <summary>Why nothing in the paste can be saved, such as an unreadable line or no variable at all; null otherwise.</summary>
    public string? Refusal { get; }

    /// <summary>Whether saving would write anything.</summary>
    public bool WritesAnything => Refusal is null && Write.WritesAnything;

    /// <summary>Whether any row is refused.</summary>
    public bool RefusesAny => Rows.Any(row => row.Change == EnvPasteChange.Refused);
}
