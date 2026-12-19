using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One stage as a segment of the project's stage control.</summary>
/// <param name="Name">The stage's name.</param>
/// <param name="IsProtected">Whether every release of it is asked live.</param>
/// <param name="IsSelected">Whether the table, edits and the run command use it.</param>
/// <param name="Select">Makes it the selected stage.</param>
internal sealed record EnvProfileColumn(string Name, bool IsProtected, bool IsSelected, RelayCommand Select)
{
    /// <summary>The name as the segment draws it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>How many variables another stage holds have no value here, which the segment shows as a count.</summary>
    internal int MissingCount { get; init; }

    /// <summary>Whether its name is being edited in place.</summary>
    internal bool IsRenaming { get; init; }

    /// <summary>Rename stage…, from a double-click on the segment or its menu; none for dev, which keeps its name.</summary>
    internal RelayCommand? Rename { get; init; }

    internal bool CanRename => Rename is not null;

    internal bool HasMissing => MissingCount > 0;

    internal string MissingCountText => MissingCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>What a screen reader hears for the segment, since the count and protection are drawn, not written.</summary>
    internal string Spoken => string.Join(", ", new[]
    {
        DisplayName,
        IsProtected ? "protected" : string.Empty,
        MissingCount switch { 0 => string.Empty, 1 => "1 missing value", var count => Invariant($"{count} missing values") },
    }.Where(part => part.Length > 0));

    /// <summary>What hovering the segment explains.</summary>
    internal string Tip => (IsProtected, HasMissing) switch
    {
        (true, true) => $"{DisplayName} asks before every release, and lacks {Missing} another stage has.",
        (true, false) => $"{DisplayName} asks before every release.",
        (false, true) => $"{DisplayName} lacks {Missing} another stage has.",
        _ => $"Show {DisplayName}'s variables",
    };

    private string Missing => MissingCount == 1 ? "a value" : Invariant($"{MissingCount} values");
}
