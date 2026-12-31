namespace Keypaste.Model;

/// <summary>One change to one custom field, for <c>Vault.SetFields</c>.</summary>
/// <param name="Name">The field's name.</param>
/// <param name="Value">The new value, or null to keep the value the field already has.</param>
/// <param name="Protect">
/// Whether to protect it. Null keeps an existing field's flag and protects a new field unless its <paramref name="Type"/> is one a person can be shown (<see cref="ProtectsNew"/>).
/// </param>
/// <param name="Type">
/// The type to store for it, which <c>Vault.CreateEntry</c>
/// keeps and <c>Vault.SetFields</c> keeps for a new field, leaving an existing field's alone; null for none.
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
