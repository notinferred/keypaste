extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Utility;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // Edits made in one go are stamped a second apart, so a second later is already another version.
    private static readonly TimeSpan _oneMoment = TimeSpan.FromSeconds(1);

    /// <summary>The one entry's versions with what changed in each, the current one first, then as <see cref="ReadHistory"/> orders them; null when there is no such entry.</summary>
    /// <remarks>
    /// A version a merge kept (<see cref="PwEntry.IsKeptVersion"/>) was made from none of those beside it, so nothing is said of it and the
    /// versions around it are compared without it. The item's next edit takes that mark away (<see cref="PwEntry.CreateBackup(PwDatabase)"/>), and
    /// the version is then compared with the one before it in the history, which may come from the other copy.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<ItemVersion>? ReadVersions(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        List<PwEntry> versions = [found.Entry, .. HistoryNewestFirst(found.Entry).Select(found.Entry.History.GetAt)];

        return [.. versions.Select(VersionAt)];

        ItemVersion VersionAt(PwEntry version, int position)
        {
            ItemVersion said = new(version.LastModificationTime, []);

            if (version.IsKeptVersion)
            {
                return said with { IsFromMerge = true };
            }

            if (versions.Skip(position + 1).FirstOrDefault(older => !older.IsKeptVersion) is not { } before)
            {
                return said with { IsOldest = true, IsCreation = (version.LastModificationTime - found.Entry.CreationTime).Duration() < _oneMoment };
            }

            return said with
            {
                Changes = Changes(before, version),
                TagsChanged = !TagsOf(before).SequenceEqual(TagsOf(version), StringComparer.Ordinal),
                OtherDetailsChanged = !SameBesideFields(before, version),
            };
        }
    }

    private static List<FieldChange> Changes(PwEntry before, PwEntry after)
    {
        List<string> held = NamesIn(before);
        List<string> holds = NamesIn(after);
        List<string> gone = [.. held.Except(holds, StringComparer.Ordinal)];
        List<string> come = [.. holds.Except(held, StringComparer.Ordinal)];
        List<FieldChange> changes = [];

        foreach (string name in holds)
        {
            ProtectedString value = after.Strings.GetSafe(name);

            if (held.Contains(name, StringComparer.Ordinal))
            {
                if (!SameText(before.Strings.GetSafe(name), value))
                {
                    changes.Add(new FieldChange(FieldChangeKind.Changed, name));
                }
            }

            // A standard field's name is KeePass's, so only a custom field is renamed; two empty ones have nothing in common to tell it by, and
            // of two fields that hold the value, neither can be told to be the one.
            else if (!PwDefs.IsStandardField(name) && !value.IsEmpty
                && Holding(before, gone, value) is [var from] && Holding(after, come, value).Count == 1)
            {
                gone.Remove(from);
                changes.Add(new FieldChange(FieldChangeKind.Renamed, name, from));
            }
            else
            {
                changes.Add(new FieldChange(FieldChangeKind.Added, name));
            }
        }

        changes.AddRange(gone.Select(name => new FieldChange(FieldChangeKind.Removed, name)));
        changes.AddRange(FilesInShownOrder(after)
            .Where(file => before.Binaries.Get(file.Key) is not { } older || !older.Equals(file.Value, false))
            .Select(file => new FieldChange(before.Binaries.Get(file.Key) is null ? FieldChangeKind.Added : FieldChangeKind.Changed, file.Key) { IsAttachment = true }));
        changes.AddRange(FilesInShownOrder(before).Where(file => after.Binaries.Get(file.Key) is null).Select(file => new FieldChange(FieldChangeKind.Removed, file.Key) { IsAttachment = true }));
        return changes;

        static List<string> Holding(PwEntry entry, List<string> names, ProtectedString value) =>
            [.. names.Where(name => !PwDefs.IsStandardField(name) && SameText(entry.Strings.GetSafe(name), value))];

        // A standard field is there in every entry, so it counts as held once it holds something; an empty custom field is still a field.
        static List<string> NamesIn(PwEntry entry) =>
        [
            .. PwDefs.GetStandardFields().Where(name => Holds(entry, name)),
            .. FieldsOf(entry).Select(field => field.Name),
        ];
    }

    /// <summary>Whether two versions are the same but for their fields, attachments, tags and times.</summary>
    private static bool SameBesideFields(PwEntry one, PwEntry other)
    {
        // KeePassXC keeps no custom data in the versions it writes, so a version without any doesn't tell whether it changed.
        bool bothTell = one.CustomData.Count > 0 && other.CustomData.Count > 0;

        return Bare(one).EqualsEntry(Bare(other), PwCompareOptions.IgnoreParentGroup | PwCompareOptions.IgnoreTimes | PwCompareOptions.IgnoreHistory, MemProtCmpMode.None);

        PwEntry Bare(PwEntry entry)
        {
            PwEntry copy = entry.CloneDeep();
            copy.Strings.Clear();
            copy.Binaries.Clear();
            copy.Tags = [];
            copy.CustomData.Remove(_keePassXcStamp);
            copy.CustomData.Remove(ItemKinds.CustomDataKey);

            if (!bothTell)
            {
                foreach (string key in copy.CustomData.Select(item => item.Key).ToList())
                {
                    copy.CustomData.Remove(key);
                }
            }

            return copy;
        }
    }

    /// <summary>Whether two values are the same text, a line end written either way counting the same, since a saved file keeps one form. The copies read are cleared.</summary>
    private static bool SameText(ProtectedString one, ProtectedString other)
    {
        char[] left = one.ReadChars();
        char[] right = [];

        try
        {
            right = other.ReadChars();
            return Unwrapped(left).SequenceEqual(Unwrapped(right));
        }
        finally
        {
            MemUtil.ZeroArray(left);
            MemUtil.ZeroArray(right);
        }

        // In the copy's own room, so no further copy is made.
        static ReadOnlySpan<char> Unwrapped(char[] text)
        {
            var length = 0;

            for (var at = 0; at < text.Length; at++)
            {
                if (text[at] != '\r' || at + 1 == text.Length || text[at + 1] != '\n')
                {
                    text[length++] = text[at];
                }
            }

            return text.AsSpan(0, length);
        }
    }
}
