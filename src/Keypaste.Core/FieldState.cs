namespace Keypaste.Core;

/// <summary>One field of an item as it was at one moment, for <see cref="Vault.PutBackField"/> to undo a change of that field alone.</summary>
/// <remarks>It says whether a value is the one it was read from, by a keyed digest whose key never leaves this process, and holds no value.</remarks>
public sealed class FieldState
{
    internal FieldState(string field, long second, byte[] digest, IReadOnlyList<EntryField> fields, bool isHidden, string? keptKind)
    {
        Field = field;
        Second = second;
        Digest = digest;
        Fields = fields;
        IsHidden = isHidden;
        KeptKind = keptKind;
    }

    /// <summary>The field's name, as the vault holds it.</summary>
    public string Field { get; }

    /// <summary>The whole second the item was last changed in, which the revision holding this state carries too.</summary>
    internal long Second { get; }

    internal byte[] Digest { get; }

    /// <summary>The item's custom fields in their order, each with its type.</summary>
    internal IReadOnlyList<EntryField> Fields { get; }

    /// <summary>Whether the person had hidden it as a note.</summary>
    internal bool IsHidden { get; }

    /// <summary>The kind the item kept in the file, or null when it kept none and its kind was told from what it holds.</summary>
    internal string? KeptKind { get; }

    /// <summary>What this computer knew the field by, or null where nothing keeps that.</summary>
    internal TypeLedger.KnownType? Known { get; init; }

    /// <summary>What project records had for the variable this field holds, which a deletion ends.</summary>
    internal IReadOnlyList<Projects.ProjectVariableId> Variables { get; init; } = [];
}
