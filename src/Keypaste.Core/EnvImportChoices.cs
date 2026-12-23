namespace Keypaste.Core;

/// <summary>What a person chose for the lines of a <c>.env</c> before it is saved, each by the variable's name.</summary>
public sealed record EnvImportChoices
{
    /// <summary>Nothing chosen: every line is saved, copied, and typed as it was or by guess.</summary>
    public static EnvImportChoices None { get; } = new();

    /// <summary>The variables to link to the field <see cref="EnvPasteRow.LinkTo"/> offers rather than copy; a name with no offer is copied.</summary>
    public IReadOnlySet<string> Linked { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The variables to leave out: judged and shown, never written.</summary>
    public IReadOnlySet<string> LeftOut { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The type chosen for a variable, written unguessed; one not named here keeps its type or is guessed, and a linked one is a reference.</summary>
    public IReadOnlyDictionary<string, FieldType> Types { get; init; } = new Dictionary<string, FieldType>(StringComparer.Ordinal);
}
