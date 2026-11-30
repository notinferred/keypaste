using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>What dl.keypaste.com's <c>latest.json</c> says: the newest release advertised to the desktop app, and a line on what changed.</summary>
/// <param name="Version">The release's version.</param>
/// <param name="Notes">One line on what's new, made safe to draw, or null when the feed has none.</param>
/// <remarks>
/// The feed names a version and nothing else that is acted on: where the package and its checksum live follows from the
/// version, so a feed cannot send the app to another host or file.
/// </remarks>
public sealed record UpdateFeed(SemanticVersion Version, string? Notes)
{
    /// <summary>The largest feed read.</summary>
    public const int MaximumBytes = 4096;

    /// <summary>The longest line on what's new that is drawn.</summary>
    public const int MaximumNotesLength = 200;

    /// <summary>The one schema this version reads.</summary>
    private const int _schema = 1;

    /// <summary>Whether this release is offered to a copy running <paramref name="running"/>.</summary>
    /// <param name="running">The running copy's version.</param>
    /// <returns>True only for a later version, and never for a prerelease while <paramref name="running"/> is a release.</returns>
    public bool IsOfferedTo(SemanticVersion running) =>
        Version > running && (Version.Prerelease is null || running.Prerelease is not null);

    /// <summary>Reads a feed: <c>{"schema": 1, "version": "1.0.1", "notes": "…"}</c>, notes optional.</summary>
    /// <param name="json">The feed's bytes.</param>
    /// <param name="feed">The feed, when this returns true.</param>
    /// <returns>False for anything else: too large, not that object, a key twice, a version that is not strict semver.</returns>
    public static bool TryRead(byte[] json, [NotNullWhen(true)] out UpdateFeed? feed)
    {
        ArgumentNullException.ThrowIfNull(json);
        feed = null;

        if (json.Length is 0 or > MaximumBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            int? schema = null;
            string? version = null;
            string? notes = null;
            HashSet<string> seen = new(StringComparer.Ordinal);

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    return false;
                }

                switch (property.Name)
                {
                    case "schema" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var number):
                        schema = number;
                        break;
                    case "version" when property.Value.ValueKind == JsonValueKind.String:
                        version = property.Value.GetString();
                        break;
                    case "notes" when property.Value.ValueKind == JsonValueKind.String:
                        notes = property.Value.GetString();
                        break;
                    case "schema" or "version" or "notes":
                        return false;
                }
            }

            if (schema != _schema || !SemanticVersion.TryParse(version, out var parsed))
            {
                return false;
            }

            var line = notes is null ? null : DisplayTextSanitizer.Sanitize(notes, MaximumNotesLength).Text.ReplaceLineEndings(" ").Trim();
            feed = new UpdateFeed(parsed, string.IsNullOrWhiteSpace(line) ? null : line);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
