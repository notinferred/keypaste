namespace Keypaste.Model;

/// <summary>One field of a shared item, as the recipient's keypaste shows it.</summary>
/// <param name="Name">
/// The field's name: <c>username</c>, <c>password</c>, <c>url</c> or <c>notes</c> for a standard field, which
/// <see cref="FieldNameRules.IsStandard"/> keeps any custom field from being called, else the custom field's own name.
/// </param>
/// <param name="Value">The field's value.</param>
/// <param name="Type">
/// The field's type, which decides whether the recipient's keypaste masks it until shown and keeps it protected; a standard field's is
/// fixed (<see cref="StandardType"/>).
/// </param>
public sealed record ShareField(string Name, string Value, FieldType Type)
{
    /// <summary>The standard fields, by the name a share gives them.</summary>
    public static readonly IReadOnlyList<string> Standard = ["username", "password", "url", "notes"];

    /// <summary>Whether this is a standard field rather than a custom one.</summary>
    public bool IsStandard => Standard.Contains(Name, StringComparer.Ordinal);

    /// <summary>Whether a field written from it is protected, as a new field of its type is.</summary>
    public bool Protected => FieldWrite.ProtectsNew(Type);

    /// <summary>Whether its value is masked until the person shows it: every type but those a person can be shown.</summary>
    public bool Masked => FieldWrite.ProtectsNew(Type);

    /// <summary>The fixed type of a field shared under a standard name: the username Text, the password Secret, the URL URL and the notes Note.</summary>
    /// <param name="name">One of <see cref="Standard"/>.</param>
    /// <returns>Its type.</returns>
    public static FieldType StandardType(string name) => FieldTypes.OfRequest(name, ItemKind.None, stored: null, isProtected: false);

    /// <inheritdoc/>
    public override string ToString() => $"ShareField {{ Name = {Name}, Value = (redacted), Type = {Type} }}";
}

/// <summary>What a share link opens to: a title and the fields chosen, encrypted before it leaves.</summary>
/// <remarks>
/// Sealed as payload version 2, whose fields each say whether they are protected, which keypaste 1.0.1 and 1.0.2 read, and carry
/// their type, which those leave unread. A field without a type, as versions 1 and 2 were sealed before fields had one, is typed by
/// <c>ShareCrypto.Untyped</c> until its link expires; version 1 protected only the password.
/// </remarks>
/// <param name="Title">The entry's title.</param>
/// <param name="Fields">The shared fields, in order.</param>
/// <param name="Created">When the share was made.</param>
public sealed record SharePayload(string Title, IReadOnlyList<ShareField> Fields, DateTimeOffset Created)
{
    /// <inheritdoc/>
    public override string ToString() => $"SharePayload {{ Title = {Title}, Fields = {Fields.Count} (redacted) }}";
}
