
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

    /// <summary>Whether it is a <see cref="KnownPlainFields"/> name that is hidden only as a value of its project is, so an address built in the same item still fills it in.</summary>
    internal bool FillsThoughHidden { get; init; }

    /// <summary>Whether the person hid this note on screen; it says nothing of what an agent, a command or a browser gets.</summary>
    public bool IsMarkedHidden { get; init; }

    /// <summary>Whether a later version of keypaste keeps which notes are hidden in a form this one can't read, so every note is hidden and that can't be changed here.</summary>
    public bool IsHideKeptByNewer { get; init; }
}

/// <summary>One change to one custom field, for <see cref="Vault.SetFields"/>.</summary>
/// <param name="Name">The field's name.</param>
/// <param name="Value">The new value, or null to keep the value the field already has.</param>
/// <param name="Protect">
/// Whether to protect it. Null keeps an existing field's flag and protects a new field unless its <paramref name="Type"/> is one a person can be shown (<see cref="ProtectsNew"/>).
/// </param>
/// <param name="Type">
/// The type to store for it, which <see cref="Vault.CreateEntry(VaultEntry, IReadOnlyList{FieldWrite}, IReadOnlyList{string})"/>
/// keeps and <see cref="Vault.SetFields"/> keeps for a new field, leaving an existing field's alone; null for none.
/// </param>
/// <param name="TypeGuessed">Whether <paramref name="Type"/> is keypaste's guess, kept marked until the person confirms it.</param>
public sealed record FieldWrite(string Name, string? Value, bool? Protect = null, FieldType? Type = null, bool TypeGuessed = false)
{
    /// <summary>Whether a new field of this type is protected: every type but those a person can be shown, and a field with no type.</summary>
    /// <param name="type">The new field's type, or null for none.</param>
    /// <returns>False only for Text, URL, Email, Date and Checkbox.</returns>
    public static bool ProtectsNew(FieldType? type) => type is not { } typed || FieldTypes.Of(typed).Group != FieldMenuGroup.CanBeShown;

    /// <summary>The field's name only, so a log line or a debugger never shows the value.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
}
