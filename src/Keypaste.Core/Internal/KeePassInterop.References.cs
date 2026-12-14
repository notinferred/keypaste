extern alias KeePass;

using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    private const string _referenceRefused = "is a reference keypaste doesn't follow; only a reference to an item by its UUID, or a kp:/// reference to an item, is followed";

    /// <summary>
    /// Follows a field whose whole value is a reference, through every reference its source holds, to the first field that holds a value,
    /// within <see cref="FieldReferences.MaximumDepth"/> steps; null when the entry has no such field or the field holds no reference.
    /// </summary>
    /// <param name="name">The item holding the field.</param>
    /// <param name="field">The field as a request names it: <c>title</c>, <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
    /// <returns>Where it led, or why nowhere: a missing item or field, a loop, a chain too long or a reference keypaste does not follow.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal FollowedReference? FollowReference(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } start || ValueOf(start.Entry, field) is not { } value || !FieldReferences.IsReference(value))
        {
            return null;
        }

        HashSet<string> visited = new(StringComparer.Ordinal) { Visit(start.Entry, field) };

        for (var depth = 0; depth < FieldReferences.MaximumDepth; depth++)
        {
            if (!FieldReferences.TryTarget(value, out var target))
            {
                return FollowedReference.Refused(_referenceRefused);
            }

            (PwGroup Group, PwEntry Entry)? found;

            if (target.Item is { } item)
            {
                found = LiveHolders(item) is [var one] ? one : null;
            }
            else if (ReservedGroups.IsReserved(target.Name!.GroupPath))
            {
                found = null;
            }
            else
            {
                List<(PwGroup Group, PwEntry Entry)> named = Matches(target.Name);

                if (named.Count > 1)
                {
                    return FollowedReference.Refused("is a reference to a name more than one item has");
                }

                found = named.Count == 1 ? named[0] : null;
            }

            if (found is not { } source)
            {
                return FollowedReference.Refused("is a reference to an item the vault no longer has");
            }

            if (ValueOf(source.Entry, target.Field) is not { } held)
            {
                return FollowedReference.Refused("is a reference to a field its item doesn't have");
            }

            if (!visited.Add(Visit(source.Entry, target.Field)))
            {
                return FollowedReference.Refused("is a reference that leads back to itself");
            }

            if (!FieldReferences.IsReference(held))
            {
                var groupPath = PathOf(source.Group)!;
                var read = Read(source.Entry, groupPath);
                var type = target.Field switch
                {
                    "title" => FieldType.Text,
                    _ when CredentialFields.IsStandard(target.Field) => FieldTypes.OfRequest(target.Field, read.Kind, null, isProtected: false),
                    _ => FieldsOf(source.Entry).FirstOrDefault(custom => string.Equals(custom.Name, target.Field, StringComparison.Ordinal)) is { } custom
                        ? FieldTypes.OfRequest(target.Field, read.Kind, custom.Type, custom.IsProtected)
                        : FieldType.Secret,
                };

                return FollowedReference.To(
                    new EntryName(groupPath, read.Title) { Uuid = read.Uuid },
                    target.Field,
                    held,
                    type,
                    PlaceholderFieldsOf(source.Entry, groupPath));
            }

            value = held;
        }

        return FollowedReference.Refused($"is a reference that passes through more than {FieldReferences.MaximumDepth} references");
    }

    /// <summary>A field's value as a request names it; empty for a standard field the entry does not hold, null for a custom field it does not hold.</summary>
    private static string? ValueOf(PwEntry entry, string field)
    {
        var stored = field switch
        {
            "title" => PwDefs.TitleField,
            "username" => PwDefs.UserNameField,
            "password" => PwDefs.PasswordField,
            "url" => PwDefs.UrlField,
            "notes" => PwDefs.NotesField,
            _ when PwDefs.IsStandardField(field) => null,
            _ => field,
        };

        return stored is null ? null
            : entry.Strings.Get(stored) is { } value ? Uncached(value)
            : PwDefs.IsStandardField(stored) ? string.Empty
            : null;
    }

    private static string Visit(PwEntry entry, string field) => entry.Uuid.ToHexString() + "\n" + field;
}
