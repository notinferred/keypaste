extern alias KeePass;

using System.Globalization;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // Kept between searches so a keystroke doesn't judge every field again. It holds names and the vault's own strings, never a copy of what one says.
    private readonly Dictionary<PwEntry, ShownParts> _shownParts = [];
    private long _shownPartsAt = -1;

    /// <summary>What an entry's page shows unmasked: the names of its fields and attachments, and the strings judged to be shown.</summary>
    private sealed record ShownParts(IReadOnlyList<SearchName> Names, IReadOnlyList<ShownValue> Values);

    /// <summary>One string judged to be shown, itself rather than by name, so a value put in its place since is never read for it.</summary>
    private readonly record struct ShownValue(EntryField Field, ProtectedString Value);

    /// <summary>
    /// What an entry's page shows unmasked besides its title, folder, username, website and tags, which the app's search reads: the names of its fields
    /// and attachments, and the values <see cref="FieldDisplay.ShowsValue"/> says are shown. A value that starts hidden is never read, whatever is searched for.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="changes">How many changes the vault has seen, since any of them can change what is shown.</param>
    /// <param name="marks">The marked keys looked up so far in the search, as <see cref="ProjectValuesOf"/> takes them.</param>
    private List<SearchName> ShownNamesOf(PwEntry entry, long changes, Dictionary<string, IReadOnlySet<string>> marks)
    {
        if (_shownPartsAt != changes)
        {
            _shownParts.Clear();
            _shownPartsAt = changes;
        }

        if (!_shownParts.TryGetValue(entry, out var parts))
        {
            _shownParts[entry] = parts = ShownPartsOf(entry, marks);
        }

        List<SearchName> names = [.. parts.Names];

        foreach (var (field, held) in parts.Values)
        {
            var value = held.IsProtected ? Uncached(held) : held.ReadString();

            if (field.Name == PwDefs.NotesField)
            {
                names.Add(new(SearchField.Notes, value));
                continue;
            }

            foreach (var text in Drawn(field, value))
            {
                names.Add(new(SearchField.FieldValue, text) { Label = field.Name });
            }
        }

        return names;
    }

    private ShownParts ShownPartsOf(PwEntry entry, Dictionary<string, IReadOnlySet<string>> marks)
    {
        var kind = KindOf(entry);

        // The page draws a one-time code's and a passkey's stored parts as one row under a name of its own.
        List<EntryField> fields = [.. ShownFieldsOf(entry, entry, ProjectValuesOf(entry, marks)).Where(field => !CredentialFields.IsSourceField(field.Name) && !field.Name.StartsWith(CredentialFields.PasskeyPrefix, StringComparison.Ordinal))];

        return new(
            [
                .. fields.Select(field => new SearchName(SearchField.FieldName, field.Name)),
                .. FilesInShownOrder(entry).Select(attachment => new SearchName(SearchField.Attachment, attachment.Key)),
            ],
            [
                .. (NotesOf(entry) is { } notes ? fields.Append(notes) : fields)
                    .Where(field => FieldDisplay.ShowsValue(field, kind))
                    .Select(field => new ShownValue(field, entry.Strings.Get(field.Name)!)),
            ]);
    }

    /// <summary>An entry's own notes as a field, for the rule that says whether they start hidden; null when it has none.</summary>
    private static EntryField? NotesOf(PwEntry entry) =>
        entry.Strings.Get(PwDefs.NotesField) is { IsEmpty: false } ? NotesFieldOf(entry) : null;

    /// <summary>A shown value as the page draws it: a date also as it is stored, a checkbox as its word.</summary>
    private static IEnumerable<string> Drawn(EntryField field, string value) => field.Type switch
    {
        FieldType.Date when FieldTypes.TryReadDate(value, out var date) => [value, date.ToString(FieldTypes.ShownDateFormat, CultureInfo.CurrentCulture)],
        FieldType.Checkbox => [FieldTypes.IsChecked(value) ? FieldTypes.CheckedWord : FieldTypes.UncheckedWord],
        _ => [value],
    };
}
