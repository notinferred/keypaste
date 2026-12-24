using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One stage as a row of the project's list.</summary>
/// <param name="Name">The stage's name.</param>
/// <param name="IsProtected">Whether every release of it is asked live.</param>
/// <param name="IsSelected">Whether the table, edits and the run command use it.</param>
/// <param name="Select">Makes it the selected stage.</param>
internal sealed record EnvProfileColumn(string Name, bool IsProtected, bool IsSelected, RelayCommand Select)
{
    /// <summary>The name as the row draws it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>The row's icon: a lock for a protected stage, braces for any other.</summary>
    internal string Icon => IsProtected ? "lock" : "braces";

    /// <summary>The initial dev row keeps the default label shown while naming the project.</summary>
    internal bool ShowsDefault { get; init; }

    internal string State => IsProtected ? Strings.ProtectedWord : ShowsDefault ? Strings.DefaultWord : string.Empty;

    /// <summary>How many variables another stage holds have no value here, which a screen reader hears as a count.</summary>
    internal int MissingCount { get; init; }

    /// <summary>Whether its name is being edited in place.</summary>
    internal bool IsRenaming { get; init; }

    /// <summary>Rename stage…, from a double-click on the row or its menu; none for dev, which keeps its name.</summary>
    internal RelayCommand? Rename { get; init; }

    internal bool CanRename => Rename is not null;

    /// <summary>Remove stage…, from its menu; none for dev, or for a stage no item is in yet.</summary>
    internal RelayCommand? Remove { get; init; }

    internal bool HasMissing => MissingCount > 0;

    /// <summary>What a screen reader hears for the row, including the count of missing values.</summary>
    internal string Spoken => string.Join(", ", new[]
    {
        DisplayName,
        State,
        MissingCount == 0 ? string.Empty : UseText.MissingValues(MissingCount),
    }.Where(part => part.Length > 0));

    /// <summary>What hovering the row explains.</summary>
    internal string Tip => (IsProtected, HasMissing) switch
    {
        (true, true) => $"{DisplayName} asks before every release, and lacks {Missing} another stage has.",
        (true, false) => $"{DisplayName} asks before every release.",
        (false, true) => $"{DisplayName} lacks {Missing} another stage has.",
        _ => $"Show {DisplayName}'s variables",
    };

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => Spoken;

    private string Missing => UseText.SomeValues(MissingCount);
}
