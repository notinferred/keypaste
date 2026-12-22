using Keypaste.Core;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One line of the trash: what was deleted, where it came from and when, and the identity that
/// puts it back.
/// </summary>
/// <remarks>
/// <para>
/// <b>It carries no field value</b>, because <see cref="RecycledEntry"/> carries none: a recovery
/// list holds every row for as long as the screen is open, and a password among them would be the
/// widest surface in the app. What the person is choosing between here is names, and a restored
/// entry is read back through the entry list like any other.
/// </para>
/// <para>
/// <see cref="Id"/> is the address. Two entries called <c>TOKEN</c> deleted
/// from two groups land in one bin, so neither the title nor the row's position can say which
/// one a person picked.
/// </para>
/// </remarks>
internal sealed class TrashRow
{
    internal TrashRow(RecycledEntry recycled)
    {
        ArgumentNullException.ThrowIfNull(recycled);

        Id = recycled.Id;
        Title = recycled.Title;
        OriginalGroupPath = recycled.OriginalGroupPath;
        DeletedUtc = recycled.DeletedUtc;
    }

    /// <summary>The identity to restore or delete for good by.</summary>
    internal RecycledEntryId Id { get; }

    /// <summary>The title the vault holds, verbatim. Never drawn; see <see cref="DisplayTitle"/>.</summary>
    internal string Title { get; }

    /// <summary>The group it was deleted from, or null when the vault does not record one.</summary>
    internal string? OriginalGroupPath { get; }

    /// <summary>When it was moved to the bin.</summary>
    internal DateTime DeletedUtc { get; }

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => $"{DisplayTitle}, {Origin}, {When}";

    /// <summary>The title as the list draws it, scrubbed of anything that misrepresents it.</summary>
    internal string DisplayTitle => EntryNameSanitizer.Sanitize(Title).Text;

    /// <summary>The item's UUID as a <see cref="Guid"/>, which picks its monogram's hue, the same as it had before it was deleted.</summary>
    internal Guid Hue => Guid.TryParseExact(Id.ToString(), "N", out var id) ? id : Guid.Empty;

    /// <summary>Whether the group this came from is still in the vault.</summary>
    /// <remarks>
    /// An empty path means No folder. A null path means the bin has no live group to name,
    /// so the item returns to No folder and the row says where it will reappear.
    /// </remarks>
    internal bool CameFromALiveGroup => OriginalGroupPath is not null;

    /// <summary>Where it came from, as the list draws it.</summary>
    internal string Where => OriginalGroupPath switch
    {
        null => "a group that is gone",
        { Length: 0 } => Strings.NoFolder,
        var path => EntryNameSanitizer.SanitizePath(path).Text,
    };

    /// <summary>When it was deleted, on this machine's clock as Settings dates a backup.</summary>
    internal string When =>
        PersonTime.Moment(new DateTimeOffset(DateTime.SpecifyKind(DeletedUtc, DateTimeKind.Utc)).ToLocalTime());

    /// <summary>How long ago it was deleted, at the row's end (DESIGN, Relative age).</summary>
    internal string Age => UseText.Ago(new DateTimeOffset(DateTime.SpecifyKind(DeletedUtc, DateTimeKind.Utc)), DateTimeOffset.UtcNow);

    /// <summary>What the row says under its name.</summary>
    internal string Summary => $"{Origin} · {When}";

    /// <summary>Where it came from and where it returns if its folder is gone.</summary>
    internal string Origin => CameFromALiveGroup ? $"from {Where}" : $"from {Where}, {UseText.ComesBackWithoutFolder}";
}
