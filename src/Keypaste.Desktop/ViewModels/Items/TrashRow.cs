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
    internal TrashRow(RecycledEntry recycled, DateTimeOffset now)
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
        OwnTell = recycled.Tell is { Length: > 0 } tell ? DisplayTextSanitizer.Sanitize(tell, DisplayTextSanitizer.MaximumLength).Text : string.Empty;
        Tell = recycled.Tell is null ? null : OwnTell.Length > 0 ? OwnTell : Summary;
    }

    /// <summary>The identity to restore or delete for good by.</summary>
    internal RecycledEntryId Id { get; }

    /// <summary>The title the vault holds, verbatim. Never drawn; see <see cref="DisplayTitle"/>.</summary>
    internal string Title { get; }

    /// <summary>The group it was deleted from, empty for No folder, or null when that group is gone or the vault records none.</summary>
    internal string? OriginalGroupPath { get; }

    /// <summary>When it was moved to the bin.</summary>
    internal DateTime DeletedUtc { get; }

    internal DateTimeOffset DeletedAt => new(DateTime.SpecifyKind(DeletedUtc, DateTimeKind.Utc));

    internal EntryKind Kind { get; }

    /// <summary>Its kind's icon, as the item list draws it.</summary>
    internal string KindIcon => EntryKinds.Icon(Kind);

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => OwnTell.Length > 0 ? $"{DisplayTitle}, {OwnTell}, {Origin}, {When}" : $"{DisplayTitle}, {Origin}, {When}";

    /// <summary>The title as the list draws it, scrubbed of anything that misrepresents it.</summary>
    internal string DisplayTitle => EntryNameSanitizer.Sanitize(Title).Text;

    /// <summary>
    /// What tells it from another deleted item of its name (A11): a username only it has, else a website only it has, else its folder and when it
    /// went; null when no other has its name.
    /// </summary>
    internal string? Tell { get; }

    private string OwnTell { get; }

    /// <summary>The title as a sentence names this item, with <see cref="Tell"/> when another deleted item has its name.</summary>
    internal string DisplayName => SameNameTells.WithTell(DisplayTitle, Tell);

    /// <summary><see cref="DisplayName"/> in a sentence that says the folder itself, so only when it went is told where nothing else is.</summary>
    internal string DisplayNameBesideFolder => SameNameTells.WithTell(DisplayTitle, Tell is null || OwnTell.Length > 0 ? Tell : When);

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
