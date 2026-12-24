using System.Text;
using Keypaste.Core;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels;

/// <summary>What the shell says about a merge of another program's save: items and groups by name, never a value.</summary>
internal static class MergeNotice
{
    /// <summary>How many items a sentence names before it counts the rest.</summary>
    private const int _named = 3;

    /// <summary>The notice after a merge that carried this copy's changes into another program's save and saved the result.</summary>
    /// <param name="vault">The vault's file name.</param>
    /// <param name="merged">The merge.</param>
    internal static string Saved(string vault, MergeResult merged)
    {
        ArgumentNullException.ThrowIfNull(merged);

        var said = new StringBuilder($"Another program saved {vault}, and keypaste merged it with your changes and saved.");
        said.Append(Carried(merged.Carried));

        if (merged.Report is not { } report)
        {
            return said.ToString();
        }

        var attention = Attention(report).ToList();

        foreach (var sentence in attention.Take(_named))
        {
            said.Append(' ').Append(sentence);
        }

        var more = attention.Count - _named;

        if (more > 0)
        {
            said.Append(more == 1 ? " One more was merged the same way." : Invariant($" {more} more were merged the same way."));
        }

        return said.ToString();
    }

    /// <summary>Whether the notice names an item or group both copies changed, or one kept against a deletion, so it stays until dismissed.</summary>
    internal static bool NamesAConflict(MergeResult merged) =>
        merged?.Report is { } report && report.Conflicts.Count + report.Combined.Count + report.Kept.Count + report.RenamedGroups.Count + report.ReplacedSmartGroups.Count > 0;

    /// <summary>Why keypaste did not merge another program's save, as the banner's clause.</summary>
    internal static string Refused(MergeResult refused)
    {
        ArgumentNullException.ThrowIfNull(refused);

        return VaultMergeSave.Refusal(refused.Outcome, refused.Reason);
    }

    /// <summary>
    /// What merging a conflicted copy does with deletions, places, folders and saved searches the two sides disagree on, a sentence for
    /// each kind of outcome; empty for none. Everything is named, however many, since for what goes this is the only word of it.
    /// </summary>
    internal static string DifferencesOfConflictedCopy(VaultMergeReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var kept = report.Kept.GroupBy(kept => (kept.DeletedInFile, kept.Recycled)).Select(side =>
        {
            var (deleter, changer) = side.Key.DeletedInFile ? ("this vault", "the copy") : ("the copy", "this vault");
            var place = side.Key.Recycled ? "kept in Trash" : "kept";
            return $"Deleted in {deleter} but maybe changed since in {changer}, so {place}: {All(side.Select(kept => kept.Item))}.";
        });
        var removed = report.Removed.GroupBy(removed => removed.DeletedInFile).Select(side => side.Key
            ? $"Deleted in this vault, so left out: {All(side.Select(removed => removed.Item))}."
            : $"Deleted in the copy, so deleted here: {All(side.Select(removed => removed.Item))}.");

        var places = report.Places.GroupBy(place => place.Outcome).OrderBy(group => group.Key).Select(group => $"{Said(group.Key)}: {All(group.Select(place => place.Item))}.");
        var renamed = report.RenamedGroups.Select(folder => $"The folder {EntryNameSanitizer.SanitizePath(folder.GroupPath).Text} was named {Shown(folder.LostName)} on the other side, a name not kept.");
        var changed = report.Conflicts.Where(conflict => !conflict.OpenCopyCurrent).Select(conflict => conflict.Item).ToList();
        IEnumerable<string> conflicts = changed.Count == 0 ? [] : [$"Changed on both sides, so the copy's version is only in the history: {All(changed)}."];
        var searches = report.SmartGroups.GroupBy(search => search.Outcome).OrderBy(group => group.Key).Select(group => $"{SaidOfSearches(group.Key)}: {Names(group.Select(search => search.Name))}.");
        IEnumerable<string> replaced = report.ReplacedSmartGroups.Count == 0
            ? []
            : [$"Saved searches that differ, so the later is kept and not the one named: {Names(report.ReplacedSmartGroups)}."];

        return string.Join(' ', [.. kept, .. removed, .. places, .. renamed, .. conflicts, .. searches, .. replaced]);

        static string All(IEnumerable<EntryName> items) => Listed([.. items.Select(EntryName.Shown)]);

        static string Names(IEnumerable<string> names) => Listed([.. names.Select(Shown)]);

        static string Said(MergePlaceOutcome outcome) => outcome switch
        {
            MergePlaceOutcome.Moved => "Moved in the copy, so moved here",
            MergePlaceOutcome.Recycled => "In Trash in the copy, so put in Trash here",
            MergePlaceOutcome.KeptInPlace => "In another place in the copy, but left where this vault has them",
            MergePlaceOutcome.KeptFromBin => "In Trash in the copy but maybe changed here since, so left in place",
            MergePlaceOutcome.FolderAdded => "New folders from the copy",
            MergePlaceOutcome.FolderRemoved => "Empty folders one side deleted, so removed",
            MergePlaceOutcome.FolderKept => "Empty folders one side deleted but the other maybe changed since, so kept",
            MergePlaceOutcome.FolderDetailsKept => "Folders whose details are older in the copy, so left as they are here",
            _ => "Folders whose details are later in the copy, so taken from it",
        };

        static string SaidOfSearches(MergeSmartGroupOutcome outcome) => outcome switch
        {
            MergeSmartGroupOutcome.Added => "Saved searches from the copy",
            MergeSmartGroupOutcome.LeftOut => "Saved searches deleted in this vault, so left out",
            MergeSmartGroupOutcome.Removed => "Saved searches deleted in the copy, so deleted here",
            _ => "Saved searches the copy doesn't have, kept here",
        };
    }

