using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// One variable in one stage. Holds no value: the selected stage's cell carries the
/// <see cref="EnvVariableRow"/> that reads its value when revealed.
/// </summary>
/// <param name="Profile">The stage.</param>
/// <param name="State">Set, missing or unusable, from <see cref="EnvMatrix"/>.</param>
/// <param name="Problem">Why an unusable value cannot be used, or null.</param>
/// <param name="SameValueAs">The other stages holding the same value.</param>
/// <param name="Variable">The selected stage's row for this variable, or null in any other stage.</param>
/// <param name="Act">Selects the stage, and on a missing variable opens the add form for it.</param>
internal sealed record EnvProfileCell(
    string Profile,
    EnvCellState State,
    string? Problem,
    IReadOnlyList<string> SameValueAs,
    EnvVariableRow? Variable,
    RelayCommand Act)
{
    /// <summary>The items holding the variable in this stage, as a prompt shows them.</summary>
    internal IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>The same items by title, as a row names one under its name.</summary>
    internal IReadOnlyList<string> SourceTitles { get; init; } = [];

    /// <summary>The other stages the one source item serves, which a change to its value reaches too.</summary>
    internal IReadOnlyList<string> Also { get; init; } = [];

    /// <summary>Each item holding the variable in this stage where more than one does, each with what picking it does; empty otherwise.</summary>
    internal IReadOnlyList<EnvPickChoice> Holders { get; init; } = [];

    /// <summary>Whether the person picked the item that answers, rather than the items' values being equal.</summary>
    internal bool Picked { get; init; }

    /// <summary>Whether items hold it with different values and nobody picked one yet.</summary>
    internal bool Clashes => Holders.Count > 1 && State == EnvCellState.Unusable && Problem?.StartsWith(EnvResolution.OnSeveralItems, StringComparison.Ordinal) == true;

    /// <summary>Where the value lives: its item, and the other stages that item serves.</summary>
    internal string FullSourceNote => Sources.Count == 0
        ? string.Empty
        : string.Join(", ", Sources) + (Also.Count > 0 ? " · also " + string.Join(", ", Also) : string.Empty);

    /// <summary>What a screen reader hears for the cell: the mask or "missing", and the item always.</summary>
    internal string Spoken => Sources.Count > 0 ? $"{Label}, from {string.Join(", ", Sources)}" : Label;

    internal bool IsMissing => State == EnvCellState.Missing;

    /// <summary>The cell in words: a stored value's mask, or that the variable is missing.</summary>
    internal string Label => IsMissing ? "missing" : Presentation.Mask.Stored;

    /// <summary>What run refuses in the value, or which stages it repeats.</summary>
    internal string Note => State switch
    {
        EnvCellState.Unusable => ShortProblem,
        EnvCellState.Set when SameValueAs.Count > 0 => "same as " + string.Join(", ", SameValueAs),
        _ => string.Empty,
    };

    /// <summary>The first thing wrong with an unusable value, short enough for a cell; the tip has the rest.</summary>
    private string ShortProblem => Shorten(Problem?.Split("; ")[0]);

    /// <summary>One of <see cref="EnvResolution"/>'s reasons, short enough for a cell or a line.</summary>
    /// <param name="reason">The reason, or null when none was given.</param>
    /// <returns>A word or two for the common reasons, the sanitized reason otherwise.</returns>
    internal static string Shorten(string? reason) => reason switch
    {
        null or "" => "unusable",
        _ when reason.StartsWith("expired", StringComparison.Ordinal) => "expired",
        _ when reason.StartsWith("holds the KeePass placeholder", StringComparison.Ordinal) => "placeholder",
        _ when reason.StartsWith(EnvResolution.OnSeveralItems, StringComparison.Ordinal) => "on two items",
        _ => DisplayTextSanitizer.Sanitize(reason).Text,
    };

    /// <summary>What hovering the value explains; names stages and rules, never a value.</summary>
    internal string? Tip => State switch
    {
        EnvCellState.Missing => $"Not set in {Profile}. Click to add it.",
        EnvCellState.Unusable => DisplayTextSanitizer.Sanitize($"keypaste run refuses this value: {Problem}.{From}").Text,
        _ when SameValueAs.Count > 0 => $"The {Profile} value is the same as in {string.Join(" and ", SameValueAs)}.{From}",
        _ => Sources.Count > 0 ? From.TrimStart() : null,
    };

    /// <summary>Where a set value lives, after what the tip says first.</summary>
    private string From => Sources.Count > 0 ? $" From {string.Join(", ", Sources)}." : string.Empty;
}
