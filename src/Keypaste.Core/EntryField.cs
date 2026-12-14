
namespace Keypaste.Core;

/// <summary>One custom field of an entry, named and never valued.</summary>
/// <param name="Name">The field's name, as the file holds it.</param>
/// <param name="IsProtected">Whether KeePass protects it in memory and in the file's inner stream.</param>
/// <param name="IsReadOnly">
/// Whether keypaste leaves it to KeePassXC: its name is one <see cref="FieldNameRules.IsWritable"/>
/// refuses, such as <c>otp</c>.
/// </param>
public sealed record EntryField(string Name, bool IsProtected, bool IsReadOnly)
{
    /// <summary>The type stored for it, or null when none is; <see cref="FieldTypes.ShownAs"/> says how it shows either way.</summary>
    public FieldType? Type { get; init; }

    /// <summary>Whether keypaste guessed <see cref="Type"/> and the person has not yet confirmed it.</summary>
    public bool IsTypeGuessed { get; init; }
}

/// <summary>One change to one custom field, for <see cref="Vault.SetFields"/>.</summary>
/// <param name="Name">The field's name.</param>
/// <param name="Value">The new value, or null to keep the value the field already has.</param>
/// <param name="Protect">
/// Whether to protect it. Null keeps an existing field's flag and protects a new field.
/// </param>
/// <param name="Type">
/// The type to store for it, which <see cref="Vault.CreateEntry(VaultEntry, IReadOnlyList{FieldWrite}, IReadOnlyList{string})"/>
/// keeps and <see cref="Vault.SetFields"/> leaves alone; null for none.
/// </param>
/// <param name="TypeGuessed">Whether <paramref name="Type"/> is keypaste's guess, kept marked until the person confirms it.</param>
public sealed record FieldWrite(string Name, string? Value, bool? Protect = null, FieldType? Type = null, bool TypeGuessed = false)
{
    /// <summary>The field's name only, so a log line or a debugger never shows the value.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
}
