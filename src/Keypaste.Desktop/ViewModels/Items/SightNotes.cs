using Keypaste.Core;
using Keypaste.Core.Activity;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What a move or a folder's rename says about connected agents, whose globs match group paths, naming whether each sees more or less.</summary>
internal static class SightNotes
{
    /// <summary>One sentence per way agents' sight changes, such as "Cursor can now see them.", or null when none changes.</summary>
    /// <param name="changes">Each item's changes, as Core's <see cref="EntryActivity.SeeingAfterMove"/> gives them.</param>
    /// <param name="moved">Whether the items have moved, rather than would once the person lets go.</param>
    /// <param name="several">Whether more than one item moves, which makes the sentence say "them".</param>
    internal static string? Of(IEnumerable<AgentSightChange> changes, bool several, bool moved)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var them = several ? "them" : "it";
        var their = several ? "their" : "its";
        var (can, cannot) = moved ? ("can now", "can no longer") : ("can then", "can then no longer");
        var phrases = changes
            .GroupBy(change => change switch
            {
                { Before: ExposureReach.None } => $"{can} see {them}",
                { After: ExposureReach.None } => $"{cannot} see {them}",
                { Widens: true } => $"{can} see all of {them}, not only {their} project values",
                _ => $"{can} see only {their} project values",
            }, StringComparer.Ordinal)
            .Select(phrase => $"{string.Join(", ", phrase.Select(change => change.Agent).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))} {phrase.Key}.")
            .ToList();

        return phrases.Count == 0 ? null : string.Join(" ", phrases);
    }
}
