using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Projects;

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

    /// <summary>"set in prod", beside Not set: the stages holding a value the selected one lacks; empty where it has one or none does.</summary>
    internal string SetElsewhere => IsMissingHere && Cells.Where(cell => !cell.IsMissing).Select(cell => EntryNameSanitizer.Sanitize(cell.Profile).Text).ToList() is { Count: > 0 } stages
        ? UseText.SetIn(stages)
        : string.Empty;

    /// <summary>Whether the value repeats another stage's, which the row says in place of the mask.</summary>
    internal bool IsSameAs => Selected.State == EnvCellState.Set && Selected.SameValueAs.Count > 0;

    /// <summary>"Same as staging".</summary>
    internal string SameAsNote => IsSameAs ? UseText.SameAs([.. Selected.SameValueAs.Select(stage => EntryNameSanitizer.Sanitize(stage).Text)]) : string.Empty;

    /// <summary>How many dots stand for the value; none where the row says it repeats another stage's, so a shown value covers the words.</summary>
    internal int MaskedLength => IsSameAs ? 0 : Presentation.Mask.StoredDots;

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
