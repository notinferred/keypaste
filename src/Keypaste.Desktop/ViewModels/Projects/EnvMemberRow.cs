using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One entry of an environment. Holds the names of its variables, never a value.</summary>
/// <param name="Entry">The entry.</param>
/// <param name="Environment">The environment it is listed under.</param>
/// <param name="Keys">Its fields a project releases, in ordinal order.</param>
/// <param name="Also">The other environments it serves, as <see cref="EnvProjectViewModel.Elsewhere"/> names them.</param>
/// <param name="Remove">Asks to take it out of <paramref name="Environment"/>.</param>
internal sealed record EnvMemberRow(EntryName Entry, string Environment, IReadOnlyList<string> Keys, IReadOnlyList<string> Also, RelayCommand Remove)
{
    internal string Display => EntryNameSanitizer.Sanitize(Entry.Title).Text;

    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string DisplayPath => EntryName.Shown(Entry);

    internal bool HasKeys => Keys.Count > 0;

    internal string KeysText => Keys.Count == 0
        ? "No variables"
        : string.Join(", ", Keys.Select(key => EntryNameSanitizer.Sanitize(key).Text));

    /// <summary>Whether another of its stage's items is listed above it, so it draws the hairline between them.</summary>
    internal bool FollowsAnother { get; init; }

    internal bool HasAlso => Also.Count > 0;

    internal string AlsoText => HasAlso ? "also " + string.Join(", ", Also) : string.Empty;

    internal string RemoveName => $"Remove {Display} from {EntryNameSanitizer.Sanitize(Environment).Text}";
}
