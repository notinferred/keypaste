using Keypaste.Core;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One line of the trash: what was deleted, where it came from and when, and the identity that
/// puts it back.
/// </summary>
/// <remarks>
/// <para>
/// <b>It carries no field value</b> but <see cref="Tell"/>, because <see cref="RecycledEntry"/> carries none: a recovery
/// list holds every row for as long as the screen is open, and a password among them would be the
/// widest surface in the app. The one a person opens is a <see cref="RecycledItemViewModel"/>, which
/// reads a hidden value only when it is shown or copied.
/// </para>
/// <para>
/// <see cref="Id"/> is the address. Two entries called <c>TOKEN</c> deleted
/// from two groups land in one bin, so neither the title nor the row's position can say which
/// one a person picked.
/// </para>
/// </remarks>
internal sealed class TrashRow
{
    private readonly string _ownTell;

    private string? _changed;

    private TrashRow(RecycledEntry recycled, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(recycled);

        Id = recycled.Id;
        Title = recycled.Title;
        OriginalGroupPath = recycled.OriginalGroupPath;
        DeletedUtc = recycled.DeletedUtc;
        Kind = EntryKinds.Of(recycled.Kind);
        // A project's variable, or an item in no folder that a project uses, was in its project.
        Project = (recycled.Kind == ItemKind.Project || string.IsNullOrEmpty(OriginalGroupPath)) && ProjectTag.ProjectsOf(recycled.Tags) is [var tagged, ..] ? tagged
            : OriginalGroupPath is { Length: > 0 } path ? EnvConvention.ProjectOf(path)
            : null;
        Age = UseText.AgoInWords(DeletedAt, now);
        _ownTell = DisplayTextSanitizer.Sanitize(recycled.Tell ?? string.Empty).Text;
        SharesName = recycled.Tell is not null;
        ModifiedUtc = recycled.ModifiedUtc;
    }

    /// <summary>The bin's rows in its order, those still alike by folder and time saying when each last changed.</summary>
    /// <param name="recycled">What the bin holds.</param>
    /// <param name="now">The moment ages are counted to.</param>
    /// <returns>The rows.</returns>
    internal static IReadOnlyList<TrashRow> Of(IReadOnlyList<RecycledEntry> recycled, DateTimeOffset now)
    {
        List<TrashRow> rows = [.. recycled.Select(each => new TrashRow(each, now))];

        foreach (var alike in rows.Where(row => row.SharesName).GroupBy(row => row.Look).Select(alike => alike.ToList()))
        {
            var changed = alike.ConvertAll(row => PersonTime.Moment(Utc(row.ModifiedUtc).ToLocalTime()));

            if (changed.Distinct(StringComparer.Ordinal).Count() > 1)
            {
                foreach (var (row, when) in alike.Zip(changed))
                {
                    row._changed = when;
                }
            }
        }

        return rows;
    }

    /// <summary>The identity to restore or delete for good by.</summary>
    internal RecycledEntryId Id { get; }

    /// <summary>The title the vault holds, verbatim. Never drawn; see <see cref="DisplayTitle"/>.</summary>
    internal string Title { get; }

    /// <summary>The group it was deleted from, empty for No folder, or null when that group is gone or the vault records none.</summary>
    internal string? OriginalGroupPath { get; }

    /// <summary>When it was moved to the bin.</summary>
    internal DateTime DeletedUtc { get; }

    internal DateTimeOffset DeletedAt => Utc(DeletedUtc);

    private DateTime ModifiedUtc { get; }

    private bool SharesName { get; }

    private static DateTimeOffset Utc(DateTime moment) => new(DateTime.SpecifyKind(moment, DateTimeKind.Utc));

    internal EntryKind Kind { get; }

    /// <summary>Its kind's icon, as the item list draws it.</summary>
    internal string KindIcon => EntryKinds.Icon(Kind);

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => string.Join(", ", new[] { DisplayTitle, _ownTell, Origin, When, _changed is null ? "" : UseText.ChangedAt(_changed) }.Where(part => part.Length > 0));

    /// <summary>The title as the list draws it, scrubbed of anything that misrepresents it.</summary>
    internal string DisplayTitle => EntryNameSanitizer.Sanitize(Title).Text;

    /// <summary>
    /// What tells it from another deleted item of its name (A11): a username only it has, else its website's host when only it has that, else its
    /// folder and when it went, and when it last changed where those match too; null when no other has its name.
    /// </summary>
    internal string? Tell => !SharesName ? null : _ownTell.Length > 0 ? _ownTell : $"{Origin} · {WhenAndChanged}";

    private string WhenAndChanged => _changed is null ? When : $"{When} · {UseText.ChangedAt(_changed)}";

    private (string Name, string Tell) Look => (SameNames.AsSeen(DisplayTitle), SameNames.AsSeen(Tell ?? string.Empty));

    /// <summary>Whether another deleted item reads the same, name and <see cref="Tell"/> alike.</summary>
    /// <param name="other">The other item's row.</param>
    /// <returns>Whether a person can't tell the two apart.</returns>
    internal bool LooksLike(TrashRow other) => Id != other.Id && Look == other.Look;

    /// <summary>The title as a sentence names this item, with <see cref="Tell"/> when another deleted item has its name.</summary>
    internal string DisplayName => SameNameTells.WithTell(DisplayTitle, Tell);

    /// <summary><see cref="DisplayName"/> in a sentence that says the folder itself, so the rest is told where nothing else is.</summary>
    internal string DisplayNameBesideFolder => SameNameTells.WithTell(DisplayTitle, !SharesName || _ownTell.Length > 0 ? Tell : WhenAndChanged);

    /// <summary>Whether its name is a machine name, drawn in the monospace.</summary>
    internal bool IsMachineName => EntryRow.IsMachineTitle(DisplayTitle);

    private string? Project { get; }

    /// <summary>Whether it was in a project, whose name is drawn in the monospace.</summary>
    internal bool IsFromProject => Project is not null;

    /// <summary>The place it was in: its project's name, its folder's path or No folder.</summary>
    internal string Where => OriginalGroupPath switch
    {
        _ when Project is { } project => EntryNameSanitizer.Sanitize(project).Text,
        null => Strings.DeletedFolder,
        { Length: 0 } => Strings.NoFolder,
        var path => EntryNameSanitizer.SanitizePath(path).Text,
    };

    /// <summary>When it was deleted, on this machine's clock as Settings dates a backup.</summary>
    internal string When =>
        PersonTime.Moment(DeletedAt.ToLocalTime());

    /// <summary>How long ago it was deleted, at the row's end (DESIGN, Relative age).</summary>
    internal string Age { get; }

    /// <summary>What the row says under its name.</summary>
    internal string Summary => $"{Origin} · {When}";

    /// <summary>Where it came from, in a line of its own.</summary>
    internal string Origin => $"from {Where}";
}
