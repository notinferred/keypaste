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
    /// whole, as it does in KeePass and KeePassXC, and what it drops is in the revision just made. A revision that says
    /// nothing leaves the entry its own: all its settings where another program kept it without any custom data, and its field
    /// types where it holds none; and a field marked Secret since stays one (<see cref="KeepTypes"/>). Since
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
        PwEntry version = pwEntry.History.GetAt(order[index]);
        bool saysNoSettings = HoldsNoCustomData(version);
        List<StoredField>? versionTypes = DataOf(version, pwEntry, HoldsNoCustomData) is { } telling ? ReadStored(telling) : null;
        pwEntry.RestoreFromBackup(order[index], null);
        PwEntry replaced = pwEntry.History.GetAt(pwEntry.History.UCount - 1);
        TrimHistory(pwEntry);

        if (saysNoSettings)
        {
            // The links to projects are settled below, and the types joined next.
            foreach (KeyValuePair<string, string> item in replaced.CustomData.Where(item => item.Key is not (Projects.ItemIdentity.CustomDataKey or _fieldLayout)))
            {
                pwEntry.CustomData.Set(item.Key, item.Value);
            }
        }

        KeepAddressMark(pwEntry);
        KeepTypes(pwEntry, replaced, former, versionTypes);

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

    /// <summary>Whether a version was kept without its custom data, as KeePassXC keeps one, whatever a merge has written on it since.</summary>
    private static bool HoldsNoCustomData(PwEntry version) =>
        version.CustomData.All(item => item.Key is PwEntry.KeptVersionKey or PwEntry.LegacyKeptVersionKey or Projects.ItemIdentity.CustomDataKey);

    /// <summary>
    /// Gives a restored entry the types of <paramref name="replaced"/>, the entry as it was: all of them where the restored version holds
    /// none, and otherwise a Secret somebody marked, and any other type that hides its field where the version holds the same value, under a
    /// name the field had before too, with its protection. A type given to another value, or guessed of one, says nothing of the version's.
    /// A stricter type the version's own value had comes back with it (<see cref="TakesThePlaceOf"/>), told by the next version where
    /// KeePassXC kept this one without.
    /// </summary>
    private static void KeepTypes(PwEntry entry, PwEntry replaced, FormerNames former, List<StoredField>? versionTypes)
    {
        List<StoredField> own = ReadStored(replaced) ?? [];
        List<StoredField>? restored = ReadStored(entry);
        List<(StoredField Field, string Source)> hiding =
        [
            .. own.Select(field => (field, field.Name))
                .Concat(own.SelectMany(field => former.Names.GetValueOrDefault(field.Name, []).Select(name => (field with { Name = name }, field.Name))))
                .Where(pair => pair.Item1.Type is not null && !IsShown(pair.Item1) && IsHeld(entry, pair.Item1.Name))
                .Where(pair => restored is null || IsMarkedSecret(pair.Item1) || (HoldsSameValue(pair.Item1.Name, pair.Item2) && !restored.Exists(field => field.Name == pair.Item1.Name && IsMarkedSecret(field))))
                .Where(pair => Goes(pair.Item1, pair.Item2))
                .DistinctBy(pair => pair.Item1.Name, StringComparer.Ordinal),
        ];
        List<StoredField> kept =
        [
            .. hiding.Select(pair => pair.Field),
            .. restored is null
                ? own.Where(field => !hiding.Exists(pair => pair.Field.Name == field.Name)).Select(field => IsHeld(entry, field.Name) && !Goes(field, field.Name) ? RecordOf(versionTypes, field.Name)!.Value : field)
                    .Concat((versionTypes ?? []).Where(field => field.Type is not null && IsHeld(entry, field.Name) && RecordOf(own, field.Name) is null && !hiding.Exists(pair => pair.Field.Name == field.Name)))
                : [],
        ];

        if (kept.Count == 0)
        {
            return;
        }

        List<StoredField> order = restored ?? own;
        WriteStored(entry, [.. order.Select(field => kept.Find(type => type.Name == field.Name) is { Name: not null } type ? type with { Later = type.Type == field.Type ? field.Later : type.Later } : field), .. kept.Where(type => !order.Exists(field => field.Name == type.Name))]);
        PruneLayout(entry);

        foreach ((StoredField field, string source) in hiding)
        {
            if (replaced.Strings.Get(source) is { IsProtected: true } && entry.Strings.Get(field.Name) is { IsProtected: false } value)
            {
                entry.Strings.Set(field.Name, value.WithProtection(true));
            }
        }

        static bool IsMarkedSecret(StoredField field) => field.Guessed != true && field.Type is { } token && FieldTypes.Read(token) is (FieldType.Secret, false);

        bool Goes(StoredField field, string source) => TakesThePlaceOf(field, RecordOf(versionTypes, field.Name), HoldsSameValue(field.Name, source), entry);

        bool HoldsSameValue(string name, string source) => replaced.Strings.Get(source) is { } value && entry.Strings.Get(name)!.Equals(value, false);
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

    /// <summary>The version the one entry with this name is now, or null when there is none.</summary>
    /// <remarks>Its custom data is left out, since KeePassXC keeps none in the versions it writes.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal HeldVersion? VersionOf(EntryName name, byte[] key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        using ContentDigests digests = new(key);
        return new HeldVersion(found.Entry.Uuid.ToHexString(), digests.OfHistoryCopy(found.Entry));
    }

    /// <summary>Whether the entry is in the vault, Trash included, and is that version neither now nor in its history.</summary>
    internal bool Lacks(HeldVersion version, byte[] key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<PwEntry> entries = EntriesOf(version);

        using ContentDigests digests = new(key);
        return entries.Count > 0 && !entries.SelectMany(entry => entry.History.Append(entry)).Any(held => Is(held, version, digests));
    }

    /// <summary>Whether the one entry with the version's UUID is that version now.</summary>
    internal bool IsCurrent(HeldVersion version, byte[] key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        using ContentDigests digests = new(key);
        return EntriesOf(version) is [var entry] && Is(entry, version, digests);
    }

    /// <summary>The position in <see cref="ReadHistory"/>'s order of that version, whole rather than a copy kept without custom data where it has both, or null when the one entry with its UUID holds none.</summary>
    internal int? RevisionOf(HeldVersion version, byte[] key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (EntriesOf(version) is not [var entry])
        {
            return null;
        }

        using ContentDigests digests = new(key);
        uint[] order = HistoryNewestFirst(entry);
        List<int> held = [.. Enumerable.Range(0, order.Length).Where(index => Is(entry.History.GetAt(order[index]), version, digests))];
        return held.Count == 0 ? null : held.OrderBy(index => HoldsNoCustomData(entry.History.GetAt(order[index]))).First();
    }

    // A file can hold one UUID twice, which the format forbids and opening does not refuse.
    private List<PwEntry> EntriesOf(HeldVersion version)
    {
        PwUuid uuid = new(Convert.FromHexString(version.Uuid));
        return [.. _database.RootGroup.GetEntries(true).Where(entry => entry.Uuid.Equals(uuid))];
    }

    private static bool Is(PwEntry entry, HeldVersion version, ContentDigests digests) => digests.OfHistoryCopy(entry).AsSpan().SequenceEqual(version.Digest);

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