    /// <summary>The items the open copy had changed and the merge saved.</summary>
    private static string Carried(IReadOnlyList<EntryName> carried)
    {
        var items = carried.Where(name => !ReservedGroups.IsReserved(name.GroupPath)).ToList();
        List<string> named = [.. items.Take(_named).Select(EntryName.Shown)];

        if (items.Count > _named)
        {
            named.Add(items.Count == _named + 1 ? "1 more item" : Invariant($"{items.Count - _named} more items"));
        }

        if (carried.Count > items.Count)
        {
            named.Add("keypaste's own records");
        }

        return named.Count switch
        {
            0 => string.Empty,
            1 when items.Count == 1 => $" Your change to {named[0]} is saved.",
            _ => $" Your changes to {Listed(named)} are saved.",
        };
    }

    /// <summary>A sentence for each item both copies changed, each kept against a deletion, and each group renamed in both.</summary>
    private static IEnumerable<string> Attention(VaultMergeReport report)
    {
        foreach (var conflict in report.Conflicts)
        {
            yield return conflict.OpenCopyCurrent
                ? $"You and the other program both changed {EntryName.Shown(conflict.Item)}. Your version is current; the other program's is in its history."
                : $"You and the other program both changed {EntryName.Shown(conflict.Item)}. The other program's version is current; yours is in its history.";
        }

        foreach (var combined in report.Combined)
        {
            yield return $"You and the other program both changed {EntryName.Shown(combined)}. keypaste kept each change, and where you both changed one field the newer value is current and the other is in its history.";
        }

        foreach (var kept in report.Kept)
        {
            var item = EntryName.Shown(kept.Item);

            yield return (kept.DeletedInFile, kept.Recycled) switch
            {
                (true, true) => $"The other program deleted {item} after you changed it here. It is in Trash with your change.",
                (true, false) => $"The other program deleted {item} after you changed it here. keypaste kept it with your change.",
                (false, true) => $"You deleted {item} after the other program changed it. It is in Trash with that change.",
                (false, false) => $"You deleted {item} after the other program changed it. keypaste kept it with that change.",
            };
        }

        foreach (var group in report.RenamedGroups)
        {
            yield return $"You and the other program both renamed the group {EntryNameSanitizer.SanitizePath(group.GroupPath).Text}; the name {Shown(group.LostName)} was not kept.";
        }

        foreach (var smartGroup in report.ReplacedSmartGroups)
        {
            yield return $"You and the other program both changed a saved search; the later change was kept, and the version named {Shown(smartGroup)} was not.";
        }
    }

    private static string Shown(string name) => DisplayTextSanitizer.Sanitize(name).Text;

    private static string Listed(List<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
}
