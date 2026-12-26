namespace Keypaste.Core.Tests;

/// <summary>Reads as a type a test doesn't name.</summary>
internal static class TypedReads
{
    /// <summary>Reads a field with the release form its type gives by default.</summary>
    internal static bool TryReadTyped(this Approval.ICredentialSource source, EntryName name, string field, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Approval.ReleasedField? value, out Approval.CredentialFailure failure, out string unfilled)
    {
        var custom = !CredentialFields.IsStandard(field) && field is not (CredentialFields.Totp or CredentialFields.Attachment);
        var type = FieldTypes.OfRequest(field, source.Kind(name), custom ? source.StoredType(name, field) : null, custom && source.IsProtected(name, field));
        return source.TryRead(name, field, FieldTypes.Of(type).Release, out value, out failure, out unfilled);
    }
}
