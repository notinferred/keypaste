extern alias KeePass;

using System.Buffers;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Utility;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Returns the history of the one entry with this name, newest first, or null when
    /// the vault holds no entry of that name.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<EntryRevision>? ReadHistory(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        uint[] order = HistoryNewestFirst(found.Entry);
        var revisions = new EntryRevision[order.Length];

        for (var index = 0; index < order.Length; index++)
        {
            PwEntry revision = found.Entry.History.GetAt(order[index]);
            revisions[index] = new EntryRevision(
                index, revision.LastModificationTime, Read(revision, PathOf(found.Group)!), TagsOf(revision), ShownFieldsOf(revision, found.Entry))
            {
                Notes = NotesFieldOf(revision),
            };
        }

        return revisions;
    }

    /// <summary>What a custom field held in a revision, by <see cref="ReadHistory"/>'s order, or null.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal string? ReadRevisionField(EntryName name, int index, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (PwDefs.IsStandardField(field) || Locate(name) is not { } found)
        {
            return null;
        }

        uint[] order = HistoryNewestFirst(found.Entry);
        return index >= 0 && index < order.Length ? found.Entry.History.GetAt(order[index]).Strings.Get(field)?.ReadString() : null;
    }

    /// <summary>When the one entry with this name was created and last modified, and when it expires, or null when there is none.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal EntryTimes? ReadTimes(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        return new EntryTimes(
            new DateTimeOffset(DateTime.SpecifyKind(found.Entry.CreationTime, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(found.Entry.LastModificationTime, DateTimeKind.Utc)),
            found.Entry.Expires ? new DateTimeOffset(TimeUtil.ToUtc(found.Entry.ExpiryTime, true)) : null);
    }

    /// <summary>Puts the revision at this position in <see cref="ReadHistory"/>'s order back as the
    /// entry's current values.</summary>
    /// <returns>The number of entries restored: 0 if nothing matched, otherwise 1.</returns>
    /// <remarks>
    /// The value being replaced becomes a history item rather than being lost,
    /// which is what <c>RestoreFromBackup</c> does, trimmed to the vault's history limits as <see cref="KeepRevision"/> trims.
    /// The entry is mutated in place, so it keeps its UUID, but <c>RestoreFromBackup</c> assigns the
    /// revision's strings, attachments, custom data, tags and auto-type: the entry becomes the revision
    /// whole, as it does in KeePass and KeePassXC, and what it drops is in the revision just made. Since
    /// that puts back the revision's project tags, a front end first asks what <see cref="ProjectTagChange.Restoring"/>
    /// says whenever they differ from the entry's.
    /// </remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The entry has no revision at that position. Nothing is changed.
    /// </exception>
    internal int RestoreRevision(EntryName name, int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return 0;
        }

        // Resolved before the restore's own backup can evict the item at this raw position.
        uint[] order = HistoryNewestFirst(found.Entry);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, order.Length);

        PwEntry pwEntry = found.Entry;

        // A revision is values, never identity, so the restore keeps the current title.
        string title = ReadField(pwEntry, PwDefs.TitleField);
        DateTime accessed = pwEntry.LastAccessTime;
        ulong used = pwEntry.UsageCount;

        HiddenNotes hidden = HiddenNotesOf(pwEntry);
        FormerNames former = FormerNamesOf(pwEntry);
        pwEntry.RestoreFromBackup(order[index], null);
        TrimHistory(pwEntry);

        // A version KeePassXC kept holds no custom data, so a note hidden now stays hidden whatever the version says.
        WriteHiddenNotes(pwEntry, hidden.With(HiddenNotesOf(pwEntry)));

        // The version may hold a field under another name than what was said of it since.
        WriteFormerNames(pwEntry, former.With(FormerNamesOf(pwEntry)));

        SetField(pwEntry, PwDefs.TitleField, title);

        // Nor its old use: the person's copies stay counted.
        pwEntry.LastAccessTime = accessed;
        pwEntry.UsageCount = used;

        // Written down now, since the version whose links are newer leaves the history in time.
        if (ReadMemberships().Settled(Identify(pwEntry)) is { } settled)
        {
            WriteIdentity(pwEntry, settled);
        }

        // The restore assigned the revision's old times back.
        MarkEdited(pwEntry);
        return 1;
    }

    /// <summary>The raw history positions of one entry, newest first.</summary>
    /// <remarks>
    /// <para>
    /// The one ordering rule, so a read and a restore cannot reach different answers about the same
    /// index — the shape of the duplicate-name defect in entry identity.
    /// </para>
    /// <para>
    /// <b>Position is the rule, not the timestamp.</b> A backup is appended at the end of the list and
    /// read back in document order, so the later position is the later write, which is how KeePass and
    /// KeePassXC list history. A timestamp is only the clock of the device that wrote it: after an edit
    /// from a device whose clock was behind, it would put an older revision first, and KDBX4's whole
    /// seconds make revisions written inside one second tie.
    /// </para>
    /// </remarks>
    private static uint[] HistoryNewestFirst(PwEntry entry)
    {
        return Enumerable.Range(0, (int)entry.History.UCount)
            .Reverse()
            .Select(position => (uint)position)
            .ToArray();
    }

    /// <summary>Keeps the entry as it is as its newest revision, and says whether the vault's history limits kept it.</summary>
    /// <remarks>
    /// The earliest written revisions are dropped while the history holds more than the vault's item limit or bytes than its size limit,
    /// 6 MiB unless the vault says otherwise, attachments counted in every revision that holds them, so a revision larger than
    /// the size limit is dropped at once, as KeePassXC drops it.
    /// </remarks>
    private bool BackUp(PwEntry entry)
    {
        entry.CreateBackup(null);
        PwEntry revision = entry.History.GetAt(entry.History.UCount - 1);
        TrimHistory(entry);
        return entry.History.IndexOf(revision) >= 0;
    }

    /// <summary>Whether the next edit of an entry would leave it as it is now in its history, by the same rule <see cref="BackUp"/> keeps it by; nothing is changed.</summary>
    /// <returns>False when the vault's history limits would drop that revision at once, or there is no such entry.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool KeepsNextRevision(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && BackUp(found.Entry.CloneDeep());
    }

    /// <summary>Keeps the entry as it is as its newest revision, then trims the history to the vault's limits (<see cref="TrimHistory"/>).</summary>
    private void KeepRevision(PwEntry entry)
    {
        entry.CreateBackup(null);
        TrimHistory(entry);
    }

    /// <summary>
    /// Drops the earliest written revisions, by position, while the history holds more than the vault's item limit or bytes than its
    /// size limit, never one a merge kept.
    /// </summary>
    /// <remarks>
    /// Position, as <see cref="HistoryNewestFirst"/> orders history; KeePassLib's own trimming drops the earliest timestamp, which after
    /// an edit from a device whose clock was behind is not the earliest revision.
    /// </remarks>
    private void TrimHistory(PwEntry entry)
    {
        int items = _database.HistoryMaxItems;
        long size = _database.HistoryMaxSize;

        while (items >= 0 && entry.History.UCount > (uint)items && DropEarliest(entry))
        {
        }

        while (size >= 0 && entry.History.Aggregate(0UL, (total, revision) => total + revision.GetSize()) > (ulong)size && DropEarliest(entry))
        {
        }
    }

    private static bool DropEarliest(PwEntry entry)
    {
        for (uint position = 0; position < entry.History.UCount; position++)
        {
            if (!entry.History.GetAt(position).CustomData.Exists(PwEntry.KeptVersionKey))
            {
                entry.History.RemoveAt(position);
                return true;
            }
        }

        return false;
    }
}
