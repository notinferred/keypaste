using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What the app says about a merge of another program's save or of a conflicted copy: items and groups by name, never a value.</summary>
internal static class MergeNotice
{
    /// <summary>How many items a sentence names before it counts the rest.</summary>
    private const int _named = 3;

    /// <summary>The notice after a merge that carried this copy's changes into another program's save and saved the result.</summary>
    /// <param name="merged">The merge.</param>
    /// <param name="vault">The vault's file name when it is not the one on screen, or null.</param>
    internal static string Saved(MergeResult merged, string? vault = null)
    {
        ArgumentNullException.ThrowIfNull(merged);

        List<string> said = [vault is null ? Strings.MergedAnotherSave : Said(Strings.MergedAnotherSaveOfValue, vault)];

        if (merged.Report is { } report)
        {
            var attention = Attention(report).ToList();
            said.AddRange(attention.Take(_named));

            if (attention.Count > _named)
            {
                said.Add(UseText.MoreMergedTheSameWay(attention.Count - _named));
            }
        }

        return string.Join(' ', said);
    }

    /// <summary>The names in the notice that are machine names, which the strip sets in the monospace.</summary>
    internal static IReadOnlyList<string> MachineNames(MergeResult merged) =>
        merged?.Report is { } report
            ? [.. report.Conflicts.Select(conflict => conflict.Item).Concat(report.Combined).Concat(report.Kept.Select(kept => kept.Item)).Select(EntryName.Shown).Where(EntryRow.IsMachineTitle)]
            : [];

    /// <summary>Whether the notice names an item or group both copies changed, or one kept against a deletion, so it stays until dismissed.</summary>
    internal static bool NamesAConflict(MergeResult merged) =>
        merged?.Report is { } report && report.Conflicts.Count + report.Combined.Count + report.Kept.Count + report.RenamedGroups.Count + report.ReplacedSmartGroups.Count > 0;

    /// <summary>Why keypaste did not merge, as a clause.</summary>
    internal static string Refused(MergeResult refused)
    {
        ArgumentNullException.ThrowIfNull(refused);

        return VaultMergeSave.Refusal(refused.Outcome, refused.Reason);
    }

    /// <summary>The banner's sentence for another program's save keypaste did not merge: why, or what to do about it where that says it all.</summary>
    /// <param name="refused">The merge.</param>
    /// <param name="vault">The vault's file name.</param>
    internal static string NotMerged(MergeResult refused, string vault)
    {
        ArgumentNullException.ThrowIfNull(refused);

        return refused.Outcome switch
        {
            VaultMergeSaveOutcome.BelowKdbx4 => Said(Strings.CouldntMergeSaveValueAsKdbx4, vault),
            VaultMergeSaveOutcome.NotConverted => Strings.CouldntTakeInAnotherSave,
            VaultMergeSaveOutcome.Unreadable when refused is { CanBeSavedOver: true, IsSettled: false } => Strings.WaitingForTheFileToSettle,
            _ when refused.WasNotRead => Strings.CouldntReadAnotherSaveYet,
            _ => refused.CantBeRead ?? Said(Strings.CouldntMergeValue, Refused(refused)),
        };
    }

