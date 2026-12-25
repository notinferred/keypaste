using System.Text.RegularExpressions;

namespace Keypaste.Core.Agents;

/// <summary>What a request names within an item: one of its fields, or one of its attachments, which are never the same thing whatever their names.</summary>
/// <param name="Name">The field's or the attachment's own name, exactly.</param>
/// <param name="IsAttachment">Whether it is an attachment.</param>
public sealed partial record RequestSubject(string Name, bool IsAttachment)
{
    /// <summary>One attachment.</summary>
    /// <param name="name">The attachment's name.</param>
    /// <returns>The subject.</returns>
    public static RequestSubject OfAttachment(string name) => new(name, IsAttachment: true);

    /// <summary>One field, or a request's word such as <c>totp</c>; a bare name is never an attachment's.</summary>
    /// <param name="name">The field's name.</param>
    /// <returns>The subject.</returns>
    public static RequestSubject OfField(string name) => new(name, IsAttachment: false);

    /// <inheritdoc cref="OfField"/>
    public static implicit operator RequestSubject(string name) => OfField(name);

    /// <summary>The subject as one text, a different one for each: <c>attachment:</c> and the attachment's name, or the field's name.</summary>
    /// <remarks>A field whose own name starts <c>attachment:</c> has a control character put before it, which no field a request may name holds.</remarks>
    public string Key => IsAttachment ? _attachmentPrefix + Name : LooksLikeAttachment ? _fieldMark + Name : Name;

    /// <summary>Reads a <see cref="Key"/> back.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The subject it was written for.</returns>
    public static RequestSubject Parse(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return key.StartsWith(_attachmentPrefix, StringComparison.Ordinal) ? OfAttachment(key[_attachmentPrefix.Length..])
            : key.StartsWith(_fieldMark, StringComparison.Ordinal) ? OfField(key[_fieldMark.Length..])
            : OfField(key);
    }

    /// <summary>Whether it is a custom field or an attachment, and not a request's own word.</summary>
    internal bool IsCustom => IsAttachment || !CredentialFields.IsRequestWord(Name);

    /// <summary>Whether this is a field whose name is spelled as an attachment's <see cref="Key"/>.</summary>
    internal bool LooksLikeAttachment => !IsAttachment && Name.StartsWith(_attachmentPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Whether an Always block kept for <paramref name="blocked"/> holds for this: the same subject, or a field spelled as a blocked attachment's
    /// <see cref="Key"/>, since an earlier keypaste kept one block for both and nothing says which the person meant.
    /// </summary>
    /// <param name="blocked">What the block names.</param>
    /// <returns>Whether it holds.</returns>
    internal bool IsUnderBlockOf(RequestSubject blocked) => this == blocked || (LooksLikeAttachment && blocked == Parse(Name));

    /// <summary>What a person reads: <c>attachment</c> and the attachment's name, or the field's name, scrubbed for display, saying <c>field</c> before a field's name that reads as an attachment.</summary>
    public string Shown
    {
        get
        {
            var name = EntryNameSanitizer.Sanitize(Name).Text;
            return IsAttachment ? $"{CredentialFields.Attachment} {name}" : ReadsAsAttachment().IsMatch(name) ? $"field {name}" : name;
        }
    }

    private const string _attachmentPrefix = CredentialFields.Attachment + ":";
    private const string _fieldMark = "\0";

    // A name that already starts with "field" is marked too, so no two names are shown alike.
    [GeneratedRegex(@"^(field\s)*attachment[\s:]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadsAsAttachment();
}
