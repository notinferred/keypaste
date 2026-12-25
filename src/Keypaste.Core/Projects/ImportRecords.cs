using System.Globalization;
using System.Text.Json;

namespace Keypaste.Core.Projects;

/// <summary>The import records an earlier keypaste kept in <see cref="ReservedGroups.Imports"/> so a conversion could be undone, which now only expire.</summary>
/// <remarks>
/// A record holds an original <c>.env</c>'s bytes, values included, so none outlives <see cref="Lifetime"/>: it is deleted from
/// memory at unlock and from the file at the next save. Nothing writes, shows or reads one back. One dated after now is
/// expired too, so a clock set back cannot keep it, and so is one whose date cannot be read.
/// </remarks>
internal static class ImportRecords
{
    /// <summary>How long after its conversion a record is kept.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>Deletes every record that is expired at <paramref name="now"/>; the caller saves or is saving.</summary>
    /// <param name="records">Every record's id and what it says.</param>
    /// <param name="now">What <see cref="Lifetime"/> is judged against.</param>
    /// <param name="forget">Deletes one record for good.</param>
    internal static void ForgetExpired(IReadOnlyList<(string Id, string? Json)> records, DateTimeOffset now, Func<string, bool> forget)
    {
        foreach (var (id, json) in records)
        {
            if (ConvertedAt(json) is not { } at || at > now || at + Lifetime <= now)
            {
                _ = forget(id);
            }
        }
    }

    private static DateTimeOffset? ConvertedAt(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);

            return document.RootElement is { ValueKind: JsonValueKind.Object } root
                && root.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)
                ? when
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