    /// <summary>
    /// What merging a conflicted copy does with deletions, places, folders and saved searches the two sides disagree on, a sentence for
    /// each kind of outcome; empty for none. Everything is named, however many, since for what goes this is the only word of it.
    /// </summary>
    internal static string DifferencesOfConflictedCopy(VaultMergeReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var kept = report.Kept.GroupBy(kept => (kept.DeletedInFile, kept.Recycled)).Select(side => Said(OfKept(side.Key), Items(side.Select(kept => kept.Item))));
        var removed = report.Removed.GroupBy(removed => removed.DeletedInFile).Select(side =>
            Said(side.Key ? Strings.ConflictedCopyDeletedHereLeftOut : Strings.ConflictedCopyDeletedInCopyDeletedHere, Items(side.Select(removed => removed.Item))));
        var places = report.Places.GroupBy(place => place.Outcome).OrderBy(group => group.Key).Select(group => Said(OfPlaces(group.Key), Items(group.Select(place => place.Item))));
        var renamed = report.RenamedGroups.Select(folder => Said(Strings.ConflictedCopyFolderNameNotKept, EntryNameSanitizer.SanitizePath(folder.GroupPath).Text, Shown(folder.LostName)));
        var changed = report.Conflicts.Where(conflict => !conflict.OpenCopyCurrent).Select(conflict => conflict.Item).ToList();
        IEnumerable<string> conflicts = changed.Count == 0 ? [] : [Said(Strings.ConflictedCopyVersionOnlyInHistory, Items(changed))];
        var leftOut = report.Conflicts.Where(conflict => conflict is { OpenCopyCurrent: true, LeftOut: true }).Select(conflict => Said(Strings.OlderCopyIsInHistory, EntryName.Shown(conflict.Item)));
        var searches = report.SmartGroups.GroupBy(search => search.Outcome).OrderBy(group => group.Key).Select(group => Said(OfSearches(group.Key), Names(group.Select(search => search.Name))));
        IEnumerable<string> replaced = report.ReplacedSmartGroups.Count == 0 ? [] : [Said(Strings.ConflictedCopySearchesReplaced, Names(report.ReplacedSmartGroups))];

        return string.Join(' ', [.. kept, .. removed, .. places, .. renamed, .. conflicts, .. leftOut, .. searches, .. replaced]);

        static string Items(IEnumerable<EntryName> items) => UseText.Listed([.. items.Select(EntryName.Shown)]);

        static string Names(IEnumerable<string> names) => UseText.Listed([.. names.Select(Shown)]);

        static string OfKept((bool DeletedInFile, bool Recycled) side) => side switch
        {
            (true, true) => Strings.ConflictedCopyDeletedHereInTrash,
            (true, false) => Strings.ConflictedCopyDeletedHereKept,
            (false, true) => Strings.ConflictedCopyDeletedInCopyInTrash,
            (false, false) => Strings.ConflictedCopyDeletedInCopyKept,
        };

        static string OfPlaces(MergePlaceOutcome outcome) => outcome switch
        {
            MergePlaceOutcome.Moved => Strings.ConflictedCopyMoved,
            MergePlaceOutcome.Recycled => Strings.ConflictedCopyPutInTrash,
            MergePlaceOutcome.KeptInPlace => Strings.ConflictedCopyLeftInPlace,
            MergePlaceOutcome.KeptFromBin => Strings.ConflictedCopyLeftOutOfTrash,
            MergePlaceOutcome.FolderAdded => Strings.ConflictedCopyNewFolders,
            MergePlaceOutcome.FolderRemoved => Strings.ConflictedCopyEmptyFoldersRemoved,
            MergePlaceOutcome.FolderKept => Strings.ConflictedCopyEmptyFoldersKept,
            MergePlaceOutcome.FolderDetailsKept => Strings.ConflictedCopyFolderDetailsKept,
            _ => Strings.ConflictedCopyFolderDetailsTaken,
        };

        static string OfSearches(MergeSmartGroupOutcome outcome) => outcome switch
        {
            MergeSmartGroupOutcome.Added => Strings.ConflictedCopySearchesAdded,
            MergeSmartGroupOutcome.LeftOut => Strings.ConflictedCopySearchesLeftOut,
            _ => Strings.ConflictedCopySearchesKept,
        };
    }

    /// <summary>A sentence for each item both copies changed, each kept against a deletion, and each group or saved search whose other version was not kept.</summary>
    private static IEnumerable<string> Attention(VaultMergeReport report) =>
    [
        .. report.Conflicts.Select(conflict => conflict.Item).Concat(report.Combined).Select(item => Said(Strings.OlderCopyIsInHistory, EntryName.Shown(item))),
        .. report.Kept.Select(kept => Said(kept.Recycled ? Strings.DeletedInOneCopyIsInTrash : Strings.DeletedInOneCopyIsKept, EntryName.Shown(kept.Item))),
        .. report.RenamedGroups.Select(group => Said(Strings.RenamedInBothCopies, EntryNameSanitizer.SanitizePath(group.GroupPath).Text, Shown(group.LostName))),
        .. report.ReplacedSmartGroups.Select(name => Said(Strings.SavedSearchChangedInBothCopies, Shown(name))),
    ];

    private static string Shown(string name) => DisplayTextSanitizer.Sanitize(name).Text;

    private static string Said(string format, params object[] names) => string.Format(CultureInfo.CurrentCulture, format, names);
}
