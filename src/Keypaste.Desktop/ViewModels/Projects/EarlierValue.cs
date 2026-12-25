using Keypaste.Core;
using Keypaste.Core.Projects;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A value a cell held before.</summary>
/// <param name="Value">The value.</param>
/// <param name="Until">When the next one replaced it.</param>
internal sealed record EarlierValue(string Value, DateTime Until)
{
    // As many as fit the list without scrolling far; the item's own history has the rest.
    private const int _most = 10;

    /// <summary>Reads a field's earlier values from its item's history, newest first, each once and never the one it holds now.</summary>
    internal static IReadOnlyList<EarlierValue> Read(Vault vault, ProjectLogin place, string? now)
    {
        List<EarlierValue> found = [];

        foreach (var revision in vault.ReadHistory(place.Item) ?? [])
        {
            var value = place.Field switch
            {
                "username" => revision.Fields.Username,
                "password" => revision.Fields.Password,
                "url" => revision.Fields.Url,
                "notes" => revision.Fields.Notes,
                _ => vault.ReadRevisionField(place.Item, revision.Index, place.Field),
            };

            if (value is { Length: > 0 } && !FieldReferences.IsReference(value) && value != now && !found.Exists(earlier => earlier.Value == value))
            {
                found.Add(new EarlierValue(value, revision.ModifiedUtc));
            }

            if (found.Count == _most)
            {
                break;
            }
        }

        return found;
    }

    /// <inheritdoc/>
    public override string ToString() => "an earlier value";
}
