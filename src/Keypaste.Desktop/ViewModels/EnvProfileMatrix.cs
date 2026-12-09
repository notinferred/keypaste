using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels;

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

/// <summary>One variable of the selected stage, with how every stage holds it. Holds no value.</summary>
/// <param name="Key">The variable's name.</param>
/// <param name="Cells">How each stage holds it, in the stage control's order.</param>
/// <param name="Stage">The selected stage, whose cell the row draws.</param>
internal sealed record EnvKeyRow(string Key, IReadOnlyList<EnvProfileCell> Cells, string Stage)
{
    internal string DisplayKey => EntryNameSanitizer.Sanitize(Key).Text;

    /// <summary>The selected stage's cell.</summary>
    internal EnvProfileCell Selected => Cells.First(cell => string.Equals(cell.Profile, Stage, StringComparison.Ordinal));

    /// <summary>The selected stage's variable, which the row's reveal, copy, replace and remove act on.</summary>
    internal EnvVariableRow? Variable => Selected.Variable;

    internal bool HasVariable => Variable is not null;

    /// <summary>The stages holding no value for it.</summary>
    internal IReadOnlyList<string> MissingIn => [.. Cells.Where(cell => cell.IsMissing).Select(cell => EntryNameSanitizer.Sanitize(cell.Profile).Text)];

    /// <summary>Whether some stage lacks it, which draws its name in the warning colour.</summary>
    internal bool IsFlagged => MissingIn.Count > 0;

    /// <summary>"Missing in prod", under the name.</summary>
    internal string MissingNote => IsFlagged ? UseText.MissingIn(MissingIn) : string.Empty;

    /// <summary>Whether the selected stage has no value, so the row offers to set one.</summary>
    internal bool IsMissingHere => Selected.IsMissing;

    /// <summary>Whether the value repeats another stage's, which the row says in place of the mask.</summary>
    internal bool IsSameAs => Selected.State == EnvCellState.Set && Selected.SameValueAs.Count > 0;

    /// <summary>"Same as staging".</summary>
    internal string SameAsNote => IsSameAs ? UseText.SameAs([.. Selected.SameValueAs.Select(stage => EntryNameSanitizer.Sanitize(stage).Text)]) : string.Empty;

    /// <summary>How many dots stand for the value; none where the row says it repeats another stage's, so a shown value covers the words.</summary>
    internal int MaskedLength => IsSameAs ? 0 : 10;

    /// <summary>Whether the value is drawn, masked or shown.</summary>
    internal bool HasValue => !IsMissingHere;

    /// <summary>What <c>keypaste run</c> refuses in the value, short, in the warning colour beside it.</summary>
    internal string Problem => Selected.State == EnvCellState.Unusable ? Selected.Note : string.Empty;

    internal bool HasProblem => Problem.Length > 0;

    /// <summary>The item holding most of the stage's variables, which no row names.</summary>
    internal string? CommonSource { get; init; }

    /// <summary>The item the value comes from, by title, where it is not the one most of the stage's values are on, or how many items hold it.</summary>
    internal string From => HasPicker ? string.Empty : (Selected.Sources, Selected.SourceTitles) switch
    {
        (_, []) => string.Empty,
        ([var path], _) when path == CommonSource => string.Empty,
        (_, [var only]) => only,
        (_, var several) => Invariant($"{several.Count} items"),
    };

    /// <summary>"From Stripe" under the name, where the value is not on the item most of the stage's values are on; empty otherwise.</summary>
    internal string FromNote => From.Length > 0 ? UseText.FromItem(From) : string.Empty;

    /// <summary>Whether anything shows under the name: where it is missing, the item it comes from, or which of several items answers.</summary>
    internal bool HasDetail => IsFlagged || FromNote.Length > 0 || HasPicker;

    /// <summary>Whether several items hold it with different values, so the row says which answers and lets the person change it.</summary>
    internal bool HasPicker => Selected.Picked || Selected.Clashes;

    /// <summary>"You picked Stripe (test) of 2 items", or that the person has to pick one before a run can use it.</summary>
    internal string PickNote => Selected switch
    {
        { Picked: true, SourceTitles: [var chosen] } => Invariant($"You picked {chosen} of {Selected.Holders.Count} items holding it"),
        { Clashes: true } => Invariant($"{Selected.Holders.Count} items hold it with different values; pick the one {EntryNameSanitizer.Sanitize(Stage).Text} uses"),
        _ => string.Empty,
    };

    /// <summary>The items the person may pick from.</summary>
    internal IReadOnlyList<EnvPickChoice> Holders => Selected.Holders;

    /// <summary>The items by path, and the other stages one item serves, for the tooltip and the screen reader.</summary>
    internal string FromTip => Selected.FullSourceNote;

    /// <summary>What a screen reader hears for the value.</summary>
    internal string Spoken => Selected.Spoken;
}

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

    /// <summary>The cell in words: the mask, or that the variable is missing.</summary>
    internal string Label => IsMissing ? "missing" : "••••••";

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

/// <summary>One item a variable is on in a stage where several items hold it, and the command that picks it to answer.</summary>
/// <param name="Title">The item's title.</param>
/// <param name="Origin">Where its value came from, such as <c>supplied by claude-code; a model has seen it</c>, or empty.</param>
/// <param name="Pick">Picks it.</param>
internal sealed record EnvPickChoice(string Title, string Origin, IRelayCommand Pick)
{
    /// <summary>What the menu shows: the title, and the origin beside it where there is one.</summary>
    internal string Shown => Origin.Length > 0 ? $"{Title} · {Origin}" : Title;
}

/// <summary>Joins names as a sentence lists them.</summary>
internal static class Words
{
    /// <summary>"dev", "dev and prod", "dev, staging and prod".</summary>
    internal static string And(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        _ => UseText.And(names),
    };
}
