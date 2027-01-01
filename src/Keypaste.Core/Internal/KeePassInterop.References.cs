extern alias KeePass;

using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    private const string _referenceRefused = "is a reference keypaste doesn't follow; only one that holds its item's ID is followed, so link it again or type its value in keypaste";

    /// <summary>
    /// Follows a field whose whole value is a reference, through every reference its source holds, to the first field that holds a value,
    /// within <see cref="FieldReferences.MaximumDepth"/> steps; null when the entry has no such field or the field holds no reference.
    /// </summary>
    /// <param name="name">The item holding the field.</param>
    /// <param name="field">The field as a request names it: <c>title</c>, <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
    /// <returns>Where it led, or why nowhere: a missing item or field, a loop, a chain too long or a reference keypaste does not follow.</returns>
    /// <param name="gives">Whether its value is then given; where it leads and the type that decides it need none of its source's other fields.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal FollowedReference? FollowReference(EntryName name, string field, bool gives = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } start && ValueOf(start.Entry, field) is { } value && FieldReferences.IsReference(value)
            ? Follow(start.Entry, field, value, gives: gives)
            : null;
    }

    /// <summary>Each of an entry's fields whose whole value is a reference, by the name a placeholder gives it (<c>Password</c>, a custom field's own), followed.</summary>
    private Dictionary<string, FollowedReference> FollowedOf(PwEntry entry, string? draftField = null)
    {
        Dictionary<string, FollowedReference> followed = new(StringComparer.Ordinal);
        var draft = draftField is not null && Requested(draftField) is { } edited ? Visit(entry, edited) : null;

        foreach (var held in entry.Strings)
        {
            if (held.Value.Length > 0 && Uncached(held.Value) is var value && FieldReferences.IsReference(value) && Requested(held.Key) is { } field)
            {
                followed[held.Key] = Follow(entry, field, value, draft);
            }
        }

        return followed;
    }

    /// <summary>A field's name as a request names it: a standard field in lower case, a custom field as it is; null for a standard name in another case.</summary>
    private static string? Requested(string key) => key switch
    {
        PwDefs.TitleField => "title",
        PwDefs.UserNameField => "username",
        PwDefs.PasswordField => "password",
        PwDefs.UrlField => "url",
        PwDefs.NotesField => "notes",
        _ when FieldNameRules.IsStandard(key) => null,
        _ => key,
    };

    private FollowedReference Follow(PwEntry start, string field, string value, string? draft = null, bool gives = true)
    {
        HashSet<string> visited = new(StringComparer.Ordinal) { Visit(start, field) };
        // References are followed before placeholders are filled, so both traversals must know about the draft.
        if (draft is not null)
        {
            visited.Add(draft);
        }

        List<ReferenceStep> steps = [];

        for (var depth = 0; depth < FieldReferences.MaximumDepth; depth++)
        {
            if (!FieldReferences.TryTarget(value, out var target))
            {
                return FollowedReference.Refused(ReferenceProblem.NotFollowed, _referenceRefused, steps);
            }

            if (LiveHolders(target.Item) is not [var source])
            {
                return FollowedReference.Refused(ReferenceProblem.ItemGone, "is a reference to an item the vault no longer has", steps, target);
            }

            if (ValueOf(source.Entry, target.Field) is not { } held)
            {
                return FollowedReference.Refused(ReferenceProblem.FieldGone, "is a reference to a field its item doesn't have", steps, target, NameOf(source));
            }

            steps.Add(new ReferenceStep(source.Entry.Uuid.ToHexString(), target.Field));

            if (!visited.Add(Visit(source.Entry, target.Field)))
            {
                return FollowedReference.Refused(ReferenceProblem.Loop, "is a reference that leads back to itself", steps);
            }

            if (!FieldReferences.IsReference(held))
            {
                var groupPath = PathOf(source.Group)!;
                var type = target.Field switch
                {
                    "title" => FieldType.Text,
                    _ when CredentialFields.IsStandard(target.Field) => FieldTypes.OfRequest(target.Field, KindOf(source.Entry), null, isProtected: false),
                    _ => TypesOf(source.Entry, groupPath, [.. ShownFieldsOf(source.Entry, source.Entry, ProjectValuesOf(source.Entry)).Where(shown => shown.Name == target.Field)]).TryGetValue(target.Field, out var custom) ? custom : FieldType.Secret,
                };

                return FollowedReference.To(
                    NameOf(source),
                    target.Field,
                    held,
                    type,
                    gives ? PlaceholderFieldsOf(source.Entry, groupPath, follow: false).ReadNow() : null,
                    steps);
            }

            value = held;
        }

        return FollowedReference.Refused(ReferenceProblem.TooLong, $"is a reference that passes through more than {FieldReferences.MaximumDepth} references", steps);
    }

    private EntryName NameOf((PwGroup Group, PwEntry Entry) found) =>
        new(PathOf(found.Group)!, ReadField(found.Entry, PwDefs.TitleField)) { Uuid = found.Entry.Uuid.ToHexString() };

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
