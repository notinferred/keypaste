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

    /// <summary>Whether the value is drawn, masked or shown.</summary>
    internal bool HasValue => !IsMissingHere;

    /// <summary>Where a Reference variable leads, "Resend › Test key"; null for a value of its own.</summary>
    internal string? Follows { get; init; }

    /// <summary>
    /// Where the value comes from, after its dots: the item and field a reference leads to, the item it lives on, or that several items
    /// hold it, with one value or with different ones; in its place, why a run refuses it. Empty for a value typed in the project.
    /// </summary>
    internal string Source => IsRefused ? Selected.Note : Follows ?? Selected switch
    {
        { Clashes: true } => UseText.HeldWithDifferentValues(Selected.Holders.Count),
        { IsOwn: true } => string.Empty,
        { SourceTitles: [var only] } => only,
        { SourceTitles: { Count: > 1 } several } => UseText.Items(several.Count),
        _ => string.Empty,
    };

    internal bool HasSource => Source.Length > 0;

    /// <summary>Whether no run can use the value until the person says which item answers.</summary>
    internal bool NeedsPick => Selected.Clashes;

    /// <summary>Whether a run that includes the value stops before it starts, whatever the person would pick.</summary>
    internal bool IsRefused => Selected.Refusal is not null;

    /// <summary>Whether what stands after the dots is a warning rather than a source.</summary>
    internal bool Warns => NeedsPick || IsRefused;

    /// <summary>The link that gives the variable no value, drawn in place of its dots with what puts it right; null where it holds a value.</summary>
    internal BrokenLink? Broken { get; init; }

    internal bool IsBroken => Broken is not null;

    /// <summary>Whether several items hold it with different values, so its menu changes which one answers.</summary>
    internal bool HasPicker => Selected.Picked || Selected.Clashes;

    /// <summary>Opens the item the value comes from; null when it is typed in the project or several hold it.</summary>
    internal RelayCommand? Open { get; init; }

    /// <summary>"Open Resend".</summary>
    internal string OpenLabel { get; init; } = string.Empty;

    /// <summary>The icon of the item it opens.</summary>
    internal string? OpenIcon { get; init; }

    /// <summary>Takes the item out of the stage, the item and its fields kept; null for a value typed in the project.</summary>
    internal IAsyncRelayCommand? TakeOut { get; init; }

    internal bool CanOpen => Open is not null;

    internal bool CanTakeOut => TakeOut is not null;

    /// <summary>Whether its ⋯ menu has anything to offer.</summary>
    internal bool HasMenu => HasPicker || CanOpen || CanTakeOut;

    /// <summary>The items the person may pick from.</summary>
    internal IReadOnlyList<EnvPickChoice> Holders => Selected.Holders;

    /// <summary>The items by path, and the other stages one item serves, for the tooltip and the screen reader; everything wrong with a refused value.</summary>
    internal string? FromTip => IsRefused ? Selected.Tip : Selected.FullSourceNote;

    /// <summary>What hovering the value's place explains, a broken link's whole reason first, since its row cuts a long name.</summary>
    internal string? Tip => Broken is { } broken ? $"{broken.Words}\n{Selected.Tip}" : Selected.Tip;

    /// <summary>What a screen reader calls its ⋯ menu.</summary>
    internal string MenuName => UseText.MoreActionsFor(DisplayKey);

    /// <summary>What a screen reader hears for the value.</summary>
    internal string Spoken => Selected.Spoken;
}
