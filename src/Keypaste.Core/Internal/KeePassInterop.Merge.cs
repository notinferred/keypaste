extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Interfaces;
using KeePass::KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>What keypaste keeps of the vault as it is now, for a later merge to read lineage from.</summary>
    /// <param name="key">The per-unlock key the content digests are keyed with, which stays the caller's.</param>
    /// <param name="fingerprint">Gets each entry's line of <see cref="Fingerprint"/> under the same key, so a save reads its items once for both; null for none.</param>
    /// <returns>Each group's and entry's parent, <c>LocationChanged</c>, keyed content digest and whether it was recycled, and the tombstones; no plaintext.</returns>
    internal MergeBase TakeBase(byte[] key, List<string>? fingerprint = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        using ContentDigests digests = new(key);
        PwGroup? bin = Bin();

        Dictionary<PwUuid, BaseGroup> groups = new();
        foreach (PwGroup group in GroupsOf(_database))
        {
            groups[group.Uuid] = new BaseGroup(group.ParentGroup?.Uuid ?? PwUuid.Zero, group.LocationChanged, digests.Of(group), IsRecycled(group, bin), group.LastModificationTime, digests.OfDetails(group))
            {
                LaterData = LaterDataOf(group.CustomData).ToDictionary(item => item.Key, item => digests.Of(item.Value), StringComparer.Ordinal),
            };
        }

        Dictionary<PwUuid, BaseEntry> entries = new();
        foreach (PwEntry entry in _database.RootGroup.GetEntries(true))
        {
            var (whole, historyCopy) = digests.OfBoth(entry);
            fingerprint?.Add(FingerprintLine(entry, whole));
            entries[entry.Uuid] = new BaseEntry(entry.ParentGroup.Uuid, entry.LocationChanged, whole, IsRecycled(entry, bin), historyCopy, [.. entry.History.Where(version => version.IsKeptVersion).Select(digests.Of)]);
        }

        HashHandOvers += digests.HandOvers;
        return new MergeBase(key, groups, entries, Deletions(_database), _database.RootGroup.CustomData.Get(SmartGroups.CustomDataKey));
    }

    /// <summary>How many times <see cref="TakeBase"/> handed the hash a run of bytes. A test seam.</summary>
    internal int HashHandOvers { get; private set; }

    /// <summary>Whether <paramref name="open"/> is the vault this file holds, by its root group.</summary>
    internal bool IsSameVaultAs(KeePassInterop open) => open._database.RootGroup.Uuid.Equals(_database.RootGroup.Uuid);

    /// <summary>Merges the open copy into this fresh parse of its file, which becomes the result.</summary>
    /// <param name="open">The open copy, which nothing here changes.</param>
    /// <param name="lineage">What the open copy keeps of the file it last read or wrote.</param>
    /// <param name="report">What the merge did, by name and never by value, when it merged.</param>
    /// <param name="forked">Whether <paramref name="lineage"/> is the open copy itself, as a conflicted copy's is, and so says nothing of what the file had seen.</param>
    /// <returns>Whether it merged; a refusal changes neither copy.</returns>
    internal VaultMergeOutcome MergeFrom(KeePassInterop open, MergeBase lineage, out VaultMergeReport? report, bool forked = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ObjectDisposedException.ThrowIf(open._disposed, open);

        report = null;

        if (!IsSameVaultAs(open))
        {
            return VaultMergeOutcome.AnotherVault;
        }

        if (HoldsDuplicateUuids(open._database) || HoldsDuplicateUuids(_database))
        {
            return VaultMergeOutcome.DuplicateUuids;
        }

        using Merger merger = new(open, this, lineage, forked);
        report = merger.Run();
        _saveCount = new[] { _saveCount, open._saveCount }.Max();
        return VaultMergeOutcome.Merged;
    }

    /// <summary>The root group and every group beneath it, each before its own groups.</summary>
    private static List<PwGroup> GroupsOf(PwDatabase database) => [database.RootGroup, .. database.RootGroup.GetGroups(true)];

    /// <summary>Each tombstone's UUID with the latest deletion recorded for it.</summary>
    private static Dictionary<PwUuid, DateTime> Deletions(PwDatabase database)
    {
        Dictionary<PwUuid, DateTime> deletions = new();
        foreach (PwDeletedObject tombstone in database.DeletedObjects)
        {
            if (!deletions.TryGetValue(tombstone.Uuid, out DateTime known) || tombstone.DeletionTime > known)
            {
                deletions[tombstone.Uuid] = tombstone.DeletionTime;
            }
        }

        return deletions;
    }

    /// <summary>Whether an object sits in the recycle bin or in a group inside it.</summary>
    private static bool IsRecycled(IStructureItem item, PwGroup? bin) =>
        bin is not null && item.ParentGroup is { } parent && (ReferenceEquals(parent, bin) || parent.IsContainedIn(bin));

    /// <summary>Whether two of the vault's objects share a UUID, which KeePass's format forbids.</summary>
    private static bool HoldsDuplicateUuids(PwDatabase database)
    {
        HashSet<PwUuid> seen = [];
        return GroupsOf(database).Exists(group => !seen.Add(group.Uuid))
            || database.RootGroup.GetEntries(true).Any(entry => !seen.Add(entry.Uuid));
    }

    /// <summary>A time in the whole seconds KDBX keeps it in.</summary>
    private static long Second(DateTime time) => time.Ticks / TimeSpan.TicksPerSecond;

    /// <summary>The second after the latest of <paramref name="times"/>.</summary>
    private static DateTime After(IEnumerable<DateTime> times)
    {
        long second = Math.Min(times.Max(Second), (DateTime.MaxValue.Ticks / TimeSpan.TicksPerSecond) - 1);
        return new DateTime((second + 1) * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    private static bool Same(byte[] digest, byte[] other) => digest.AsSpan().SequenceEqual(other);

    /// <summary>What keypaste keeps of the file it last read or wrote, for a merge's lineage.</summary>
    /// <param name="Key">The per-unlock key its digests are keyed with.</param>
    /// <param name="Groups">Each group by UUID.</param>
    /// <param name="Entries">Each entry by UUID.</param>
    /// <param name="Deletions">Each tombstone's UUID and latest deletion.</param>
    /// <param name="SmartGroups">The smart groups as the root group's custom data held them, which a merge reads each one's change from; null for none.</param>
    internal sealed record MergeBase(
        byte[] Key,
        IReadOnlyDictionary<PwUuid, BaseGroup> Groups,
        IReadOnlyDictionary<PwUuid, BaseEntry> Entries,
        IReadOnlyDictionary<PwUuid, DateTime> Deletions,
        string? SmartGroups);

    /// <summary>One object as the base keeps it.</summary>
    /// <param name="Parent">Its group's UUID, zero for the root group.</param>
    /// <param name="LocationChanged">When it was last moved.</param>
    /// <param name="Digest">Its content's keyed digest.</param>
    /// <param name="Recycled">Whether it was in the recycle bin.</param>
    internal abstract record BaseRecord(PwUuid Parent, DateTime LocationChanged, byte[] Digest, bool Recycled);

    /// <summary>One entry as the base keeps it, with its digest as the version KeePassXC would keep of it and those of the versions a merge had kept in its history.</summary>
    internal sealed record BaseEntry(PwUuid Parent, DateTime LocationChanged, byte[] Digest, bool Recycled, byte[] HistoryCopyDigest, IReadOnlyList<byte[]> Kept)
        : BaseRecord(Parent, LocationChanged, Digest, Recycled);

    /// <summary>One group as the base keeps it, with when it was last changed, which an edit of an item in it dates too, and its digest without that date or what viewing it changes.</summary>
    internal sealed record BaseGroup(PwUuid Parent, DateTime LocationChanged, byte[] Digest, bool Recycled, DateTime Changed, byte[] DetailsDigest)
        : BaseRecord(Parent, LocationChanged, Digest, Recycled)
    {
        /// <summary>The digest of each value a later keypaste keeps on it, by its key.</summary>
        internal IReadOnlyDictionary<string, byte[]> LaterData { get; init; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    }

    /// <summary>One version in an entry's history as a merge builds it.</summary>
    /// <param name="Entry">The version.</param>
    /// <param name="Digest">Its content's keyed digest, its second included.</param>
    /// <param name="Kept">Whether a merge moved it there, so no trimming removes it before the entry's next edit.</param>
    private sealed record HistoryVersion(PwEntry Entry, byte[] Digest, bool Kept);

    /// <summary>One merge of the open copy into a fresh parse of its file, which becomes the result.</summary>
    /// <remarks>"Mine" is the open copy, read and never changed; "theirs" is the file's, inside which the result is built.</remarks>
    private sealed partial class Merger : IDisposable
    {
        private readonly KeePassInterop _open;
        private readonly KeePassInterop _file;
        private readonly PwDatabase _mine;
        private readonly PwDatabase _result;
        private readonly MergeBase _base;
        private readonly ContentDigests _digests;
        private readonly ContentDigests _ties;
        private readonly Dictionary<PwUuid, PwGroup> _myGroups;
        private readonly Dictionary<PwUuid, PwEntry> _myEntries;
        private readonly HashSet<PwUuid> _theirGroups;
        private readonly Dictionary<PwUuid, PwEntry> _theirEntries;
        private readonly Dictionary<PwUuid, PwGroup> _groups;
        private readonly Dictionary<PwUuid, DateTime> _myDeletions;
        private readonly Dictionary<PwUuid, DateTime> _theirDeletions;
        private readonly HashSet<PwUuid> _theirPairs;
        private readonly PwGroup? _myBin;
        private readonly PwGroup? _theirBin;
        private readonly List<(PwEntry Entry, bool MineCurrent, bool LeftOut)> _conflicts = [];
        private readonly List<PwEntry> _combined = [];
        private readonly List<PwEntry> _taken = [];
        private readonly List<MergeKeptItem> _kept = [];
        private readonly List<(PwGroup Group, string LostName)> _renamed = [];
        private readonly List<string> _replacedSmartGroups = [];
        private readonly List<string> _unkeptSmartGroups = [];

        private readonly List<MergeRemovedItem> _removed = [];
        private readonly List<MergeSmartGroup> _smartGroupOutcomes = [];

        // What a forked copy's merge did about places, each with the name it had before when the merge recycled or removed it.
        private readonly List<(IStructureItem Item, EntryName? Before, MergePlaceOutcome Outcome)> _places = [];

        // What the file holds that a forked copy may not have seen, so the copy's recycling of a folder around it is not followed.
        private readonly HashSet<PwUuid> _unseen = [];

        // The second of the latest change a forked copy and the file share, before which each seems to have seen the other's changes; null when not forked.
        private readonly long? _sharedUntil;

        // The file's smart groups before its root group can take the open copy's custom data whole.
        private readonly string? _theirSmartGroups;

        // Each old .env item either copy's upgrade split into items of its variables' own.
        private readonly HashSet<Guid> _splitHomes;

        // A history version keeps its content through a merge but for Hold's mark, which digests leave out, so its digests are taken once.
        private readonly Dictionary<PwEntry, byte[]> _versionDigests = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<PwEntry, byte[]> _versionHistoryCopyDigests = new(ReferenceEqualityComparer.Instance);

        // The file's entries' digests from before the merge, each valid until that entry's own merge reads it and changes it.
        private readonly Dictionary<PwEntry, byte[]> _unmergedDigests = new(ReferenceEqualityComparer.Instance);

        internal Merger(KeePassInterop open, KeePassInterop file, MergeBase lineage, bool forked)
        {
            _open = open;
            _file = file;
            _mine = open._database;
            _result = file._database;
            _base = lineage;
            _digests = new ContentDigests(lineage.Key);
            _ties = new ContentDigests([.. "keypaste tie 1"u8]);
            _myGroups = GroupsOf(_mine).ToDictionary(group => group.Uuid);
            _myEntries = _mine.RootGroup.GetEntries(true).ToDictionary(entry => entry.Uuid);
            _groups = GroupsOf(_result).ToDictionary(group => group.Uuid);
            _theirGroups = [.. _groups.Keys];
            _theirEntries = _result.RootGroup.GetEntries(true).ToDictionary(entry => entry.Uuid);
            _myDeletions = Deletions(_mine);
            _theirDeletions = Deletions(_result);
            _theirPairs = [.. _theirDeletions.Keys.Where(id => _theirGroups.Contains(id) || _theirEntries.ContainsKey(id))];
            _myBin = open.Bin();
            _theirBin = file.Bin();
            _theirSmartGroups = _result.RootGroup.CustomData.Get(SmartGroups.CustomDataKey);
            _sharedUntil = forked ? SharedUntil() : null;
            _splitHomes = forked ? [.. open.ReadEnvReadings().Keys, .. file.ReadEnvReadings().Keys] : [];
        }

        public void Dispose()
        {
            _digests.Dispose();
            _ties.Dispose();
        }

        /// <summary>Builds the result and says what it did.</summary>
        internal VaultMergeReport Run()
        {
            byte[] before = StateOf(_result, _unmergedDigests);

            MergeGroups();
            MergeSmartGroups();
            AdoptMyBin();
            MergeEntries();
            RecycleForkedGroups();
            EmptyMyBin();
            RemoveDeletedGroups();
            MergeDeletions();
            CarryIcons();

            List<MergeConflict> conflicts = [];
            foreach ((PwEntry entry, bool mineCurrent, bool leftOut) in _conflicts)
            {
                EntryName name = NameIn(_file, entry);
                if (!ReservedGroups.IsReserved(name.GroupPath))
                {
                    conflicts.Add(new MergeConflict(name, mineCurrent) { LeftOut = leftOut });
                }
            }

            List<MergeRenamedGroup> renamed = [];
            foreach ((PwGroup group, string lost) in _renamed)
            {
                if (_file.PathOf(group) is { } path && !ReservedGroups.IsReserved(path))
                {
                    renamed.Add(new MergeRenamedGroup(path, lost));
                }
            }

            return new VaultMergeReport(!Same(before, StateOf(_result, currentDigests: null)), conflicts, [.. _kept], renamed)
            {
                Combined = [.. _combined.Select(entry => NameIn(_file, entry)).Where(name => !ReservedGroups.IsReserved(name.GroupPath))],
                Taken = [.. _taken.Select(entry => NameIn(_file, entry)).Where(name => !ReservedGroups.IsReserved(name.GroupPath))],
                Removed = [.. _removed],
                Places = [.. PlacesReported()],
                SmartGroups = [.. _smartGroupOutcomes],
                ReplacedSmartGroups = [.. _replacedSmartGroups],
                UnkeptSmartGroups = [.. _unkeptSmartGroups],
            };
        }

        /// <summary>
        /// Merges the smart groups one by one, since the root group's content merges whole: a smart group one copy added survives the other
        /// copy's later save, one deleted stays deleted, and the later of two changes wins.
        /// </summary>
        private void MergeSmartGroups()
        {
            var mine = ReadSmartGroups(_mine.RootGroup.CustomData.Get(SmartGroups.CustomDataKey));
            var theirs = ReadSmartGroups(_theirSmartGroups);

            // A conflicted copy's record this keypaste can't read comes in whole where the vault has none; with one there the copy is not merged at all.
            if (_sharedUntil is not null && string.IsNullOrWhiteSpace(_theirSmartGroups) && !SmartGroups.IsReadable(_mine.RootGroup.CustomData.Get(SmartGroups.CustomDataKey)))
            {
                _result.RootGroup.CustomData.Set(SmartGroups.CustomDataKey, _mine.RootGroup.CustomData.Get(SmartGroups.CustomDataKey));
                return;
            }

            // The file's record in such a shape stays whole, and what the open copy changed is named as not kept.
            if (!SmartGroups.IsReadable(_theirSmartGroups))
            {
                _unkeptSmartGroups.AddRange(SmartGroups.Changed(ReadSmartGroups(_base.SmartGroups), mine));
                _result.RootGroup.CustomData.Set(SmartGroups.CustomDataKey, _theirSmartGroups);
                return;
            }

            var merged = _sharedUntil is { } shared
                ? SmartGroups.MergeForked(
                    mine,
                    theirs,
                    new DateTime(Math.Max(shared, 0) * TimeSpan.TicksPerSecond, DateTimeKind.Utc),
                    new DateTime(_file.Now.Ticks, DateTimeKind.Utc),
                    _replacedSmartGroups,
                    _smartGroupOutcomes)
                : SmartGroups.Merge(ReadSmartGroups(_base.SmartGroups), mine, theirs, _replacedSmartGroups);

            if (SmartGroups.Rewrite(merged, _theirSmartGroups) is { } written)
            {
                _result.RootGroup.CustomData.Set(SmartGroups.CustomDataKey, written);
            }
            else
            {
                _result.RootGroup.CustomData.Remove(SmartGroups.CustomDataKey);
            }
        }

        /// <summary>Takes each group both copies hold by the rules for content and place, and adds each only the open copy holds, every parent first.</summary>
        private void MergeGroups()
        {
            List<PwGroup> mine = GroupsOf(_mine);

            foreach (PwGroup group in mine)
            {
                if (_groups.TryGetValue(group.Uuid, out PwGroup? theirs))
                {
                    MergeContent(group, theirs);
                }
                else
                {
                    PwGroup copy = new(false, false) { Uuid = group.Uuid, IsExpanded = group.IsExpanded };
                    copy.AssignProperties(group, false, true);
                    _groups[group.ParentGroup.Uuid].AddGroup(copy, true, false);
                    _groups[copy.Uuid] = copy;

                    if (!_theirDeletions.ContainsKey(copy.Uuid))
                    {
                        NotePlace(copy, null, MergePlaceOutcome.FolderAdded);
                    }
                }
            }

            foreach (PwGroup group in mine.Skip(1))
            {
                if (!_theirGroups.Contains(group.Uuid))
                {
                    continue;
                }

                if (_sharedUntil is null)
                {
                    Place(group, _groups[group.Uuid]);
                }
                else if (!IsRecycled(group, _myBin))
                {
                    PlaceForked(group, _groups[group.Uuid], recycled: false, seen: true);
                }
            }
        }

        /// <summary>A group's content as one whole: a change only the open copy made is its, otherwise the later in whole seconds, the file's on a tie.</summary>
        private void MergeContent(PwGroup mine, PwGroup theirs)
        {
            byte[] myDigest = _digests.Of(mine);
            byte[] theirDigest = _digests.Of(theirs);

            if (Same(myDigest, theirDigest))
            {
                return;
            }

            _base.Groups.TryGetValue(theirs.Uuid, out BaseGroup? known);

            if (known is not null && Same(theirDigest, known.Digest))
            {
                theirs.AssignProperties(mine, false, false);
                return;
            }

            // KDBX keeps no group history, so the file cannot show it descends: time decides, and a changed version that loses is named.
            bool myChange = _sharedUntil is not null || known is null || !Same(myDigest, known.Digest);
            int later = Second(mine.LastModificationTime).CompareTo(Second(theirs.LastModificationTime));
            bool mineWins = later > 0 || (later == 0 && myChange && _ties.Of(mine).AsSpan().SequenceCompareTo(_ties.Of(theirs)) > 0);
            string lost = mineWins ? theirs.Name : mine.Name;
            bool differs = _sharedUntil is not null && !Same(_digests.OfDetails(mine), _digests.OfDetails(theirs));
            LaterHeld laterData = MergedLater(mineWins ? mine : theirs, mineWins ? theirs : mine, known).Held;

            if (mineWins)
            {
                theirs.AssignProperties(mine, false, false);
            }
            else if (differs)
            {
                _unseen.Add(theirs.Uuid);
            }

            // The rest of a group is one copy's whole, but what a later keypaste keeps on it is no part of that choice.
            SetLaterData(theirs.CustomData, laterData.Of(_data)!);

            if (differs && theirs.ParentGroup is not null)
            {
                NotePlace(theirs, null, mineWins ? MergePlaceOutcome.FolderDetailsTaken : MergePlaceOutcome.FolderDetailsKept);
            }

            if ((mineWins || myChange) && theirs.ParentGroup is not null && !string.Equals(lost, theirs.Name, StringComparison.Ordinal))
            {
                _renamed.Add((theirs, lost));
            }
        }

        /// <summary>
        /// Whether the open copy's place wins: the only copy that moved the object since the base, else the later <c>LocationChanged</c>, and
        /// in one second the group that sorts last, so every merge of two moves picks the same. A file whose move is older than the base's was
        /// put there by another copy, so it is no move since.
        /// </summary>
        private static bool MyPlaceWins(PwGroup? myParent, PwGroup? theirParent, IStructureItem mine, IStructureItem theirs, BaseRecord? known)
        {
            bool iMoved = known is null || Moved(mine, known);
            bool theyMoved = known is null || Moved(theirs, known);
            int later = Second(mine.LocationChanged).CompareTo(Second(theirs.LocationChanged));

            return iMoved != theyMoved
                ? iMoved || later > 0
                : later > 0 || (later == 0 && myParent is not null && theirParent is not null && myParent.Uuid.CompareTo(theirParent.Uuid) > 0);
        }

        private static bool Moved(IStructureItem item, BaseRecord known) =>
            !known.Parent.Equals(item.ParentGroup.Uuid) || Second(item.LocationChanged) != Second(known.LocationChanged);

        private void Place(PwGroup mine, PwGroup theirs)
        {
            _base.Groups.TryGetValue(theirs.Uuid, out BaseGroup? known);

            if (!MyPlaceWins(mine.ParentGroup, theirs.ParentGroup, mine, theirs, known))
            {
                return;
            }

            PwGroup target = _groups[mine.ParentGroup.Uuid];

            if (!ReferenceEquals(theirs.ParentGroup, target))
            {
                // A move that would put a group inside itself keeps the file's place.
                if (ReferenceEquals(target, theirs) || target.IsContainedIn(theirs))
                {
                    return;
                }

                theirs.ParentGroup.Groups.Remove(theirs);
                target.AddGroup(theirs, true, false);
            }

            theirs.LocationChanged = mine.LocationChanged;
            theirs.PreviousParentGroup = mine.PreviousParentGroup;
        }

        private void Place(PwEntry mine, PwEntry theirs, BaseRecord? known)
        {
            if (!MyPlaceWins(mine.ParentGroup, theirs.ParentGroup, mine, theirs, known))
            {
                return;
            }

            PwGroup target = _groups[mine.ParentGroup.Uuid];

            if (!ReferenceEquals(theirs.ParentGroup, target))
            {
                theirs.ParentGroup.Entries.Remove(theirs);
                target.AddEntry(theirs, true, false);
            }

            theirs.LocationChanged = mine.LocationChanged;
            theirs.PreviousParentGroup = mine.PreviousParentGroup;
        }

        /// <summary>A copy an earlier keypaste wrote names a kind as that one did, which would read as no group at all.</summary>
        private static IReadOnlyList<SmartGroup> ReadSmartGroups(string? stored) => SmartGroups.ReadAll(KindNameUpgrade.RewriteSmartGroups(stored) ?? stored);

        /// <summary>
        /// Settles where an item or a folder a forked copy has elsewhere goes, and names it. The later place wins, but a move never buries it
        /// in a folder the file recycled, and the copy's recycling is followed only when the copy had seen it as the file has it. Of two places
        /// taken in one second the one outside the recycle bin wins, else the group that sorts last, so every merge of the two picks the same.
        /// </summary>
        /// <param name="mine">It as the copy has it.</param>
        /// <param name="theirs">It in the result.</param>
        /// <param name="recycled">Whether the copy has it in its recycle bin.</param>
        /// <param name="seen">Whether the copy had seen its content, and for a folder everything in it, as the file has them.</param>
        /// <param name="changedSince">Whether the file changed an item after the copy placed it.</param>
        private void PlaceForked(IStructureItem mine, IStructureItem theirs, bool recycled, bool seen, bool changedSince = false)
        {
            PwGroup target = _groups[mine.ParentGroup.Uuid];
            bool binned = IsRecycled(theirs, _theirBin);

            if (IsBin(theirs.Uuid) || IsReservedPlace(mine, theirs))
            {
                return;
            }

            if (ReferenceEquals(theirs.ParentGroup, target) || (recycled && binned))
            {
                // The later move there stays known, as one of an old .env item to the bin is listed for the person by its date.
                if (Second(mine.LocationChanged) > Second(theirs.LocationChanged))
                {
                    MovedWhen(theirs, mine);
                }

                return;
            }

            EntryName before = NameInFile(theirs);
            int order = Second(mine.LocationChanged).CompareTo(Second(theirs.LocationChanged));
            bool later = order > 0 || (order == 0 && !recycled && (binned || target.Uuid.CompareTo(theirs.ParentGroup.Uuid) > 0));

            // Where the copy recycled it from is where the file has it, or the file's last move of it is older than what both share.
            bool follows = later && (recycled
                ? _result.RecycleBinEnabled
                    && (IsSplitHome(theirs) || (seen && (mine.PreviousParentGroup.Equals(theirs.ParentGroup.Uuid) || Second(theirs.LocationChanged) < _sharedUntil)))
                : !ReferenceEquals(target, _theirBin) && !IsRecycled(target, _theirBin));

            // A move that would put a group inside itself keeps the file's place.
            if (!follows || (theirs is PwGroup moved && (ReferenceEquals(target, moved) || target.IsContainedIn(moved))))
            {
                _unseen.Add(theirs.Uuid);
                NotePlace(theirs, null, recycled ? MergePlaceOutcome.KeptFromBin : MergePlaceOutcome.KeptInPlace);
                return;
            }

            if (theirs is PwGroup group)
            {
                group.ParentGroup.Groups.Remove(group);
                target.AddGroup(group, true, false);
            }
            else if (theirs is PwEntry entry)
            {
                entry.ParentGroup.Entries.Remove(entry);
                target.AddEntry(entry, true, false);
            }

            MovedWhen(theirs, mine);

            if (recycled && changedSince)
            {
                Report(before, deletedInFile: false, recycled: true);
                return;
            }

            NotePlace(theirs, before, recycled ? MergePlaceOutcome.Recycled : MergePlaceOutcome.Moved);
        }

        private static void MovedWhen(IStructureItem item, IStructureItem moved)
        {
            if (item is PwGroup group)
            {
                group.LocationChanged = moved.LocationChanged;
                group.PreviousParentGroup = moved.PreviousParentGroup;
            }
            else if (item is PwEntry entry)
            {
                entry.LocationChanged = moved.LocationChanged;
                entry.PreviousParentGroup = moved.PreviousParentGroup;
            }
        }

        /// <summary>
        /// Whether it is an old .env item an upgrade split, whose variables have items of their own that stay. Recycling it in a copy is then
        /// listed for the person as each variable's removal, which leaving it in place would hide.
        /// </summary>
        private bool IsSplitHome(IStructureItem item) => item is PwEntry entry && _splitHomes.Contains(IdOf(entry));

        /// <summary>Recycles each folder a forked copy recycled, once its items are merged, unless the file holds in it something the copy may not have seen.</summary>
        private void RecycleForkedGroups()
        {
            if (_sharedUntil is null)
            {
                return;
            }

            foreach (PwGroup mine in GroupsOf(_mine).Where(group => _theirGroups.Contains(group.Uuid) && IsRecycled(group, _myBin)))
            {
                PwGroup theirs = _groups[mine.Uuid];
                bool seen = !_unseen.Contains(theirs.Uuid)
                    && theirs.GetGroups(true).All(group => !_unseen.Contains(group.Uuid) && _myGroups.TryGetValue(group.Uuid, out PwGroup? known) && IsRecycled(known, _myBin))
                    && theirs.GetEntries(true).All(entry => !_unseen.Contains(entry.Uuid) && _myEntries.TryGetValue(entry.Uuid, out PwEntry? known) && IsRecycled(known, _myBin));

                PlaceForked(mine, theirs, recycled: true, seen);
            }
        }

        private bool IsBin(PwUuid id) => id.Equals(_myBin?.Uuid) || id.Equals(_theirBin?.Uuid);

        private bool IsReservedPlace(IStructureItem mine, IStructureItem theirs) =>
            ReservedGroups.IsReserved(PathIn(_open, mine)) || ReservedGroups.IsReserved(PathIn(_file, theirs));

        /// <summary>A folder's own path, or the path of the folder an entry is in.</summary>
        private static string PathIn(KeePassInterop copy, IStructureItem item) => copy.PathOf(item as PwGroup ?? item.ParentGroup) ?? string.Empty;

        private EntryName NameInFile(IStructureItem item) =>
            item is PwEntry entry ? NameIn(_file, entry) : new EntryName(_file.PathOf(item.ParentGroup) ?? string.Empty, ((PwGroup)item).Name);

        private void NotePlace(IStructureItem item, EntryName? before, MergePlaceOutcome outcome)
        {
            if (_sharedUntil is not null && !IsBin(item.Uuid) && !ReservedGroups.IsReserved(PathIn(_file, item)))
            {
                _places.Add((item, before, outcome));
            }
        }

        /// <summary>What a forked copy's merge did about places, by the names it left them under.</summary>
        private IEnumerable<MergePlace> PlacesReported()
        {
            PwGroup? bin = _file.Bin();

            foreach ((IStructureItem item, EntryName? before, MergePlaceOutcome outcome) in _places)
            {
                // A folder that holds something once merged is named by what it holds.
                bool named = outcome != MergePlaceOutcome.FolderAdded || (_groups.ContainsKey(item.Uuid) && item is PwGroup { Groups.UCount: 0, Entries.UCount: 0 });

                if (named)
                {
                    // An item recycled into a folder that then stayed was only moved.
                    MergePlaceOutcome became = outcome == MergePlaceOutcome.Recycled && !IsRecycled(item, bin) ? MergePlaceOutcome.Moved : outcome;
                    yield return new MergePlace(became is MergePlaceOutcome.Recycled or MergePlaceOutcome.FolderRemoved ? before! : NameInFile(item), became);
                }
            }
        }

        /// <summary>Takes the open copy's recycle bin as the result's when the file has none.</summary>
        private void AdoptMyBin()
        {
            if (_theirBin is null && _myBin is not null)
            {
                _result.RecycleBinUuid = _myBin.Uuid;
                _result.RecycleBinChanged = _mine.RecycleBinChanged;
            }
        }

        private void MergeEntries()
        {
            foreach (PwEntry mine in _mine.RootGroup.GetEntries(true))
            {
                PwEntry? theirs = _theirEntries.GetValueOrDefault(mine.Uuid);

                if (RevokedBearer(mine, theirs))
                {
                    theirs?.ParentGroup.Entries.Remove(theirs);
                }
                else if (theirs is not null)
                {
                    Merge(mine, theirs);
                }
                else
                {
                    KeepMine(mine);
                }
            }

            foreach (PwEntry theirs in _theirEntries.Values)
            {
                if (_myEntries.ContainsKey(theirs.Uuid))
                {
                    continue;
                }

                if (RevokedBearer(null, theirs))
                {
                    theirs.ParentGroup.Entries.Remove(theirs);
                }
                else
                {
                    KeepTheirs(theirs);
                }
            }
        }

        /// <summary>
        /// Whether either copy keeps the entry in <see cref="ReservedGroups.Tokens"/> or <see cref="ReservedGroups.Browsers"/> and either
        /// holds a tombstone for it, which always wins over a token's or a pairing's record whatever the times, changes or places, so the
        /// result does not hold it.
        /// </summary>
        private bool RevokedBearer(PwEntry? mine, PwEntry? theirs) =>
            (mine ?? theirs) is { } entry
            && (_myDeletions.ContainsKey(entry.Uuid) || _theirDeletions.ContainsKey(entry.Uuid))
            && ((mine is not null && IsBearer(_open, mine)) || (theirs is not null && IsBearer(_file, theirs)));

        private static bool IsBearer(KeePassInterop copy, PwEntry entry) =>
            copy.IsNamedGroup(entry.ParentGroup, ReservedGroups.Tokens) || copy.IsNamedGroup(entry.ParentGroup, ReservedGroups.Browsers);

        /// <summary>An entry both copies hold, by whole versions: lineage where the base shows it, the later in whole seconds otherwise, and every version kept in its history.</summary>
        private void Merge(PwEntry mine, PwEntry theirs)
        {
            _base.Entries.TryGetValue(theirs.Uuid, out BaseEntry? known);
            byte[] myDigest = _digests.Of(mine);
            byte[] theirDigest = _unmergedDigests.Remove(theirs, out byte[]? unmerged) ? unmerged : _digests.Of(theirs);
            List<HistoryVersion> history = [.. theirs.History.Select(Held)];
            int theirCount = history.Count;
            string? theirKind = theirs.CustomData.Get(ItemKinds.CustomDataKey);
            DateTime theirAccess = theirs.LastAccessTime;
            ulong theirUses = theirs.UsageCount;
            bool changedSince = Second(theirs.LastModificationTime) > Second(mine.LocationChanged);

            // A record two copies hold differing only in the marks a save writes again is one record, whichever copy marked it.
            bool equal = Same(myDigest, theirDigest) || (IsReservedEntry(mine, theirs) && OnlyMarksDiffer(mine, theirs));
            bool onlyMine = !equal && ((known is not null && Same(theirDigest, known.Digest)) || IsAncestor(theirs, mine));

            // The file descends from the base when the base's version is in its history: its change is taken whatever the stamps say.
            // So is a later file whose version differs only in place and stamps, as KeePassXC stamps an entry it recycles and keeps no version.
            bool followsMine = known is not null && (HeldIn(history, known.Digest) || KeptByKeePassXc(theirs, known));
            bool onlyTheirs = !equal && !onlyMine && known is not null && Same(myDigest, known.Digest)
                && (followsMine || (Second(theirs.LastModificationTime) > Second(mine.LastModificationTime) && SameContent(mine, theirs)));
            bool byTime = !equal && !onlyMine && !onlyTheirs;
            bool seen = _sharedUntil is null || equal || onlyMine || SameContent(mine, theirs);
            bool tie = byTime && Second(mine.LastModificationTime) == Second(theirs.LastModificationTime);
            bool sameItem = byTime && SameButForANumber(mine, theirs);
            bool mineCurrent = onlyMine || (byTime && (tie ? WinsTie(mine, theirs, sameItem) : Second(mine.LastModificationTime) > Second(theirs.LastModificationTime)));

            // A later keypaste may keep something on a version without dating it, so a copy that comes from that version may lack it: the two
            // are joined, but where the base, which that data is part of, shows which copy changed.
            bool isBase = !byTime && known is not null && _sharedUntil is null && Same(onlyMine ? theirDigest : myDigest, known.Digest);

            // Copies equal but for their links were changed in no order but the links' own.
            bool mineLater = equal ? HoldsLaterLinks(mine, theirs) : mineCurrent;
            var (last, other) = mineLater ? (mine, theirs) : (theirs, mine);
            PwEntry newer = equal ? last : VersionOf(last);
            PwEntry older = equal ? other : VersionOf(other);
            PwEntry? sharedByBoth = byTime ? LatestSharedVersion(mine, theirs) : null;
            bool isRecord = IsProjectRecord(mine, theirs);
            FieldsToKeep? combination = !byTime ? null
                : IsReservedEntry(mine, theirs) ? UnreadFieldsOnlyTheOlderChanged(mine, theirs, older, newer)
                : FieldsOnlyTheOlderChanged(mine, theirs, older, newer, (mineCurrent ? mine : theirs).History);

            IdentifiedItem myLinks = _open.Identify(mine);
            IdentifiedItem theirLinks = _file.Identify(theirs);
            long sharedNumber = sharedByBoth is null ? -1 : HeldAs([mine, theirs], sharedByBoth).Select(version => ReadIdentity(version)?.Number).Min() ?? -1;
            bool myTags = combination is { Tags: true } ? !mineCurrent : mineCurrent;
            ItemIdentity? links = ItemIdentity.Merged(myTags ? myLinks : theirLinks, myTags ? theirLinks : myLinks, TagsOf(myTags ? mine : theirs), byTime, sharedNumber);

            bool sameData = equal && string.Equals(mine.CustomData.Get(ItemIdentity.CustomDataKey), theirs.CustomData.Get(ItemIdentity.CustomDataKey), StringComparison.Ordinal);
            LaterMerge? later = sameData ? null : MergedLater(last, other, isRecord, isBase, Stays);
            bool joinsLater = later?.Changed.Any(place => place != ItemIdentity.CustomDataKey) == true;
            bool leavesOut = later is { LeftOut: true };
            bool isCombined = combination is not null || joinsLater;
            PwEntry? displaced = onlyMine || (!equal && (byTime || joinsLater || leavesOut)) ? older : null;

            bool Stays(LaterOwner owner) => owner.Place switch
            {
                _dataPlace => true,
                _fieldLayout => (combination?.Strings.Contains(owner.Name, StringComparer.Ordinal) == true ? older : newer).Strings.Exists(owner.Name),
                ItemIdentity.CustomDataKey => owner == _identity || links?.Links.Any(link => LinkOwner(link) == owner) == true,
                _ => ProjectRecordText.PartsIn(owner.Place, newer.Strings.Get(owner.Place)?.ReadString()).Exists(part => part.Key == owner.Name),
            };

            // A later file that never held this copy's version, as a conflicted copy's vault doesn't, may differ in the marks alone.
            HiddenNotes? hiddenNotes = equal || byTime || (onlyTheirs && !followsMine) ? MergedHiddenNotes(mine, theirs) : null;
            FormerNames? formerNames = byTime ? FormerNamesOf(mine).With(FormerNamesOf(theirs)) : null;

            // A merge's mark lasts until the item's next edit, in either copy: this one's took it off, and the file's has the base's version in its history.
            bool Spent(byte[] digest) => known is not null && known.Kept.Any(kept => Same(kept, digest))
                && (followsMine || !mine.History.Any(version => version.IsKeptVersion && Same(DigestOfVersion(version), digest)));

            for (int position = 0; position < theirCount; position++)
            {
                if (history[position].Kept && Spent(history[position].Digest))
                {
                    Unmark(history[position].Entry);
                    history[position] = history[position] with { Kept = false };
                }
            }

            // Each of this copy's versions the file lacks goes after the last version both hold that came before it, so one the file trimmed
            // stays earliest. The version the merge displaces is later than all the file kept, though it is in this copy's history already.
            // With no version in both, only their dates tell which was written last, each copy's own order kept, and what replaced this
            // copy's current version is later than all of its history.
            bool apart = !mine.History.Any(version => HeldIn(history, DigestOfVersion(version)));
            byte[] myCopy = _digests.OfHistoryCopy(mine);
            PwEntry? replacedMine = apart ? history.Find(held => Same(HistoryCopyDigestOfVersion(held.Entry), myCopy))?.Entry : null;
            PwEntry? theirLast = history.LastOrDefault()?.Entry;
            int at = 0;
            foreach (PwEntry version in mine.History)
            {
                byte[] digest = DigestOfVersion(version);
                int shared = history.FindIndex(held => Same(held.Digest, digest));

                if (shared >= 0)
                {
                    at = shared + 1;
                    KeepLaterLinks(history[shared].Entry, version);
                }
                else
                {
                    at = displaced is not null && Same(digest, DigestOfVersion(displaced)) ? history.Count
                        : apart ? Math.Max(at, ByDate(history, version, replacedMine))
                        : at;
                    Hold(history, version, copy: true, kept: false, at);

                    if (Spent(digest))
                    {
                        Unmark(history[at].Entry);
                        history[at] = history[at] with { Kept = false };
                    }

                    at++;
                }
            }

            int afterItsOwn = mineCurrent ? history.FindIndex(held => ReferenceEquals(held.Entry, theirLast)) + 1 : at;
            bool displacedHeld = displaced is not null && Hold(history, displaced, copy: false, kept: true, apart ? Math.Max(afterItsOwn, ByDate(history, displaced, null)) : null);

            if (isCombined)
            {
                Hold(history, newer, copy: false, kept: true);
            }

            if (mineCurrent)
            {
                theirs.AssignProperties(mine, false, false, false);
            }

            combination?.ApplyTo(theirs);
            bool settled = byTime && SettleWhatShows(theirs, older, newer, shareAVersion: sharedByBoth is not null, isRecord);

            if (tie || isCombined)
            {
                // Two changes in one second: the one WinsTie picks is current, a second after every version and deletion it competes with.
                theirs.LastModificationTime = After(history.Select(version => version.Entry.LastModificationTime)
                    .Append(mine.LastModificationTime)
                    .Concat(DeletionsOf(theirs.Uuid)));
            }

            if (mineCurrent || isCombined || history.Count != theirCount)
            {
                SetHistory(theirs, history);
            }

            if (links is not null && !sameData)
            {
                WriteIdentity(theirs, links);
            }

            if (later is not null)
            {
                WriteLater(theirs, later.Held);
            }

            KeepAddressMark(theirs, newer, older);
            KeepMergedKind(mine.CustomData.Get(ItemKinds.CustomDataKey), theirKind, theirs, equal);

            if (hiddenNotes is { } hidden)
            {
                WriteHiddenNotes(theirs, hidden);
            }

            if (formerNames is { } former)
            {
                WriteFormerNames(theirs, former);
            }

            if (_sharedUntil is null)
            {
                Place(mine, theirs, known);
            }
            else
            {
                if (!seen)
                {
                    _unseen.Add(theirs.Uuid);
                }

                PlaceForked(mine, theirs, IsRecycled(mine, _myBin), seen, changedSince);
            }

            // Use is not content, so it changes no item: the later access and the larger count are kept whichever version won.
            theirs.LastAccessTime = mine.LastAccessTime > theirAccess ? mine.LastAccessTime : theirAccess;
            theirs.UsageCount = Math.Max(mine.UsageCount, theirUses);

            if (mineCurrent || isCombined || settled)
            {
                _taken.Add(theirs);
            }

            // Recycling moves an entry, so this copy's deletion looks like a place and the file's newer edit would go unmentioned.
            if (known is { Recycled: false } && IsRecycled(mine, _myBin) && !Same(theirDigest, known.Digest))
            {
                Report(NameIn(_file, theirs), deletedInFile: false, recycled: true);
            }

            if (leavesOut && (displacedHeld || isCombined))
            {
                _conflicts.Add((theirs, mineCurrent, LeftOut: true));
            }
            else if (isCombined && (sharedByBoth is not null || combination is not { Types.Count: > 0 }))
            {
                _combined.Add(theirs);
            }
            else if (byTime && displacedHeld && !sameItem)
            {
                _conflicts.Add((theirs, mineCurrent, LeftOut: false));
            }
        }

        /// <summary>Whether this copy's links count as the later of two equal items': the ones changed more often, and otherwise one of the two whichever copy holds it.</summary>
        private static bool HoldsLaterLinks(PwEntry mine, PwEntry theirs)
        {
            int more = (ReadIdentity(mine)?.Number ?? -1).CompareTo(ReadIdentity(theirs)?.Number ?? -1);
            return more > 0 || (more == 0 && string.CompareOrdinal(mine.CustomData.Get(ItemIdentity.CustomDataKey), theirs.CustomData.Get(ItemIdentity.CustomDataKey)) > 0);
        }

        /// <summary>
        /// Keeps a kind in the merged entry by <see cref="ItemKinds.Merged"/>'s rule: for two copies that differ at most in their kept kind,
        /// whichever merges into which; otherwise a kind either copy kept stays when the version the merge chose keeps none.
        /// </summary>
        private static void KeepMergedKind(string? mine, string? theirs, PwEntry merged, bool equal)
        {
            string? kept = equal ? ItemKinds.Merged(mine, theirs, InferredKindOf(merged))
                : merged.CustomData.Get(ItemKinds.CustomDataKey) ?? mine ?? theirs;

            if (kept is not null)
            {
                merged.CustomData.Set(ItemKinds.CustomDataKey, kept);
            }
        }

        /// <summary>
        /// The hidden notes of two copies that are equal but for their mark, as when one was hidden in the second of its last edit, or that both changed: one marked in either copy, unless the
        /// other holds it readable and the latest version both keep had it hidden, so that copy showed it since. A note the other copy renamed
        /// stays hidden under its new name. A mark this version can't read is kept as it is.
        /// </summary>
        private HiddenNotes MergedHiddenNotes(PwEntry mine, PwEntry theirs)
        {
            HiddenNotes own = HiddenNotesOf(mine);
            HiddenNotes other = HiddenNotesOf(theirs);
            HashSet<string> before = LatestSharedVersion(mine, theirs) is { } shared ? HiddenNotesOf(shared).Names : [];
            HiddenNotes either = own.With(other);

            either.Names.RemoveWhere(name => before.Contains(name) && (Shows(mine, own, name) || Shows(theirs, other, name)));

            // One both kept hidden and one copy renamed took its mark along there, unless it was shown since.
            either.Names.UnionWith(own.Names.Except(before, StringComparer.Ordinal).SelectMany(name => RenamedNotes(mine, name, theirs)));
            either.Names.UnionWith(other.Names.Except(before, StringComparer.Ordinal).SelectMany(name => RenamedNotes(theirs, name, mine)));
            return either;

            static bool Shows(PwEntry copy, HiddenNotes hidden, string name) => !hidden.Hides(name) && HoldsNote(copy, name);
        }

        /// <summary>The notes a copy holds that may be this one of the other copy, renamed: the same value under a name only that copy has, this name gone from it.</summary>
        private static IEnumerable<string> RenamedNotes(PwEntry holder, string name, PwEntry renamer) =>
            holder.Strings.Get(name) is { IsEmpty: false } value && !renamer.Strings.Exists(name)
                ? FieldsOf(renamer)
                    .Where(field => field.Type == FieldType.Note && !holder.Strings.Exists(field.Name) && value.Equals(renamer.Strings.Get(field.Name)!, false))
                    .Select(field => field.Name)
                : [];

        /// <summary>Whether a later copy keeps this version in its history, so nothing has happened to it since.</summary>
        private bool IsAncestor(PwEntry version, PwEntry later)
        {
            byte[] digest = _digests.OfHistoryCopy(version);
            return later.History.Any(held => Same(HistoryCopyDigestOfVersion(held), digest));
        }

        private bool IsReservedEntry(PwEntry mine, PwEntry theirs) =>
            ReservedGroups.IsReserved(_open.PathOf(mine.ParentGroup) ?? string.Empty)
            || ReservedGroups.IsReserved(_file.PathOf(theirs.ParentGroup) ?? string.Empty);

        /// <summary>
        /// What only the older of two changed versions changed since the latest version both keep in history, to join the newer; null
        /// with nothing to join, and with no such version but a stricter type. A field both changed stays the newer's, the other value being in history.
        /// </summary>
        private FieldsToKeep? FieldsOnlyTheOlderChanged(PwEntry mine, PwEntry theirs, PwEntry older, PwEntry newer, IEnumerable<PwEntry> newerHistory)
        {
            if (LatestSharedVersion(mine, theirs) is not { } shared)
            {
                List<StoredField> stricter = TypesOnlyTheOlderChanged(mine, theirs, older, newer, shared: null, [], []);
                return stricter.Count == 0 ? null : new FieldsToKeep(older, [], [], Tags: false, Kind: null, Icon: false) { Types = stricter };
            }

            // A field changed and put back to the shared value is one the newer changed, so its value stays.
            List<PwEntry> since = [.. newerHistory.Where(version => Second(version.LastModificationTime) > Second(shared.LastModificationTime))];
            List<string> strings =
            [
                .. older.Strings.Select(field => field.Key).Union(shared.Strings.Select(field => field.Key), StringComparer.Ordinal)
                    .Where(name => !SameString(older, shared, name) && SameString(newer, shared, name) && since.TrueForAll(version => SameString(version, shared, name))),
            ];
            List<string> attachments =
            [
                .. older.Binaries.Select(field => field.Key).Union(shared.Binaries.Select(field => field.Key), StringComparer.Ordinal)
                    .Where(name => !SameAttachment(older, shared, name) && SameAttachment(newer, shared, name)),
            ];
            bool tags = !TagsOf(older).SequenceEqual(TagsOf(shared), StringComparer.Ordinal) && TagsOf(newer).SequenceEqual(TagsOf(shared), StringComparer.Ordinal);

            // A kind is compared as the entry is read, so a kind a save only kept for what the entry already was is no change to it.
            string? kind = older.CustomData.Get(ItemKinds.CustomDataKey) is { } olderKind && KindOf(older) != KindOf(shared) && KindOf(newer) == KindOf(shared)
                ? olderKind
                : null;
            bool icon = !SameIcon(older, shared) && SameIcon(newer, shared);
            bool qualityCheck = older.QualityCheck != shared.QualityCheck && newer.QualityCheck == shared.QualityCheck;
            // KeePassXC keeps a version without its custom data, so a shared version holding none where either copy holds some says nothing of the hide.
            bool sharedKeepsCustomData = !HoldsNoCustomData(shared) || (older.CustomData.Count == 0 && newer.CustomData.Count == 0);
            bool browserHide = sharedKeepsCustomData && !SameBrowserHide(older, shared) && SameBrowserHide(newer, shared);
            bool hiddenNotes = sharedKeepsCustomData && !HiddenNotesOf(older).SameAs(HiddenNotesOf(shared)) && HiddenNotesOf(newer).SameAs(HiddenNotesOf(shared));

            List<StoredField> types = TypesOnlyTheOlderChanged(mine, theirs, older, newer, shared, since, strings);

            List<string> hidden = [.. newer.Strings.Select(field => field.Key).Where(name => !PwDefs.IsStandardField(name) && (Protected(older, shared, name) || Protected(newer, shared, name)))];
            bool hides = hidden.Exists(name => !newer.Strings.Get(name)!.IsProtected);

            // A project's value one copy's mark let show keeps that beside the other's new value; where the joined marks don't hold, the save protects it.
            bool ofProject = ProjectsOf(newer).Count > 0;
            List<string> shown = !ofProject ? [] : [.. shared.Strings.Where(field => !PwDefs.IsStandardField(field.Key) && field.Value.IsProtected).Select(field => field.Key).Where(name => Unprotected(older, name) || Unprotected(newer, name))];
            bool shows = shown.Exists(name => newer.Strings.Get(name)?.IsProtected == true);

            return strings.Count == 0 && attachments.Count == 0 && !tags && kind is null && !icon && !qualityCheck && !browserHide && !hiddenNotes && types.Count == 0 && !hides && !shows
                ? null
                : new FieldsToKeep(older, strings, attachments, tags, kind, icon) { QualityCheck = qualityCheck, BrowserHide = browserHide, Types = types, Hidden = hidden, Shown = shown };

            static bool Protected(PwEntry copy, PwEntry shared, string name) =>
                copy.Strings.Get(name) is { IsProtected: true } && shared.Strings.Get(name) is { IsProtected: false };

            static bool Unprotected(PwEntry copy, string name) => copy.Strings.Get(name) is { IsProtected: false };
        }

        /// <summary>
        /// The older version's field types that join the newer, by <see cref="TakesThePlaceOf"/>: one it alone changed, the one of a value it
        /// alone changed, and a hidden one it gave a field the newer shows, since hiding wins where both changed it. Where nothing tells which
        /// copy changed a type, the stricter stays with a value both hold.
        /// </summary>
        /// <param name="mine">The item as this copy holds it, with its history, and <paramref name="theirs"/> as the file does.</param>
        /// <param name="theirs">The other.</param>
        /// <param name="older">The older of the two.</param>
        /// <param name="newer">The newer.</param>
        /// <param name="shared">The latest version both keep, or null for none.</param>
        /// <param name="since">The newer's versions since then.</param>
        /// <param name="strings">The fields whose value is the older's.</param>
        private List<StoredField> TypesOnlyTheOlderChanged(PwEntry mine, PwEntry theirs, PwEntry older, PwEntry newer, PwEntry? shared, List<PwEntry> since, List<string> strings)
        {
            List<StoredField> other = ReadStored(newer) ?? [];
            List<List<StoredField>?> before = shared is null ? []
                : !HoldsNoCustomData(shared) ? [ReadStored(shared)]
                : [.. new[] { mine, theirs }.SelectMany(copy => HeldAs(copy, HistoryCopyDigestOfVersion(shared)).Select(version => DataOf(version, copy, HoldsNoCustomData))).OfType<PwEntry>().Select(ReadStored)];

            return (ReadStored(older) ?? []).FindAll(field =>
            {
                if (field.Type is null)
                {
                    return false;
                }

                StoredField? last = RecordOf(other, field.Name);
                bool isOldersValue = strings.Contains(field.Name, StringComparer.Ordinal);

                if (SameType(field, last))
                {
                    return isOldersValue;
                }

                bool hides = !IsShown(field) && last is { Type: not null } shown && IsShown(shown);
                List<StoredField?> was = before.ConvertAll(types => RecordOf(types, field.Name));
                bool tells = before.Count > 0 && !before.Contains(null) && was.TrueForAll(type => SameType(type, was[0]));

                if (!tells)
                {
                    return isOldersValue || (shared is not null && hides) || (IsStricter(field, last, newer) && SameString(older, newer, field.Name) && last is { Type: not null });
                }

                bool olderChanged = !SameType(field, was[0]);
                bool newerChanged = !SameType(last, was[0]) || since.Exists(version => ReadStored(version) is { } types && !SameType(RecordOf(types, field.Name), was[0]));

                if (isOldersValue)
                {
                    return !newerChanged || last is not { Type: not null } given || !TakesThePlaceOf(given, field, isForThisValue: false, older) || (olderChanged && !IsStricter(given, field, older));
                }

                return olderChanged && (!newerChanged ? TakesThePlaceOf(field, last, SameString(older, newer, field.Name), newer)
                    : hides || (last is { Type: not null } picked && !TakesThePlaceOf(picked, field, isForThisValue: true, newer)));
            });

            static bool SameType(StoredField? one, StoredField? two) =>
                string.Equals(one?.Type, two?.Type, StringComparison.Ordinal) && one?.Guessed == true == (two?.Guessed == true);
        }

        /// <summary>
        /// What only the older of two changed versions of a project's record changed in fields a later keypaste wrote, which this one can't
        /// join by their meaning as it does its own (<see cref="ProjectRecords.Repair"/>); null with nothing to join.
        /// </summary>
        private FieldsToKeep? UnreadFieldsOnlyTheOlderChanged(PwEntry mine, PwEntry theirs, PwEntry older, PwEntry newer)
        {
            if (!older.Strings.Exists(ProjectRecordText.IdField))
            {
                return null;
            }

            // With no version in both, nothing tells a removal, so a field only the older holds is kept.
            PwEntry shared = LatestSharedVersion(mine, theirs) ?? new PwEntry(false, false);
            List<string> strings =
            [
                .. older.Strings.Select(field => field.Key).Union(shared.Strings.Select(field => field.Key), StringComparer.Ordinal)
                    .Where(name => ProjectRecordText.IsUnread(name) && !SameString(older, shared, name) && SameString(newer, shared, name)),
            ];

            return strings.Count == 0 ? null : new FieldsToKeep(older, strings, [], Tags: false, Kind: null, Icon: false);
        }

        /// <summary>
        /// Joins two changed versions' marks of a project's keys, here rather than as the vault next opens, since the save protects by them. When the
        /// versions share no earlier one, nothing tells which copy changed what, so a value either protects and a key only one marks are hidden.
        /// </summary>
        /// <returns>Whether it changed the entry.</returns>
        private static bool SettleWhatShows(PwEntry merged, PwEntry older, PwEntry newer, bool shareAVersion, bool isRecord)
        {
            bool changed = false;

            foreach (string name in shareAVersion || ProjectsOf(merged).Count == 0 ? [] : merged.Strings.Where(field => !PwDefs.IsStandardField(field.Key) && !field.Value.IsProtected).Select(field => field.Key).ToList())
            {
                if (older.Strings.Get(name) is { IsProtected: true } || newer.Strings.Get(name) is { IsProtected: true })
                {
                    merged.Strings.Set(name, merged.Strings.Get(name)!.WithProtection(true));
                    changed = true;
                }
            }

            if (isRecord
                && ProjectRecordText.JoinedMarks(older.Strings.Get(ProjectRecordText.NotSecretField)?.ReadString(), newer.Strings.Get(ProjectRecordText.NotSecretField)?.ReadString(), shareAVersion) is { } marks
                && !string.Equals(marks, merged.Strings.Get(ProjectRecordText.NotSecretField)?.ReadString(), StringComparison.Ordinal))
            {
                merged.Strings.Set(ProjectRecordText.NotSecretField, new ProtectedString(false, marks));
                changed = true;
            }

            return changed;
        }

        private static bool SameBrowserHide(PwEntry one, PwEntry other) =>
            string.Equals(one.CustomData.Get(_browserHideEntry), other.CustomData.Get(_browserHideEntry), StringComparison.Ordinal);

        private static bool SameIcon(PwEntry one, PwEntry other) => one.IconId == other.IconId && one.CustomIconUuid.Equals(other.CustomIconUuid);

        /// <summary>
        /// The newest version in both histories, matched without custom data, which KeePassXC leaves out of those it keeps, and taken from the
        /// copy that kept it with some, the same whichever copy is merged into which.
        /// </summary>
        private PwEntry? LatestSharedVersion(PwEntry mine, PwEntry theirs)
        {
            List<byte[]> held = [.. theirs.History.Select(HistoryCopyDigestOfVersion)];

            return mine.History
                .Where(version => { byte[] digest = HistoryCopyDigestOfVersion(version); return held.Exists(other => Same(other, digest)); })
                .OrderByDescending(version => version.LastModificationTime)
                .FirstOrDefault() is { } latest
                ? HeldAs([mine, theirs], latest).OrderBy(HoldsNoCustomData).ThenBy(version => Convert.ToHexString(_ties.Of(version)), StringComparer.Ordinal).First()
                : null;
        }

        private static bool SameString(PwEntry one, PwEntry other, string name)
        {
            ProtectedString? first = one.Strings.Get(name);
            ProtectedString? second = other.Strings.Get(name);

            return ((first?.IsEmpty ?? true) && (second?.IsEmpty ?? true)) || (first is not null && second is not null && first.Equals(second, false));
        }

        private static bool SameAttachment(PwEntry one, PwEntry other, string name)
        {
            ProtectedBinary? first = one.Binaries.Get(name);
            ProtectedBinary? second = other.Binaries.Get(name);

            return first is null ? second is null : second is not null && first.Equals(second, false);
        }

        /// <summary>The fields, tags, kept kind, icon and leave-out marks of an older version that join the newer one.</summary>
        private sealed record FieldsToKeep(PwEntry Older, IReadOnlyList<string> Strings, IReadOnlyList<string> Attachments, bool Tags, string? Kind, bool Icon)
        {
            /// <summary>Whether the older version's <c>QualityCheck</c> joins, as Security's and KeePassXC's reports read it.</summary>
            internal bool QualityCheck { get; init; }

            /// <summary>Whether the older version's own <c>BrowserHideEntry</c>, or its absence, joins.</summary>
            internal bool BrowserHide { get; init; }

            /// <summary>The field types of the older version's that join, as it stores them.</summary>
            internal List<StoredField> Types { get; init; } = [];

            /// <summary>The fields either copy protected since the version both share, which stay protected whatever type joins.</summary>
            internal IReadOnlyList<string> Hidden { get; init; } = [];

            /// <summary>The project's values either copy stopped protecting since the version both share.</summary>
            internal IReadOnlyList<string> Shown { get; init; } = [];

            internal void ApplyTo(PwEntry entry)
            {
                if (QualityCheck)
                {
                    entry.QualityCheck = Older.QualityCheck;
                }

                if (BrowserHide)
                {
                    if (Older.CustomData.Get(_browserHideEntry) is { } hide)
                    {
                        entry.CustomData.Set(_browserHideEntry, hide);
                    }
                    else
                    {
                        entry.CustomData.Remove(_browserHideEntry);
                    }
                }

                foreach (string name in Strings)
                {
                    if (Older.Strings.Get(name) is { IsEmpty: false } value)
                    {
                        entry.Strings.Set(name, value);
                    }
                    else
                    {
                        entry.Strings.Remove(name);
                    }
                }

                foreach (string name in Attachments)
                {
                    if (Older.Binaries.Get(name) is { } content)
                    {
                        entry.Binaries.Set(name, content);
                    }
                    else
                    {
                        entry.Binaries.Remove(name);
                    }
                }

                if (Types.Count > 0)
                {
                    List<StoredField> stored = ReadStored(entry) ?? [];
                    WriteStored(entry, [.. stored.Select(field => Types.FirstOrDefault(type => type.Name == field.Name, field)), .. Types.Where(type => !stored.Exists(field => field.Name == type.Name))]);
                    PruneLayout(entry);

                    foreach (StoredField field in Types)
                    {
                        if (entry.Strings.Get(field.Name) is { } value && Older.Strings.Get(field.Name) is { } typed)
                        {
                            // A value the newer version changed keeps its own protection at least, since the type was given to another.
                            entry.Strings.Set(field.Name, value.WithProtection(typed.IsProtected || (value.IsProtected && !SameString(entry, Older, field.Name))));
                        }
                    }
                }

                foreach (string name in Shown)
                {
                    if (entry.Strings.Get(name) is { IsProtected: true } value)
                    {
                        entry.Strings.Set(name, value.WithProtection(false));
                    }
                }

                foreach (string name in Hidden)
                {
                    if (entry.Strings.Get(name) is { IsProtected: false } value)
                    {
                        entry.Strings.Set(name, value.WithProtection(true));
                    }
                }

                if (Tags)
                {
                    Retag(entry, TagsOf(Older));
                }

                if (Kind is not null)
                {
                    entry.CustomData.Set(ItemKinds.CustomDataKey, Kind);
                }

                if (Icon)
                {
                    entry.IconId = Older.IconId;
                    entry.CustomIconUuid = Older.CustomIconUuid;
                }
            }
        }

        /// <summary>An entry only the open copy holds: added, unless the file deleted it having seen it and this copy had not changed it since the base.</summary>
        private void KeepMine(PwEntry mine)
        {
            if (!_theirDeletions.TryGetValue(mine.Uuid, out DateTime deleted))
            {
                PwEntry added = mine.CloneDeep();
                Add(added, _groups[mine.ParentGroup.Uuid]);
                _taken.Add(added);
                return;
            }

            _base.Entries.TryGetValue(mine.Uuid, out BaseEntry? known);

            EntryName name = NameIn(_open, mine);
            bool recycled = IsRecycled(mine, _myBin);

            if (known is not null && !Changed(mine, known) && SeenByTheOther(mine, name, recycled))
            {
                ReportRemoved(name, deletedInFile: true);
                return;
            }

            bool restored = known is { Recycled: true } && !recycled;
            PwGroup? bin = restored || recycled ? null : KeepingBin();
            PwEntry kept = mine.CloneDeep();

            Add(kept, _groups[mine.ParentGroup.Uuid]);
            Keep(kept, deleted, bin);
            Report(name, deletedInFile: true, recycled: bin is not null || recycled);
        }

        /// <summary>An entry only the file holds: kept, unless the open copy deleted it and the file had not changed it since the base, or a deletion already written outdates it.</summary>
        private void KeepTheirs(PwEntry theirs)
        {
            if (!_myDeletions.TryGetValue(theirs.Uuid, out DateTime deleted) || _theirPairs.Contains(theirs.Uuid))
            {
                return;
            }

            bool written = _base.Deletions.ContainsKey(theirs.Uuid);

            if (written && Second(theirs.LastModificationTime) >= Second(deleted))
            {
                return;
            }

            _base.Entries.TryGetValue(theirs.Uuid, out BaseEntry? known);

            EntryName name = NameIn(_file, theirs);
            bool recycled = IsRecycled(theirs, _theirBin);

            // A deletion already written removes again an entry the file brings back older than it, as KeePass decides.
            if ((written || (known is not null && !Changed(theirs, known))) && SeenByTheOther(theirs, name, recycled))
            {
                theirs.ParentGroup.Entries.Remove(theirs);
                ReportRemoved(name, deletedInFile: false);
                return;
            }

            bool restored = known is { Recycled: true } && !recycled;
            PwGroup? bin = restored || recycled ? null : KeepingBin();

            Keep(theirs, deleted, bin);
            Report(name, deletedInFile: false, recycled: bin is not null || recycled);
        }

        /// <summary>
        /// Whether the copy that deleted an entry seems to have seen it as it is now. A forked copy's times are the only evidence, and it takes
        /// something both copies share from a later second than the entry's last change or move. A move to the bin asks for the same end as
        /// the deletion, so it is no change to protect, and keypaste's own records follow their deletion, as a value forgotten for good must.
        /// </summary>
        /// <remarks>Clocks that disagree, and a copy merged earlier, can still mislead it, so what goes is named in <see cref="VaultMergeReport.Removed"/>.</remarks>
        private bool SeenByTheOther(PwEntry entry, EntryName name, bool recycled) =>
            ReservedGroups.IsReserved(name.GroupPath) || SeenByTheOther(entry, recycled);

        private bool SeenByTheOther(IStructureItem item, bool recycled) =>
            _sharedUntil is not { } shared
            || (Second(item.LastModificationTime) < shared && (recycled || Second(item.LocationChanged) < shared));

        /// <summary>The second of the latest entry version, move, deletion or smart group both copies hold, or -1 when they share none.</summary>
        private long SharedUntil()
        {
            long shared = -1;

            foreach ((PwUuid id, PwEntry mine) in _myEntries)
            {
                if (!_theirEntries.TryGetValue(id, out PwEntry? theirs))
                {
                    continue;
                }

                if (mine.ParentGroup.Uuid.Equals(theirs.ParentGroup.Uuid) && Second(mine.LocationChanged) == Second(theirs.LocationChanged))
                {
                    // The upgrade dates its move of a .env item to the recycle bin a second after the item's last move.
                    shared = Math.Max(shared, Second(mine.LocationChanged) - (IsRecycled(mine, _myBin) ? 1 : 0));
                }

                // Matched without custom data, which KeePassXC leaves out of the versions it keeps.
                List<byte[]> held = [.. theirs.History.Append(theirs).Select(_digests.OfHistoryCopy)];

                List<PwEntry> versions = [.. mine.History, mine];

                for (int at = 0; at < versions.Count; at++)
                {
                    if (MadeBy(versions, at) is var made && made > shared && _digests.OfHistoryCopy(versions[at]) is var digest && held.Exists(other => Same(other, digest)))
                    {
                        shared = made;
                    }
                }
            }

            foreach ((PwUuid id, DateTime deleted) in _myDeletions)
            {
                if (_theirDeletions.TryGetValue(id, out DateTime other) && Second(other) == Second(deleted))
                {
                    shared = Math.Max(shared, Second(deleted));
                }
            }

            var compared = new SmartGroups.Comparison();
            var theirSmartGroups = ReadSmartGroups(_theirSmartGroups).ToDictionary(group => group.Id, StringComparer.Ordinal);
            foreach (SmartGroup group in ReadSmartGroups(_mine.RootGroup.CustomData.Get(SmartGroups.CustomDataKey)))
            {
                if (group.Changed is { } changed && theirSmartGroups.TryGetValue(group.Id, out var other) && other.Changed == changed && compared.Same(other, group))
                {
                    shared = Math.Max(shared, Second(changed.UtcDateTime));
                }
            }

            return shared;
        }

        /// <summary>
        /// The second a version shows a person at work, or -1 when it can't tell. The upgrade dates each change it makes a second after the
        /// version before, in every copy alike, so a run of those counts as the version it started from, and one that history no longer
        /// starts tells nothing.
        /// </summary>
        private static long MadeBy(List<PwEntry> versions, int at)
        {
            while (at > 0 && Second(versions[at].LastModificationTime) == Second(versions[at - 1].LastModificationTime) + 1)
            {
                at--;
            }

            long second = Second(versions[at].LastModificationTime);
            return at > 0 || second == Second(versions[at].CreationTime) ? second : -1;
        }

        /// <summary>Names an item a forked copy's merge leaves out, so none goes silently.</summary>
        private void ReportRemoved(EntryName name, bool deletedInFile)
        {
            if (_sharedUntil is not null && !ReservedGroups.IsReserved(name.GroupPath))
            {
                _removed.Add(new MergeRemovedItem(name, deletedInFile));
            }
        }

        private bool Changed(PwEntry entry, BaseRecord known) => !Same(_digests.Of(entry), known.Digest) || Moved(entry, known);

        private static bool SameContent(PwEntry mine, PwEntry theirs) =>
            Unstamped(mine).EqualsEntry(
                Unstamped(theirs),
                PwCompareOptions.IgnoreParentGroup | PwCompareOptions.IgnoreTimes | PwCompareOptions.IgnoreHistory | PwCompareOptions.NullEmptyEquivStd,
                MemProtCmpMode.Full);

        /// <summary>
        /// Whether two versions differ in nothing the person set: only in their dates, as when both copies got the same edit, or in the
        /// <c> (2)</c> keypaste put after a variable's name because one copy held another item of that name.
        /// </summary>
        private static bool SameButForANumber(PwEntry mine, PwEntry theirs)
        {
            string title = mine.Strings.ReadSafe(PwDefs.TitleField);

            if (EnvConvention.TitledVariable(title) is not { } variable
                || !string.Equals(variable, EnvConvention.TitledVariable(theirs.Strings.ReadSafe(PwDefs.TitleField)), StringComparison.Ordinal))
            {
                return SameContent(mine, theirs);
            }

            PwEntry renamed = theirs.CloneDeep();
            renamed.Strings.Set(PwDefs.TitleField, mine.Strings.GetSafe(PwDefs.TitleField));
            return SameContent(mine, renamed);
        }

        /// <summary>
        /// Which of two versions changed in one second is current: decided by their content alone, so every copy that merges them picks the
        /// same one. One the other's history holds under another date is no change, as when an app only stamps an item it recycles, and of
        /// one item under two titles the numbered one wins, whose plain title another item holds.
        /// </summary>
        private bool WinsTie(PwEntry mine, PwEntry theirs, bool sameItem)
        {
            bool theirsIsOlder = mine.History.Any(version => SameContent(version, theirs));

            if (theirsIsOlder != theirs.History.Any(version => SameContent(version, mine)))
            {
                return theirsIsOlder;
            }

            int longer = sameItem ? mine.Strings.ReadSafe(PwDefs.TitleField).Length - theirs.Strings.ReadSafe(PwDefs.TitleField).Length : 0;
            return longer != 0 ? longer > 0 : _ties.Of(mine).AsSpan().SequenceCompareTo(_ties.Of(theirs)) > 0;
        }

        private bool KeptByKeePassXc(PwEntry theirs, BaseEntry known) =>
            theirs.History.Any(version => Same(HistoryCopyDigestOfVersion(version), known.HistoryCopyDigest));

        private static PwEntry Unstamped(PwEntry entry)
        {
            PwEntry copy = entry.CloneDeep();
            copy.CustomData.Remove(_keePassXcStamp);
            copy.CustomData.Remove(ItemKinds.CustomDataKey);
            copy.CustomData.Remove(_hiddenNotes);
            copy.CustomData.Remove(ItemIdentity.CustomDataKey);
            return copy;
        }

        private static void Add(PwEntry entry, PwGroup group) => group.AddEntry(entry, true, false);

        /// <summary>
        /// Keeps an entry one copy deleted without seeing the other's change: stamped a second after the deletion and every version, with the
        /// version it was in its history, and moved into <paramref name="bin"/> unless that is null.
        /// </summary>
        /// <remarks>The version before the stamp stays at its own second, so a later synchronize with the copy that changed it adds nothing.</remarks>
        private void Keep(PwEntry entry, DateTime deleted, PwGroup? bin)
        {
            List<HistoryVersion> history = [.. entry.History.Select(Held)];
            Hold(history, VersionOf(entry), copy: false, kept: true);

            DateTime stamp = After(history.Select(version => version.Entry.LastModificationTime)
                .Append(entry.LastModificationTime)
                .Append(deleted)
                .Concat(DeletionsOf(entry.Uuid)));
            entry.LastModificationTime = stamp;
            SetHistory(entry, history);

            if (bin is not null)
            {
                PwUuid from = entry.ParentGroup.Uuid;
                entry.ParentGroup.Entries.Remove(entry);
                bin.AddEntry(entry, true, false);
                entry.PreviousParentGroup = from;
                entry.LocationChanged = stamp;
            }
        }

        /// <summary>The bin an entry kept against a deletion goes to, made as KeePass makes one when the vault recycles and has none; null when it does not recycle.</summary>
        private PwGroup? KeepingBin()
        {
            if (!_result.RecycleBinEnabled)
            {
                return null;
            }

            PwGroup bin = _file.EnsureBin();
            _groups[bin.Uuid] = bin;
            return bin;
        }

        private void Report(EntryName name, bool deletedInFile, bool recycled)
        {
            if (!ReservedGroups.IsReserved(name.GroupPath))
            {
                _kept.Add(new MergeKeptItem(name, deletedInFile, recycled));
            }
        }

        private IEnumerable<DateTime> DeletionsOf(PwUuid id)
        {
            if (_myDeletions.TryGetValue(id, out DateTime mine))
            {
                yield return mine;
            }

            if (_theirDeletions.TryGetValue(id, out DateTime theirs))
            {
                yield return theirs;
            }
        }

        /// <summary>Adds a version to a history unless one of the same second and content is there already, and says whether it did.</summary>
        /// <remarks>
        /// A version this merge keeps carries KeePassLib's mark, so the merged copy's save and every later open keep it past the history
        /// limits until the entry's next edit.
        /// </remarks>
        private bool Hold(List<HistoryVersion> history, PwEntry version, bool copy, bool kept, int? at = null)
        {
            byte[] digest = DigestOfVersion(version);

            if (history.Find(held => Same(held.Digest, digest)) is { } same)
            {
                KeepLaterLinks(same.Entry, version);
                return false;
            }

            PwEntry held = copy ? version.CloneDeep() : version;
            _versionDigests[held] = digest;

            if (kept)
            {
                held.CustomData.Remove(PwEntry.LegacyKeptVersionKey);
                held.CustomData.Set(PwEntry.KeptVersionKey, "1");
            }

            history.Insert(at ?? history.Count, new HistoryVersion(held, digest, held.IsKeptVersion));
            return true;
        }

        private static void Unmark(PwEntry version)
        {
            version.CustomData.Remove(PwEntry.KeptVersionKey);
            version.CustomData.Remove(PwEntry.LegacyKeptVersionKey);
        }

        /// <summary>Where a version goes by its date: after the last one dated no later, and before <paramref name="end"/> when given.</summary>
        private static int ByDate(List<HistoryVersion> history, PwEntry version, PwEntry? end)
        {
            int before = end is null ? history.Count : history.FindIndex(held => ReferenceEquals(held.Entry, end));
            return history.Take(before).ToList().FindLastIndex(held => Second(held.Entry.LastModificationTime) <= Second(version.LastModificationTime)) + 1;
        }

        /// <summary>Gives a version both copies keep the later of the links either kept with it, since KeePassXC 2.7 keeps none and they tell a later reader what the item was in.</summary>
        private static void KeepLaterLinks(PwEntry held, PwEntry version)
        {
            if (ReadIdentity(version) is { } links && links.Number > (ReadIdentity(held)?.Number ?? -1))
            {
                WriteIdentity(held, links);
            }
        }

        private HistoryVersion Held(PwEntry version) => new(version, DigestOfVersion(version), version.IsKeptVersion);

        private byte[] DigestOfVersion(PwEntry version)
        {
            if (!_versionDigests.TryGetValue(version, out byte[]? digest))
            {
                digest = _digests.Of(version);
                _versionDigests.Add(version, digest);
            }

            return digest;
        }

        private byte[] HistoryCopyDigestOfVersion(PwEntry version)
        {
            if (!_versionHistoryCopyDigests.TryGetValue(version, out byte[]? digest))
            {
                digest = _digests.OfHistoryCopy(version);
                _versionHistoryCopyDigests.Add(version, digest);
            }

            return digest;
        }

        private static bool HeldIn(List<HistoryVersion> history, byte[] digest) => history.Exists(held => Same(held.Digest, digest));

        /// <summary>Gives an entry the versions its merge kept, in the order the merge held them, trimmed to the vault's limits earliest first, never a version the merge moved there.</summary>
        /// <remarks>
        /// Position is history's order, as the list reads it: the file's versions as the file holds them, this copy's versions the file
        /// lacks each after the last version both hold before it, then the version the merge displaced, so a version stamped by a clock
        /// that was behind keeps its place. Two histories with no version in both are joined by date instead.
        /// </remarks>
        private void SetHistory(PwEntry entry, List<HistoryVersion> history)
        {
            List<HistoryVersion> ordered = [.. history];
            int items = _result.HistoryMaxItems;
            long size = _result.HistoryMaxSize;

            bool trimming = items >= 0;
            while (trimming && ordered.Count > items)
            {
                trimming = DropOldest(ordered);
            }

            trimming = size >= 0;
            while (trimming && ordered.Aggregate(0UL, (total, version) => total + version.Entry.GetSize()) > (ulong)size)
            {
                trimming = DropOldest(ordered);
            }

            entry.History.Clear();
            foreach (HistoryVersion version in ordered)
            {
                entry.History.Add(version.Entry);
            }
        }

        private static bool DropOldest(List<HistoryVersion> ordered)
        {
            int oldest = ordered.FindIndex(version => !version.Kept);

            if (oldest < 0)
            {
                return false;
            }

            ordered.RemoveAt(oldest);
            return true;
        }

        private static PwEntry VersionOf(PwEntry entry)
        {
            PwEntry version = entry.CloneDeep();
            version.History.Clear();
            return version;
        }

        /// <summary>Moves what the open copy's recycle bin holds into the file's when the two name different bins, keeping where each came from, so nothing deleted becomes listable.</summary>
        private void EmptyMyBin()
        {
            if (_myBin is null || _theirBin is null || _myBin.Uuid.Equals(_theirBin.Uuid) || !_groups.TryGetValue(_myBin.Uuid, out PwGroup? old))
            {
                return;
            }

            foreach (PwGroup group in old.Groups.CloneShallowToList())
            {
                if (!ReferenceEquals(group, _theirBin) && !_theirBin.IsContainedIn(group))
                {
                    old.Groups.Remove(group);
                    _theirBin.AddGroup(group, true, false);
                }
            }

            foreach (PwEntry entry in old.Entries.CloneShallowToList())
            {
                old.Entries.Remove(entry);
                _theirBin.AddEntry(entry, true, false);
            }
        }

        /// <summary>
        /// Removes each group one copy deleted that the merge leaves empty and that was not changed after the deletion, deepest first; for a
        /// forked copy, only one the deletion seems to have seen as it is.
        /// </summary>
        private void RemoveDeletedGroups()
        {
            foreach (PwGroup group in _result.RootGroup.GetGroups(true).Reverse())
            {
                if (group.Groups.UCount == 0 && group.Entries.UCount == 0 && !group.Uuid.Equals(_result.RecycleBinUuid)
                    && DeletedGroup(group.Uuid) is { } deleted)
                {
                    if ((Second(group.LastModificationTime) >= Second(deleted) && !ChangedOnlyWithin(group, deleted)) || !SeenByTheOther(group, IsRecycled(group, _file.Bin())))
                    {
                        NotePlace(group, null, MergePlaceOutcome.FolderKept);
                        continue;
                    }

                    NotePlace(group, NameInFile(group), MergePlaceOutcome.FolderRemoved);
                    group.ParentGroup.Groups.Remove(group);
                    _groups.Remove(group.Uuid);
                }
            }
        }

        /// <summary>Whether a group is as the base had it before it was deleted at <paramref name="deleted"/> but for its date, which an edit of an item it no longer holds moved.</summary>
        private bool ChangedOnlyWithin(PwGroup group, DateTime deleted) =>
            _base.Groups.TryGetValue(group.Uuid, out BaseGroup? known) && Second(known.Changed) < Second(deleted) && Same(_digests.OfDetails(group), known.DetailsDigest);

        /// <summary>When the copy that lacks a group the other holds deleted it, or null when neither deleted it.</summary>
        private DateTime? DeletedGroup(PwUuid id)
        {
            bool mine = _myGroups.ContainsKey(id);
            bool theirs = _theirGroups.Contains(id);

            if (mine && !theirs && _theirDeletions.TryGetValue(id, out DateTime byFile))
            {
                return byFile;
            }

            if (theirs && !mine && !_theirPairs.Contains(id) && _myDeletions.TryGetValue(id, out DateTime byMe))
            {
                return byMe;
            }

            return null;
        }

        /// <summary>Gives the result both copies' tombstones less those for objects it keeps, but one the file holds beside its object.</summary>
        private void MergeDeletions()
        {
            HashSet<PwUuid> live = [.. GroupsOf(_result).Select(group => group.Uuid), .. _result.RootGroup.GetEntries(true).Select(entry => entry.Uuid)];
            Dictionary<PwUuid, DateTime> deletions = new(_theirDeletions);

            foreach ((PwUuid id, DateTime deleted) in _myDeletions)
            {
                if (!deletions.TryGetValue(id, out DateTime known) || deleted > known)
                {
                    deletions[id] = deleted;
                }
            }

            _result.DeletedObjects.Clear();

            foreach ((PwUuid id, DateTime deleted) in deletions)
            {
                if (!live.Contains(id) || _theirPairs.Contains(id))
                {
                    _result.DeletedObjects.Add(new PwDeletedObject(id, deleted));
                }
            }
        }

        /// <summary>Adds each of the open copy's custom icons that something in the result uses and the file lacks.</summary>
        private void CarryIcons()
        {
            HashSet<PwUuid> held = [.. _result.CustomIcons.Select(icon => icon.Uuid)];
            IEnumerable<PwUuid> used = GroupsOf(_result).Select(group => group.CustomIconUuid)
                .Concat(_result.RootGroup.GetEntries(true).SelectMany(entry => entry.History.Append(entry)).Select(entry => entry.CustomIconUuid));

            foreach (PwUuid id in used)
            {
                if (!id.IsZero && held.Add(id) && _mine.CustomIcons.Find(icon => icon.Uuid.Equals(id)) is { } icon)
                {
                    _result.CustomIcons.Add(new PwCustomIcon(icon.Uuid, icon.ImageDataPng) { Name = icon.Name, LastModificationTime = icon.LastModificationTime });
                }
            }
        }

        /// <summary>A digest of everything a merge can change, to tell whether the result took anything from the open copy.</summary>
        /// <param name="database">The copy to digest.</param>
        /// <param name="currentDigests">Collects each current entry's digest, unless null.</param>
        private byte[] StateOf(PwDatabase database, Dictionary<PwEntry, byte[]>? currentDigests)
        {
            using IncrementalHash state = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            foreach (PwGroup group in GroupsOf(database).OrderBy(group => group.Uuid.ToHexString(), StringComparer.Ordinal))
            {
                AppendPlace(state, group);
                state.AppendData(_digests.Of(group));
            }

            foreach (PwEntry entry in database.RootGroup.GetEntries(true).OrderBy(entry => entry.Uuid.ToHexString(), StringComparer.Ordinal))
            {
                byte[] digest = _digests.Of(entry);
                currentDigests?.Add(entry, digest);
                AppendPlace(state, entry);
                state.AppendData(digest);

                // A digest leaves the marks out, so a merge that took only one of this copy's would read as having taken nothing and not be saved.
                state.AppendData(Encoding.UTF8.GetBytes(entry.CustomData.Get(_hiddenNotes) ?? string.Empty));
                AppendLinks(state, entry);
                AppendNumber(state, entry.History.UCount);

                foreach (PwEntry version in entry.History)
                {
                    AppendLinks(state, version);
                    state.AppendData(DigestOfVersion(version));
                }
            }

            foreach ((PwUuid id, DateTime deleted) in Deletions(database).OrderBy(deletion => deletion.Key.ToHexString(), StringComparer.Ordinal))
            {
                state.AppendData(id.UuidBytes);
                AppendNumber(state, Second(deleted));
            }

            state.AppendData(database.RecycleBinUuid.UuidBytes);

            foreach (PwCustomIcon icon in database.CustomIcons.OrderBy(icon => icon.Uuid.ToHexString(), StringComparer.Ordinal))
            {
                state.AppendData(icon.Uuid.UuidBytes);
            }

            return state.GetHashAndReset();
        }

        private static void AppendPlace(IncrementalHash state, IStructureItem item)
        {
            state.AppendData(item.Uuid.UuidBytes);
            state.AppendData((item.ParentGroup?.Uuid ?? PwUuid.Zero).UuidBytes);
            AppendNumber(state, Second(item.LocationChanged));
            state.AppendData(item.PreviousParentGroup.UuidBytes);
        }

        private static void AppendLinks(IncrementalHash state, PwEntry entry)
        {
            byte[] links = Encoding.UTF8.GetBytes(entry.CustomData.Get(ItemIdentity.CustomDataKey) ?? string.Empty);
            AppendNumber(state, links.Length);
            state.AppendData(links);
        }

        private static void AppendNumber(IncrementalHash state, long value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            state.AppendData(bytes);
        }

        private static EntryName NameIn(KeePassInterop copy, PwEntry entry) =>
            new(copy.PathOf(entry.ParentGroup) ?? string.Empty, entry.Strings.ReadSafe(PwDefs.TitleField));
    }
}
