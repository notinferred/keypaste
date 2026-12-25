using Keypaste.Core;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.Presentation;

/// <summary>An item's version as History's row says it: when it was made and what was changed to make it, by field name, never by value and never by whom.</summary>
/// <param name="When">"1 hour ago" today, "Yesterday, 16:20", then the day.</param>
/// <param name="What">"Changed DATABASE_URL", "Added SENTRY_DSN · Removed Notes" or "Created".</param>
/// <param name="MachineNames">The names in <paramref name="What"/> to set in the monospace, as <see cref="Controls.MachineRuns.WordsProperty"/> takes them.</param>
internal sealed record VersionWords(string When, string What, string MachineNames)
{
    internal static VersionWords Of(ItemVersion version, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(version);

        version = version with { Changes = WithOnePasskey(version.Changes) };
        var names = version.Changes.Select(Name).Concat(version.Changes.Select(change => change.From is { } from ? Name(from) : null)).OfType<string>();
        return new(Moment(version.ModifiedUtc, now), Said(version), string.Join('|', names.Where(EntryRow.IsMachineTitle).Distinct(StringComparer.Ordinal)));
    }

    private static string Said(ItemVersion version)
    {
        if (version.IsCreation)
        {
            return Strings.Created;
        }

        if (version.IsFromMerge)
        {
            return Strings.KeptByAMerge;
        }

        List<string> parts = [.. new[] { FieldChangeKind.Changed, FieldChangeKind.Added, FieldChangeKind.Renamed, FieldChangeKind.Removed }.Select(kind => Said(version, kind)).OfType<string>()];
        return parts.Count > 0 ? string.Join(UseText.DetailSeparator, parts) : version.IsOldest ? Strings.OldestVersionKept : version.OtherDetailsChanged ? Strings.ChangedOtherDetails : Strings.NoFieldChanged;
    }

    private static string? Said(ItemVersion version, FieldChangeKind kind)
    {
        List<string> names = [.. version.Changes.Where(change => change.Kind == kind).Select(change => change.From is { } from ? UseText.NameToName(Name(from), Name(change)) : Name(change))];

        if (kind == FieldChangeKind.Changed && version.TagsChanged)
        {
            names.Add(Strings.Tags);
        }

        return names.Count == 0 ? null : UseText.FieldsChanged(kind, string.Join(", ", names));
    }

    // KeePassXC keeps a passkey as several fields, which the item's page draws as one row: they change as one thing, said where the first of them stands.
    private static List<FieldChange> WithOnePasskey(IReadOnlyList<FieldChange> changes)
    {
        List<FieldChange> parts = [.. changes.Where(IsPasskeyPart)];

        if (parts.Count == 0)
        {
            return [.. changes];
        }

        var kind = parts.TrueForAll(part => part.Kind == parts[0].Kind) && parts[0].Kind != FieldChangeKind.Renamed ? parts[0].Kind : FieldChangeKind.Changed;
        return [.. changes.Where(change => !IsPasskeyPart(change) || ReferenceEquals(change, parts[0])).Select(change => IsPasskeyPart(change) ? new FieldChange(kind, change.Name) : change)];

        static bool IsPasskeyPart(FieldChange change) =>
            !change.IsAttachment && CredentialFields.IsPasskey(change.Name) && (change.From is null || CredentialFields.IsPasskey(change.From));
    }

    private static string Name(FieldChange change) => change.IsAttachment ? Sanitized(change.Name) : Name(change.Name);

    // KeePass's name for a standard field, as the app's rows name it.
    private static string Name(string field) => field switch
    {
        "Title" => Strings.Title,
        "UserName" => Strings.Username,
        "Password" => Strings.Password,
        "URL" => Strings.Website,
        "Notes" => Strings.Notes,
        _ when CredentialFields.IsPasskey(field) => Strings.FieldTypePasskey,
        _ => Sanitized(field),
    };

    private static string Sanitized(string name) => EntryNameSanitizer.Sanitize(name, CredentialFields.MaximumFieldLength).Text;

    private static string Moment(DateTime utc, DateTimeOffset now)
    {
        var at = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToLocalTime();
        var today = now.ToLocalTime();

        return (today.Date - at.Date).Days switch
        {
            <= 0 => UseText.AgoAtStart(at, today),
            1 => PersonTime.DayAndClock(at, today),
            _ when at.Year == today.Year => PersonTime.DayMonth(at.Date),
            _ => PersonTime.DayMonthYear(at),
        };
    }
}
