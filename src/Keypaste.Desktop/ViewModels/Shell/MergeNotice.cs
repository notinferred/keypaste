using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What the shell says about a merge of another program's save: items and groups by name, never a value.</summary>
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

    /// <summary>Why keypaste did not merge another program's save, as the banner's clause.</summary>
    internal static string Refused(MergeResult refused)
    {
        ArgumentNullException.ThrowIfNull(refused);

        return VaultMergeSave.Refusal(refused.Outcome, refused.Reason);
    }

    /// <summary>A sentence for each item both copies changed, each kept against a deletion, and each group or saved search whose other version was not kept.</summary>
    private static IEnumerable<string> Attention(VaultMergeReport report) =>
    [
        .. report.Conflicts.Select(conflict => conflict.Item).Concat(report.Combined).Select(item => Said(Strings.OlderCopyIsInHistory, EntryName.Shown(item))),
        .. report.Kept.Select(kept => Said(kept.Recycled ? Strings.DeletedInOneCopyIsInTrash : Strings.DeletedInOneCopyIsKept, EntryName.Shown(kept.Item))),
        .. report.RenamedGroups.Select(group => Said(Strings.RenamedInBothCopies, EntryNameSanitizer.SanitizePath(group.GroupPath).Text, DisplayTextSanitizer.Sanitize(group.LostName).Text)),
        .. report.ReplacedSmartGroups.Select(name => Said(Strings.SavedSearchChangedInBothCopies, DisplayTextSanitizer.Sanitize(name).Text)),
    ];

    private static string Said(string format, params object[] names) => string.Format(CultureInfo.CurrentCulture, format, names);
}
