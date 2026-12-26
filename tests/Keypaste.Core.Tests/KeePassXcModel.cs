using KeePassLib;

namespace Keypaste.Core.Tests;

/// <summary>
/// What KeePassXC does to an entry, from its source (<c>Merger.cpp</c> and <c>Entry.cpp</c> of 2.7.10 and 2.8.0), so a test can run the
/// release that isn't installed and the screens no command line reaches. The real merge is proven by the tests in <c>KeePassXC/</c>.
/// </summary>
internal static class KeePassXcModel
{
    /// <summary>Merges <paramref name="source"/> into <paramref name="target"/> as <c>keepassxc-cli merge</c> does: the newer entry whole, by whole seconds, the older one and both histories behind it, one version a second, trimmed to the vault's limit.</summary>
    internal static void Merge(string target, string source, string password) =>
        ForeignEdit.InFile(target, password, into => ForeignEdit.Read(source, password, from =>
        {
            MergeGroup(into, from.RootGroup, into.RootGroup);
            return true;
        }));

    /// <summary>Edits an entry. 2.7 keeps the version before without its custom data; 2.8 keeps it whole.</summary>
    internal static void Edit(PwEntry entry, DateTime at, bool keepsCustomData, Action<PwEntry> edit)
    {
        var version = entry.CloneDeep();
        version.History.Clear();

        if (!keepsCustomData)
        {
            Wipe(version);
        }

        entry.History.Add(version);
        edit(entry);
        entry.LastModificationTime = at;
    }

    /// <summary>Puts a version of an entry's history back, its custom data included.</summary>
    internal static void Restore(PwEntry entry, int index, DateTime at, bool keepsCustomData)
    {
        var version = entry.History.GetAt((uint)index);
        Edit(entry, at, keepsCustomData, restored => restored.AssignProperties(version, false, false, false));
    }

    /// <summary>Clones an entry: a new UUID, its custom data kept and its history not.</summary>
    internal static PwEntry Clone(PwEntry entry, string title, DateTime at)
    {
        var copy = entry.CloneDeep();
        copy.SetUuid(new PwUuid(true), false);
        copy.History.Clear();
        copy.Strings.Set(PwDefs.TitleField, new KeePassLib.Security.ProtectedString(false, title));
        copy.CreationTime = at;
        copy.LastModificationTime = at;
        entry.ParentGroup.AddEntry(copy, true);
        return copy;
    }

    internal static void Wipe(PwEntry entry)
    {
        foreach (var key in entry.CustomData.Select(item => item.Key).ToList())
        {
            entry.CustomData.Remove(key);
        }
    }

    private static void MergeGroup(PwDatabase into, PwGroup from, PwGroup to)
    {
        foreach (var source in from.Entries)
        {
            var target = into.RootGroup.FindEntry(source.Uuid, true);

            if (target is null)
            {
                to.AddEntry(source.CloneDeep(), true, false);
                continue;
            }

            if (Second(target.LocationChanged) < Second(source.LocationChanged) && !target.ParentGroup.Uuid.Equals(to.Uuid))
            {
                target.ParentGroup.Entries.Remove(target);
                to.AddEntry(target, true, false);
                target.LocationChanged = source.LocationChanged;
            }

            MergeEntry(source, target, into.HistoryMaxItems);
        }

        foreach (var source in from.Groups)
        {
            var target = into.RootGroup.FindGroup(source.Uuid, true);

            if (target is null)
            {
                target = new PwGroup(false, false) { Uuid = source.Uuid };
                target.AssignProperties(source, false, true);
                to.AddGroup(target, true, false);
            }

            MergeGroup(into, source, target);
        }
    }

    private static void MergeEntry(PwEntry source, PwEntry target, int limit)
    {
        var sourceIsNewer = Second(source.LastModificationTime) > Second(target.LastModificationTime);
        SortedDictionary<long, PwEntry> versions = [];
        var (current, older) = sourceIsNewer ? (source, target) : (target, source);

        foreach (var version in current.History.Concat(older.History))
        {
            versions.TryAdd(Second(version.LastModificationTime), version.CloneDeep());
        }

        if (Second(current.LastModificationTime) != Second(older.LastModificationTime))
        {
            var kept = older.CloneDeep();
            kept.History.Clear();
            versions.TryAdd(Second(older.LastModificationTime), kept);
        }

        if (sourceIsNewer)
        {
            target.AssignProperties(source.CloneDeep(), false, false, false);
        }

        target.History.Clear();

        foreach (var version in versions.Values.Skip(limit < 0 ? 0 : Math.Max(0, versions.Count - limit)))
        {
            target.History.Add(version);
        }
    }

    private static long Second(DateTime time) => time.Ticks / TimeSpan.TicksPerSecond;
}
