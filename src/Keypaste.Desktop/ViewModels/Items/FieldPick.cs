using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One field of another item the <c>@</c> picker offers: the item, the field, its type, and how a link to it reads.</summary>
/// <param name="Item">The item, with its UUID, which the reference names.</param>
/// <param name="Field">The field as a reference names it: <c>username</c>, <c>password</c>, <c>url</c> or a custom field's name.</param>
/// <param name="Shown">"Item › Field", as the row shows the link.</param>
/// <param name="Type">The field's type.</param>
internal sealed record FieldPick(EntryName Item, string Field, string Shown, FieldType Type)
{
    internal string Icon => FieldTypeWords.Icon(Type);

    internal string TypeName => FieldTypeWords.Name(Type);

    private const int _mostPicks = 8;

    /// <summary>
    /// The first fields whose item title or field name holds <paramref name="query"/>, by item: each item's username, password and website,
    /// then its custom fields; never a value.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="query">What was searched; empty for the first items' fields.</param>
    /// <param name="linking">The UUID of the item the link is made on, whose own fields aren't offered.</param>
    internal static IReadOnlyList<FieldPick> Find(Vault vault, string query, string? linking)
    {
        List<FieldPick> picks = [];

        foreach (var entry in vault.ReadEntries().Where(entry => entry.Uuid is not null && entry.Uuid != linking).OrderBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = EntryName.Of(entry) with { Uuid = entry.Uuid };
            var title = EntryNameSanitizer.Sanitize(entry.Title).Text;
            var titleMatches = title.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            IEnumerable<(string Field, string Label, FieldType Type)> fields =
            [
                .. entry.Username.Length > 0 ? [("username", Strings.Username, FieldType.Text)] : Array.Empty<(string, string, FieldType)>(),
                .. entry.Password.Length > 0 ? [("password", Strings.Password, FieldType.Secret)] : Array.Empty<(string, string, FieldType)>(),
                .. entry.Url.Length > 0 ? [("url", Strings.URL, FieldType.Url)] : Array.Empty<(string, string, FieldType)>(),
                .. (vault.Fields(item) ?? []).Where(field => !field.IsReadOnly && CredentialFields.IsAgentCustom(field.Name)).Select(field => (field.Name, EntryNameSanitizer.Sanitize(field.Name).Text, FieldDisplay.ShownAs(field, entry.Kind))),
            ];

            foreach (var (field, label, type) in fields.Where(field => titleMatches || field.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            {
                picks.Add(new FieldPick(item, field, $"{EntryName.Shown(item)} › {label}", type));

                if (picks.Count == _mostPicks)
                {
                    return picks;
                }
            }
        }

        return picks;
    }
}
