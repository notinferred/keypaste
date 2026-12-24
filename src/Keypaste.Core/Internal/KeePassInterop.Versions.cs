extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Utility;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // KDBX keeps whole seconds, and another program may stamp the two times of one moment on either side of one.
    private static readonly TimeSpan _oneMoment = TimeSpan.FromSeconds(1);

    /// <summary>The one entry's versions with what changed in each, the current one first, then as <see cref="ReadHistory"/> orders them; null when there is no such entry.</summary>
    /// <remarks>
    /// A version a merge kept from another copy of the vault (<see cref="PwEntry.IsKeptVersion"/>) came from no version listed here, so nothing is
    /// said of it and the versions around it are compared without it. Only strings, attachments and tags are compared.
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

        return [.. versions.Select((version, position) => version.IsKeptVersion
            ? new ItemVersion(version.LastModificationTime, []) { IsFromMerge = true }
            : versions.Skip(position + 1).FirstOrDefault(older => !older.IsKeptVersion) is { } before
                ? new ItemVersion(version.LastModificationTime, Changes(before, version)) { TagsChanged = !TagsOf(before).SequenceEqual(TagsOf(version), StringComparer.Ordinal) }
                : new ItemVersion(version.LastModificationTime, []) { IsOldest = true, IsCreation = (version.LastModificationTime - found.Entry.CreationTime).Duration() <= _oneMoment })];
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
        changes.AddRange(after.Binaries
            .Where(file => before.Binaries.Get(file.Key) is not { } older || !older.Equals(file.Value, false))
            .Select(file => new FieldChange(before.Binaries.Get(file.Key) is null ? FieldChangeKind.Added : FieldChangeKind.Changed, file.Key)));
        changes.AddRange(before.Binaries.Where(file => after.Binaries.Get(file.Key) is null).Select(file => new FieldChange(FieldChangeKind.Removed, file.Key)));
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

    /// <summary>Whether two values are the same text, a line end written either way counting the same, since a saved file keeps one form. The copies read are cleared.</summary>
    private static bool SameText(ProtectedString one, ProtectedString other)
    {
        char[] left = one.ReadChars();
        char[] right = other.ReadChars();

        try
        {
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
