using System.Diagnostics.CodeAnalysis;
using Keypaste.Core;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// What an id names: a project's key, <c>kp://project/environment/KEY</c>, or a field of an item, its handle or path, <c>#</c> and the
/// field, <c>password</c> when it names none.
/// </summary>
/// <param name="Id">The id as the agent gave it.</param>
/// <param name="Key">The project's key, or null when the id names an item's field.</param>
/// <param name="Item">The item's handle or path, or empty when the id names a project's key.</param>
/// <param name="Field">The field, or the key's name.</param>
internal sealed record KeyAddress(string Id, EnvReference? Key, string Item, string Field)
{
    internal const string AttachmentPrefix = CredentialFields.Attachment + "/";

    private const string _password = "password";

    /// <summary>The attachment's name when the id names one, or null.</summary>
    internal string? Attachment => Key is null && Field.StartsWith(AttachmentPrefix, StringComparison.Ordinal) ? Field[AttachmentPrefix.Length..] : null;

    /// <summary>The field as a request names it, which for an attachment is not its name.</summary>
    internal string RequestedField => Attachment is null ? Field : CredentialFields.Attachment;

    /// <summary>The id of one field of an item.</summary>
    internal static string Of(EntryName item, string field) => $"{EntryHandle.For(item)}#{field}";

    internal static bool TryRead(string id, [NotNullWhen(true)] out KeyAddress? address, out string rule)
    {
        address = null;
        rule = string.Empty;

        if (id.StartsWith(KpReferences.Scheme, StringComparison.Ordinal))
        {
            if (!KpReferences.TryParse(id, out var reference, out rule))
            {
                rule = $"holds an id keypaste can't read: {rule}";
                return false;
            }

            address = reference switch
            {
                EnvReference key => new KeyAddress(id, key, string.Empty, key.Key),
                EntryReference named => new KeyAddress(id, null, BridgeVaults.PathOf(named.Entry), named.Field),
                _ => null,
            };
            rule = "names a project's key with its environment: kp://project/environment/KEY";
            return address is not null;
        }

        var mark = id.LastIndexOf('#');
        var item = mark < 0 ? id : id[..mark];
        var field = mark < 0 ? _password : id[(mark + 1)..];

        if (item.Length == 0 || field.Length == 0)
        {
            rule = "takes ids from find, such as kp://project/environment/KEY or k2_…#password";
            return false;
        }

        address = new KeyAddress(id, null, item, field);
        return true;
    }
}
