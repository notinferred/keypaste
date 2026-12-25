extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>
    /// Gives each variable that leaves an item in a project's own folder (<see cref="Splittable"/>), most often a home item
    /// (<see cref="HomeItems"/>), an item of its own: in the home item's folder, titled with its name or the first free <c> (n)</c> after it, its
    /// value in a field of the same name, typed (the type it kept, or a guess marked guessed) and tagged as the home item is. A protected value
    /// keeps its protection and a hidden note stays hidden. A home item left holding nothing else goes to the Trash whole, or, with the Trash
    /// off, stays where it is, out of its stages and retitled; one holding more keeps that, its moved variables removed in a revision.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Copies of a vault are upgraded apart and merged later, so everything here follows from the home item alone, never from this computer or
    /// its clock: the item's UUID (<see cref="SplitVariable.IdOf"/>), its times, and its history, which holds the variable's earlier values so
    /// a merge sees which copy's item descends from the other's.
    /// </para>
    /// <para>
    /// An item that exists already, wherever it is, takes the home item's value only when that is the later one. A home item split before is read
    /// again, since a merge puts an older keypaste's edit into it in the Trash.
    /// </para>
    /// </remarks>
    /// <param name="seen">Another copy of the vault, whose history may still hold when a value was set, or null.</param>
    /// <returns>What it did.</returns>
    internal HomeItemSplit SplitHomeItems(KeePassInterop? seen = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var earlier = (FormatVersion ?? 0) < VaultFormat.Current;
        SplitTally tally = new(EntriesByUuid(), Deletions(_database), seen?.EntriesByUuid() ?? []);
        List<PwEntry> splitBefore = HomeItemsSplitBefore(tally);
        var removed = RecordRemovals(tally, [.. splitBefore]);
        var found = FindHomeItems();
        found.AddRange(StrayHomeItems(tally, found.Select(home => home.Entry)));
        var retired = 0;

        foreach (var (group, home, project) in found)
        {
            List<EntryField> variables = Splittable(home, earlier);
            var isBack = IsPutBack(tally, group, home, variables);
            List<string> stages = StagesOf(home, project);
            HashSet<string> elsewhere = new(StringComparer.Ordinal);

            foreach (EntryField variable in variables)
            {
                if (Settle(tally, home, variable.Name, project, group, returned: true, isBack) is { } own && !own.Uuid.Equals(SplitId(home, variable.Name)))
                {
                    elsewhere.Add(variable.Name);
                }
            }

            if (HoldsMore(home, variables))
            {
                RemoveVariables(home, variables);
                continue;
            }

            // One that went into another item leaves nothing under its own UUID to say it was split, so the home item stops holding it.
            RemoveVariables(home, variables.FindAll(variable => elsewhere.Contains(variable.Name)));
            retired++;

            // With the Trash off, the item stays where it is, out of every stage and retitled, so nothing is deleted.
            if (!RecyclesItems)
            {
                KeepRevision(home);
                SetField(home, PwDefs.TitleField, FreeTitle(home.ParentGroup, HomeItems.Retired(home.Strings.ReadSafe(PwDefs.TitleField))));

                foreach (string tag in stages)
                {
                    _ = RemoveTagFrom(home, tag);
                }

                MarkConverted(home);
                continue;
            }

            home.ParentGroup.Entries.Remove(home);

            if (group is not null)
            {
                home.PreviousParentGroup = group.Uuid;
            }

            MoveInto(BinOfUpgrade(), home);
        }

        foreach (PwEntry home in splitBefore)
        {
            if (IsRead(home))
            {
                SettleRead(tally, home);
                continue;
            }

            List<EntryField> settling = WithoutPlaceholders(home, FieldsOf(home).FindAll(field => HomeItems.IsVariable(field.Name)));

            foreach (string name in VariablesEverIn(home).Where(name => !home.Strings.Exists(name) || settling.Exists(field => string.Equals(field.Name, name, StringComparison.Ordinal))))
            {
                Settle(tally, home, name, ProjectOf(TagsWhenStaged(home)), group: null, returned: false);
            }
        }

        foreach (PwEntry home in splitBefore.Concat(found.Select(home => home.Entry)))
        {
            MarkRead(home);
        }

        return new HomeItemSplit(tally.Moved, tally.Settled, retired, tally.InTrash) { Removed = removed, Asked = tally.Asked };
    }

    /// <summary>The custom data of a home item's version naming, space-separated, each variable the upgrade took out of it, which no person removed.</summary>
    private const string _splitVariables = "keypaste.split";

    /// <summary>The custom data of a home item saying which state of it the upgrade read, so it reads one again only once an edit or a merge made it another.</summary>
    private const string _splitRead = "keypaste.split-read";

    /// <remarks>It counts the seconds its history has versions of, not the versions, since KeePassXC keeps one of two of a second and that is nothing new to read.</remarks>
    private static string ReadState(PwEntry home) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Second(home.LastModificationTime)} {home.History.Select(version => Second(version.LastModificationTime)).Distinct().Count()}");

    private static bool IsRead(PwEntry home) => string.Equals(home.CustomData.Get(_splitRead), ReadState(home), StringComparison.Ordinal);

    private static void MarkRead(PwEntry home) => home.CustomData.Set(_splitRead, ReadState(home));

    private static IEnumerable<string> VariablesEverIn(PwEntry home) =>
        home.History.Append(home).SelectMany(version => version.Strings).Select(field => field.Key).Distinct(StringComparer.Ordinal).Where(HomeItems.IsVariable);

    /// <summary>The UUID of a Trash the upgrade makes, the same in every copy of the vault, so a merge finds one Trash and not two.</summary>
    private PwUuid UpgradeBinId => ToPwUuid(Agents.AcafIds.NameBased(new Guid(_database.RootGroup.Uuid.UuidBytes, bigEndian: true), "keypaste.recycle-bin"));

    /// <summary>Takes as this copy's Trash the one the upgrade made in another copy, which another app's merge brings in as an ordinary folder.</summary>
    /// <returns>Whether it did.</returns>
    private bool AdoptUpgradeBin()
    {
        if (Bin() is not null || _database.RootGroup.FindGroup(UpgradeBinId, true) is not { } made)
        {
            return false;
        }

        _database.RecycleBinUuid = made.Uuid;
        _database.RecycleBinChanged = After([_database.RecycleBinChanged]);
        return true;
    }

    /// <summary>
    /// The Trash, made where there is none and then dated by the vault, not now: another copy's change of the Trash or its settings is a
    /// person's and stays the later one.
    /// </summary>
    private PwGroup BinOfUpgrade()
    {
        if (Bin() is { } existing)
        {
            return existing;
        }

        DateTime changed = After([_database.RecycleBinChanged]);
        PwGroup bin = EnsureBin(UpgradeBinId);
        bin.CreationTime = changed;
        bin.LastModificationTime = changed;
        bin.LastAccessTime = changed;
        bin.LocationChanged = changed;
        _database.RecycleBinChanged = changed;
        return bin;
    }

    /// <summary>
    /// Records the deletion of each variable the person removed before the split, so another copy's item for it, made from an older version of
    /// the home item, is one that was deleted: a variable only the home item's history holds, and each one of a home item put in the Trash.
    /// </summary>
    /// <returns>How many it recorded or applied.</returns>
    private int RecordRemovals(SplitTally tally, HashSet<PwEntry> splitBefore)
    {
        var recorded = 0;
        PwGroup? bin = Bin();

        foreach (PwEntry home in _database.RootGroup.GetEntries(true))
        {
            foreach (var (name, at) in RemovalsOf(home, isDeleted: !splitBefore.Contains(home) && IsRecycled(home, bin)))
            {
                PwUuid id = SplitId(home, name);

                // Another app's merge applies no deletion, so the item of a value removed in another copy goes here, unless it was changed or moved since. The home item's history has the value.
                if (tally.Entries.TryGetValue(id, out PwEntry? own)
                    && (IsInBin(own.ParentGroup) || Second(own.LastModificationTime) >= Second(at) || Second(own.LocationChanged) > Second(home.LocationChanged)))
                {
                    continue;
                }

                own?.ParentGroup.Entries.Remove(own);
                tally.Entries.Remove(id);

                var isNew = tally.Deletions.TryAdd(id, at);

                if (isNew)
                {
                    _database.DeletedObjects.Add(Tombstone(id, at));
                }

                recorded += isNew || own is not null ? 1 : 0;
            }
        }

        return recorded;
    }

    /// <summary>
    /// The deletion of each variable a person took out of a home item, or, with <paramref name="isDeleted"/>, deleted with it: dated a second
    /// after its last value was set, so it is a deletion of that value and not of one another copy set since. None for any other item.
    /// </summary>
    private static List<(string Name, DateTime At)> RemovalsOf(PwEntry home, bool isDeleted)
    {
        List<(string, DateTime)> removals = [];

        if ((!HomeItems.IsHomeTitle(home.Strings.ReadSafe(PwDefs.TitleField)) && !HomeItems.IsRetiredTitle(home.Strings.ReadSafe(PwDefs.TitleField)))
            || ProjectOf(TagsWhenStaged(home)) is null)
        {
            return removals;
        }

        foreach (string name in VariablesEverIn(home))
        {
            List<ValueTimes> values = TimesOf(home, name, [], out Times? removal);
            ValueTimes? removed = home.Strings.Exists(name)
                ? isDeleted ? values.Find(value => SameValue(value.Value, home.Strings.Get(name))) : null
                : removal is { } gone ? values.Where(value => Second(value.First) < Second(gone.First)).MaxBy(value => value.First) : null;

            if (removed is not null)
            {
                removals.Add((name, After([removed.First])));
            }
        }

        return removals;
    }

    /// <summary>
    /// Each home item split before that is neither in its project's folder nor in the Trash and still holds a variable, with its project: another
    /// app's merge brings another copy's Trash in as an ordinary folder.
    /// </summary>
    private List<(PwGroup? Group, PwEntry Entry, string Project)> StrayHomeItems(SplitTally tally, IEnumerable<PwEntry> found)
    {
        HashSet<PwEntry> inFolders = [.. found];
        List<(PwGroup?, PwEntry, string)> strays = [];

        foreach (PwEntry entry in LiveEntries())
        {
            if (HomeItems.IsHomeTitle(entry.Strings.ReadSafe(PwDefs.TitleField)) && !inFolders.Contains(entry)
                && ProjectOf(TagsOf(entry)) is { } project
                && Splittable(entry, earlier: false).Exists(variable => tally.Knows(SplitId(entry, variable.Name))))
            {
                strays.Add((null, entry, project));
            }
        }

        return [.. strays.OrderBy(stray => stray.Item2.Uuid.ToHexString(), StringComparer.Ordinal)];
    }

    /// <summary>Whether the person put a deleted home item back in its project's folder: every variable of it was deleted, and before it was moved there.</summary>
    private static bool IsPutBack(SplitTally tally, PwGroup? group, PwEntry home, List<EntryField> variables) =>
        group is not null && variables.TrueForAll(variable => SplitId(home, variable.Name) is var id && !tally.Entries.ContainsKey(id)
            && tally.Deletions.TryGetValue(id, out DateTime at) && Second(at) < Second(home.LocationChanged));

    /// <summary>What a split has found and done so far.</summary>
    /// <param name="Entries">Every entry in the vault, the Trash's included, by UUID.</param>
    /// <param name="Deletions">When each object deleted for good was deleted.</param>
    /// <param name="Seen">Every entry of the copy this one is compared with, by UUID.</param>
    private sealed record SplitTally(Dictionary<PwUuid, PwEntry> Entries, Dictionary<PwUuid, DateTime> Deletions, Dictionary<PwUuid, PwEntry> Seen)
    {
        internal List<SplitVariable> Moved { get; } = [];

        internal List<SplitVariable> Settled { get; } = [];

        internal List<EntryName> InTrash { get; } = [];

        internal int Asked { get; set; }

        internal bool Knows(PwUuid id) => Entries.ContainsKey(id) || Deletions.ContainsKey(id);
    }

    /// <summary>One value a variable had on its home item, as its own item holds it, and when it became the value.</summary>
    /// <param name="Value">The value.</param>
    /// <param name="Type">Its type.</param>
    /// <param name="Guessed">Whether the type is a guess.</param>
    /// <param name="Hidden">Whether it is a hidden note.</param>
    /// <param name="Tags">The home item's tags then.</param>
    /// <param name="Since">When it became the value.</param>
    /// <param name="IsFirst">Whether the history starts with it, so it may have been set before <paramref name="Since"/>.</param>
    private sealed record VariableVersion(ProtectedString Value, FieldType Type, bool Guessed, HiddenNotes Hidden, List<string> Tags, DateTime Since, bool IsFirst);

    private static PwUuid SplitId(PwEntry home, string variable) => ToPwUuid(SplitVariable.IdOf(new Guid(home.Uuid.UuidBytes, bigEndian: true), variable));

    private Dictionary<PwUuid, PwEntry> EntriesByUuid()
    {
        Dictionary<PwUuid, PwEntry> entries = [];

        foreach (PwEntry entry in _database.RootGroup.GetEntries(true))
        {
            entries.TryAdd(entry.Uuid, entry);
        }

        return entries;
    }

    /// <summary>
    /// The items in the Trash, or kept in place with the Trash off, that a variable was split from: one whose item, by UUID, is in the vault or
    /// was deleted from it. A home item the person put in the Trash before any split is none, so nothing of it comes back.
    /// </summary>
    private List<PwEntry> HomeItemsSplitBefore(SplitTally tally) => HomeItemsSplitBefore(tally, Bin());

    private List<PwEntry> HomeItemsSplitBefore(SplitTally tally, PwGroup? bin) =>
    [
        .. _database.RootGroup.GetEntries(true)
            .Where(entry => (IsRecycled(entry, bin) || HomeItems.IsRetiredTitle(entry.Strings.ReadSafe(PwDefs.TitleField)))
                && entry.History.Append(entry).SelectMany(version => version.Strings).Select(field => field.Key).Distinct(StringComparer.Ordinal)
                    .Any(name => HomeItems.IsVariable(name) && tally.Knows(SplitId(entry, name))))
            .OrderBy(entry => Second(entry.CreationTime))
            .ThenBy(entry => entry.Uuid.ToHexString(), StringComparer.Ordinal),
    ];

    /// <summary>Names the own item of each variable a home item read before still holds, so what another copy still points at the home item follows it.</summary>
    private void SettleRead(SplitTally tally, PwEntry home)
    {
        foreach (string name in home.Strings.Select(field => field.Key).Where(HomeItems.IsVariable))
        {
            if (tally.Entries.GetValueOrDefault(SplitId(home, name)) is { } own && !IsInBin(own.ParentGroup))
            {
                tally.Settled.Add(SplitOf(home, name, own, FieldHolding(own, name), ProjectOf(TagsWhenStaged(home))));
            }
        }
    }

    private SplitVariable SplitOf(PwEntry home, string name, PwEntry own, string field, string? project) => new(
        new EntryName(project is null ? string.Empty : EnvConvention.GroupPath(project), home.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = home.Uuid.ToHexString() },
        name,
        new EntryName(PathOf(own.ParentGroup) ?? string.Empty, own.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = own.Uuid.ToHexString() })
    {
        OwnField = field,
    };

    /// <summary>Puts one variable of a home item where it belongs: the item it has already, when the home item's value is later, or a new one.</summary>
    /// <param name="tally">What the split has found and done.</param>
    /// <param name="home">The home item.</param>
    /// <param name="name">The variable.</param>
    /// <param name="project">The home item's project, or null when no version of it was in one.</param>
    /// <param name="group">The home item's group, or null for one split before.</param>
    /// <param name="returned">Whether the home item is live, so its value is kept in the item's history when it is not the later one.</param>
    /// <param name="isBack">Whether the person put the deleted home item back (<see cref="IsPutBack"/>).</param>
    /// <returns>The variable's own item, or null when there is none and none is made, since the person deleted it after this value was set.</returns>
    private PwEntry? Settle(SplitTally tally, PwEntry home, string name, string? project, PwGroup? group, bool returned, bool isBack = false)
    {
        PwUuid id = SplitId(home, name);
        List<VariableVersion> versions = VersionsOf(home, name);
        List<ValueTimes> values = TimesOf(home, name, [.. new[] { tally.Entries.GetValueOrDefault(id), tally.Seen.GetValueOrDefault(id), tally.Seen.GetValueOrDefault(home.Uuid) }.OfType<PwEntry>()], out Times? removal);
        ValueTimes? current = values.Find(value => SameValue(value.Value, home.Strings.Get(name)));

        // What a person removed since is no value to go back to.
        values.RemoveAll(value => value != current && removal is { } gone && Second(value.Last) < Second(gone.First));

        if (current is not null && versions[^1].IsFirst)
        {
            // Nothing before it is left here to be dated by, so an earlier date another item knows is written too.
            DateTime since = versions[^1].Since;
            versions = versions.ConvertAll(version => version.Since == since ? version with { Since = current.First } : version);
        }

        PwGroup? folder = group ?? (project is null ? null : FolderOf(project));
        PwEntry? split = tally.Entries.GetValueOrDefault(id);
        PwEntry? own = split is not null && !IsInBin(split.ParentGroup)
            ? split
            : (folder is null || project is null ? null : OwnItemOf(folder, home, name, [.. StagesOf(home, project)])) ?? split;

        if (own is not null)
        {
            var field = FieldHolding(own, name);
            DateTime since = SinceOf(own, name, field);
            var inBin = IsInBin(own.ParentGroup);
            ValueTimes? later = values.Where(value => Second(value.First) > Second(since)).MaxBy(value => value.First);

            if (later is null && inBin)
            {
                // Which of the two is later can't be told, and both stay: this one in use there, the other in its history.
                later = values.Where(value => Second(value.Last) > Second(since)).MaxBy(value => value.Last) is { } maybe ? maybe with { First = maybe.Last } : null;
            }

            var took = (later ?? current) is { } other && TakeIfLater(own, name, field, Version(other), keepsOther: returned);

            if (inBin)
            {
                if (took)
                {
                    tally.InTrash.Add(Split(own, field).Own);
                }

                return own;
            }

            (returned || took ? tally.Moved : tally.Settled).Add(Split(own, field));
            since = later?.First ?? since;

            if (values.Where(value => Second(value.Last) > Second(since) && !SameValue(value.Value, own.Strings.Get(field))).MaxBy(value => value.Last) is { } unproven)
            {
                Ask(tally, own, name, field, Version(unproven));
            }

            return own;
        }

        var deleted = tally.Deletions.TryGetValue(id, out DateTime at);

        if (project is null || (!deleted && !returned && !WasHomeItem(home)))
        {
            return null;
        }

        // Before any split the .env item says what each variable is, and so does one a person put back; after one, its history may hold two copies' versions.
        var compares = !isBack && (deleted || WasSplit(home));
        List<ValueTimes> open = compares && deleted ? values.FindAll(value => Second(value.Last) > Second(at)) : values;
        ValueTimes? chosen = compares && (deleted || current is not null) ? open.MaxBy(value => value.First) : current;

        if (chosen is null)
        {
            return null;
        }

        List<VariableVersion> held = chosen == current ? versions : [.. versions.Where(version => Second(version.Since) < Second(chosen.First)), Version(chosen)];
        PwEntry made = MakeOwnItem(folder ?? EnsureGroup(EnvConvention.GroupPath(project)), home, id, name, held);

        if (deleted)
        {
            // Changed after its deletion, which another copy may already have merged.
            StampAfter(made, [at]);
        }

        Untombstone(id);
        tally.Entries[id] = made;
        tally.Moved.Add(Split(made, name));

        if (compares && open.Where(value => value != chosen && Second(value.Last) > Second(chosen.First)).MaxBy(value => value.Last) is { } either)
        {
            Ask(tally, made, name, name, Version(either));
        }

        return made;

        VariableVersion Version(ValueTimes value) => versions.FindLast(version => SameValue(version.Value, value.Value))! with { Since = value.First };

        SplitVariable Split(PwEntry item, string field) => SplitOf(home, name, item, field, project);
    }

    /// <summary>Whether the upgrade split a home item before, in this copy or in one merged into it.</summary>
    private static bool WasSplit(PwEntry home) =>
        home.History.Append(home).Any(version => version.CustomData.Exists(_splitRead) || version.CustomData.Exists(_splitVariables));

    /// <summary>When something can have happened last: at <paramref name="First"/>, or, where a history can't tell, as late as <paramref name="Last"/>.</summary>
    private readonly record struct Times(DateTime First, DateTime Last);

    /// <summary>One value a variable had on its home item, and when it can have been set last: at <paramref name="First"/>, or, where the history can't tell, as late as <paramref name="Last"/>.</summary>
    private sealed record ValueTimes(ProtectedString Value, DateTime First, DateTime Last);

    /// <summary>
    /// Every value a variable had on its home item, with when it was set. A value was set when the first version with it was saved. One that comes back
    /// after another value or a removal was either set again then, or is what another copy still had when it changed something else, which a merge
    /// that lists two copies' versions in one history leaves open, so both dates are given. Only a version that is the same in full as an earlier one
    /// settles it: an edit changes something, so it was not edited from that one.
    /// </summary>
    /// <param name="home">The home item.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="others">Items that may hold the value from before the history starts: the variable's own, and another copy's of both.</param>
    /// <param name="removal">When a person removed the variable from the item, dated as a value is, or null.</param>
    private static List<ValueTimes> TimesOf(PwEntry home, string variable, List<PwEntry> others, out Times? removal)
    {
        List<PwEntry> versions = [.. VersionsByDate(home)];
        List<ValueTimes> values = [];
        ProtectedString? before = null;
        DateTime? latest = null;
        removal = null;

        for (var at = 0; at < versions.Count; at++)
        {
            PwEntry version = versions[at];
            ProtectedString? value = version.Strings.Get(variable);

            if (value is null && (before is null || !IsRemovedByPerson(versions, at, variable)))
            {
                continue;
            }

            DateTime set = latest is { } known && !SameValue(value, before) && Second(version.LastModificationTime) <= Second(known) ? After([known]) : version.LastModificationTime;
            latest = latest is { } last && last > set ? last : set;

            var isSetAgain = !SameValue(value, before) && versions.Take(at).Any(earlier => HoldsTheSame(earlier, version));

            if (value is null)
            {
                removal = before is null ? removal : new Times(isSetAgain ? set : removal?.First ?? set, set);
            }
            else if (values.FindIndex(held => SameValue(held.Value, value)) is var index && index < 0)
            {
                DateTime first = before is null && values.Count == 0
                    ? others.SelectMany(VersionsByDate).Where(other => SameValue(other.Strings.Get(variable), value)).Select(other => other.LastModificationTime).Append(set).Min()
                    : set;
                values.Add(new ValueTimes(value, first, first));
            }
            else if (!SameValue(value, before))
            {
                values[index] = new ValueTimes(value, isSetAgain ? set : values[index].First, set);
            }

            before = value;
        }

        return values;
    }

    /// <summary>
    /// Whether a version is without a variable because a person removed it, not the upgrade: it does not name it, and the upgrade had not taken it out
    /// before, or the version still has another value from beside it, which the upgrade would have taken too. KeePassXC 2.7 keeps no custom data in a
    /// history, so there the upgrade's version is known by its date, the second after the one it changed.
    /// </summary>
    private static bool IsRemovedByPerson(List<PwEntry> versions, int at, string variable)
    {
        List<PwEntry> holding = versions[..at].FindAll(version => version.Strings.Exists(variable));

        return !SplitOff(versions[at]).Contains(variable, StringComparer.Ordinal)
            && !IsUpgrades(versions[at])
            && (!versions[..at].Exists(IsUpgrades)
                || versions[at].Strings.Any(field => HomeItems.IsVariable(field.Key) && holding.Exists(version => SameValue(version.Strings.Get(field.Key), field.Value))));

        bool IsUpgrades(PwEntry version) => !version.Strings.Exists(variable)
            && (SplitOff(version).Contains(variable, StringComparer.Ordinal)
                || holding.Exists(held => Second(version.LastModificationTime) == Second(held.LastModificationTime) + 1));
    }

    /// <summary>Whether two versions of an item hold the same fields and tags.</summary>
    private static bool HoldsTheSame(PwEntry one, PwEntry other) =>
        one.Strings.UCount == other.Strings.UCount && one.Strings.All(field => SameValue(field.Value, other.Strings.Get(field.Key)))
        && TagsOf(one).SequenceEqual(TagsOf(other), StringComparer.Ordinal);

    /// <summary>When a variable's own item got the value it holds.</summary>
    private static DateTime SinceOf(PwEntry own, string name, string field) => Dated(own, version => version.Strings.Get(field) ?? version.Strings.Get(name)).Last().Since;

    /// <summary>
    /// Puts a value that may be the later one beside the variable's own item, as another item like it, so the variable is on two items and the person picks one.
    /// Its UUID follows from the own item's and the value's date, so every copy makes the same one, and one the person took away is not made again.
    /// </summary>
    private static void Ask(SplitTally tally, PwEntry own, string name, string field, VariableVersion value)
    {
        PwUuid id = ToPwUuid(SplitVariable.IdOf(new Guid(own.Uuid.UuidBytes, bigEndian: true), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name}/{Second(value.Since)}")));

        if (tally.Knows(id))
        {
            return;
        }

        PwEntry other = own.CloneDeep();
        other.SetUuid(id, false);
        other.History.Clear();
        SetVariable(other, field, name, value);
        SetField(other, PwDefs.TitleField, FreeTitle(own.ParentGroup, name));
        other.CreationTime = value.Since;
        other.LastModificationTime = value.Since;
        own.ParentGroup.AddEntry(other, true);
        tally.Entries[id] = other;
        tally.Asked++;
    }

    private PwEntry MakeOwnItem(PwGroup group, PwEntry home, PwUuid id, string name, List<VariableVersion> versions)
    {
        DateTime since = versions[^1].Since;
        PwEntry own = new(false, false)
        {
            Uuid = id,
            CreationTime = home.CreationTime,
            ExpiryTime = home.CreationTime,
            LastAccessTime = since,

            // Its place is the home item's, so a person's later move of it on another copy, such as to the Trash, wins there.
            LocationChanged = IsInBin(home.ParentGroup) ? home.CreationTime : home.LocationChanged,
        };
        SetField(own, PwDefs.TitleField, FreeTitle(group, name));
        SetField(own, PwDefs.UserNameField, string.Empty);
        SetField(own, PwDefs.PasswordField, string.Empty);
        SetField(own, PwDefs.UrlField, string.Empty);
        SetField(own, PwDefs.NotesField, string.Empty);
        group.AddEntry(own, true);

        foreach (VariableVersion version in versions)
        {
            if (own.Strings.Exists(name))
            {
                own.CreateBackup(null);
            }

            own.Strings.Set(name, version.Value);
            StoreLayout(own, [new LayoutField(name, version.Type, version.Guessed)]);
            WriteHiddenNotes(own, version.Hidden);
            Retag(own, version.Tags);
            own.LastModificationTime = version.Since;
        }

        TrimHistory(own);
        return own;
    }

    /// <summary>
    /// Every value a variable had on its home item, the earliest first and the current one last, each dated when it became the value. A version
    /// that changed only something else, such as another variable, is none; one that changed the tags or the type is another at the same date.
    /// </summary>
    private static List<VariableVersion> VersionsOf(PwEntry home, string name)
    {
        List<VariableVersion> versions = [];

        foreach (var (version, value, since, isFirst) in Dated(home, version => version.Strings.Get(name)))
        {
            if (value is null)
            {
                continue;
            }

            EntryField variable = FieldsOf(version).Single(field => string.Equals(field.Name, name, StringComparison.Ordinal));
            (FieldType type, bool guessed) = variable.Type is { } kept
                ? (kept, variable.IsTypeGuessed)
                : (FieldTypeGuesser.Guess(name, value.ReadString(), value.IsProtected), true);

            // A value protected since it was typed as one shown in the clear, as KeePassXC can, stays protected, as a guessed Secret.
            if (value.IsProtected && FieldTypes.Of(type).Group == FieldMenuGroup.CanBeShown)
            {
                (type, guessed) = (FieldType.Secret, true);
            }

            var protect = value.IsProtected || type == FieldType.Note || FieldTypes.Of(type).StartsHidden;
            VariableVersion own = new(
                value.WithProtection(protect),
                type,
                guessed,
                new HiddenNotes(variable.IsMarkedHidden ? [name] : [], HiddenNotesOf(version).Unread),
                TagsOf(version),
                since,
                isFirst);

            if (versions is [.., var last] && last.Since == own.Since && (last.Type, last.Guessed) == (type, guessed)
                && last.Tags.SequenceEqual(own.Tags, StringComparer.Ordinal))
            {
                versions[^1] = own;
            }
            else
            {
                versions.Add(own);
            }
        }

        // A home item kept in place with the Trash off left its stages, so a variable is tagged as the item last was in one.
        versions[^1] = versions[^1] with { Tags = TagsWhenStaged(home) };
        return versions;
    }

    /// <summary>An entry's versions by date, those of one second as the history lists them, and the current one last whatever its date.</summary>
    /// <remarks>By date and not by position, since a merge puts the version it displaced last, so two copies merged each way list one history in two orders.</remarks>
    private static IEnumerable<PwEntry> VersionsByDate(PwEntry entry) => entry.History.OrderBy(version => Second(version.LastModificationTime)).Append(entry);

    /// <summary>
    /// Each version of an entry (<see cref="VersionsByDate"/>) with a value it holds and when that became the value: the date of the earliest
    /// version in the unbroken run holding it, or, where a clock was behind, a second after everything before it.
    /// </summary>
    private static IEnumerable<(PwEntry Version, ProtectedString? Value, DateTime Since, bool IsFirst)> Dated(PwEntry entry, Func<PwEntry, ProtectedString?> read)
    {
        ProtectedString? before = null;
        DateTime since = default;
        DateTime? latest = null;
        var isFirst = true;

        foreach (PwEntry version in VersionsByDate(entry))
        {
            ProtectedString? value = read(version);

            if (latest is not { } known)
            {
                since = version.LastModificationTime;
            }
            else if (!SameValue(value, before))
            {
                since = Second(version.LastModificationTime) > Second(known) ? version.LastModificationTime : After([known]);
                isFirst = false;
            }

            before = value;
            latest = new[] { latest ?? since, since, version.LastModificationTime }.Max();
            yield return (version, value, since, isFirst);
        }
    }

    /// <summary>The variables a version says the upgrade took out of its home item.</summary>
    private static string[] SplitOff(PwEntry version) => version.CustomData.Get(_splitVariables)?.Split(' ') ?? [];

    private static bool SameValue(ProtectedString? one, ProtectedString? other) =>
        one is null ? other is null : other is not null && one.Equals(other, false);

    /// <summary>
    /// Gives an item a variable's value from its home item when that was set later than the item's own, whose value stays in the item's history;
    /// otherwise the item keeps its value and, with <paramref name="keepsOther"/>, the home item's goes into the history.
    /// </summary>
    /// <returns>Whether the item took it.</returns>
    private bool TakeIfLater(PwEntry own, string name, string field, VariableVersion other, bool keepsOther)
    {
        ProtectedString? Read(PwEntry version) => version.Strings.Get(field) ?? version.Strings.Get(name);
        ProtectedString? current = own.Strings.Get(field);

        if (SameValue(current, other.Value))
        {
            return false;
        }

        if (Second(other.Since) <= Second(Dated(own, Read).Last().Since))
        {
            if (keepsOther && !own.History.Any(version => SameValue(Read(version), other.Value)))
            {
                PwEntry version = own.CloneDeep();
                version.History.Clear();
                SetVariable(version, field, name, other);
                version.LastModificationTime = other.Since;
                version.CustomData.Set(PwEntry.KeptVersionKey, "1");
                var later = own.History.ToList().FindIndex(held => Second(held.LastModificationTime) > Second(other.Since));
                own.History.Insert(later < 0 ? own.History.UCount : (uint)later, version);
                TrimHistory(own);
            }

            return false;
        }

        own.CreateBackup(null);
        own.History.GetAt(own.History.UCount - 1).CustomData.Set(PwEntry.KeptVersionKey, "1");
        TrimHistory(own);
        SetVariable(own, field, name, other);
        own.LastModificationTime = other.Since;
        StampAfter(own, own.History.Select(version => version.LastModificationTime));
        return true;
    }

    /// <summary>Sets a variable's value on its own item with the type the home item gives it, but a type not shown in the clear that the person chose stays.</summary>
    private static void SetVariable(PwEntry own, string field, string name, VariableVersion version)
    {
        List<EntryField> fields = FieldsOf(own);
        var chosen = fields.Find(held => string.Equals(held.Name, field, StringComparison.Ordinal)) is { Type: { } type, IsTypeGuessed: false } && !FieldTypes.Of(type).IsFingerprinted;

        own.Strings.Set(field, version.Value.WithProtection(version.Value.IsProtected || own.Strings.Get(field) is { IsProtected: true }));

        if (!chosen)
        {
            LayoutField given = new(field, version.Type, version.Guessed);
            List<LayoutField> layout = fields.ConvertAll(held => string.Equals(held.Name, field, StringComparison.Ordinal) ? given : LayoutOf(held));
            StoreLayout(own, layout.Contains(given) ? layout : [.. layout, given]);
        }

        HiddenNotes hidden = version.Hidden.Names.Contains(name) ? version.Hidden with { Names = [field] } : version.Hidden;
        WriteHiddenNotes(own, HiddenNotesOf(own).With(hidden));
    }

    /// <summary>The field of an item that holds a variable: the one of its name, or the one it was renamed to, which is the one new field holding the same value in the version that no longer has the name.</summary>
    private static string FieldHolding(PwEntry own, string name)
    {
        List<PwEntry> versions = [.. VersionsByDate(own)];
        var field = name;

        for (var at = 0; at < versions.Count - 1; at++)
        {
            if (versions[at].Strings.Get(field) is { } value && !versions[at + 1].Strings.Exists(field))
            {
                List<string> renamed =
                [
                    .. versions[at + 1].Strings
                        .Where(held => !PwDefs.IsStandardField(held.Key) && !versions[at].Strings.Exists(held.Key) && SameValue(held.Value, value))
                        .Select(held => held.Key),
                ];

                if (renamed is [var to])
                {
                    field = to;
                }
            }
        }

        return own.Strings.Exists(name) || !own.Strings.Exists(field) ? name : field;
    }

    private void RemoveVariables(PwEntry home, List<EntryField> variables)
    {
        if (variables.Count == 0)
        {
            return;
        }

        home.CreateBackup(null);

        // Kept past the history limit: it holds when each value was set, which another copy's later edit of the item no longer does.
        home.History.GetAt(home.History.UCount - 1).CustomData.Set(PwEntry.KeptVersionKey, "1");
        TrimHistory(home);
        variables.ForEach(variable => home.Strings.Remove(variable.Name));
        home.CustomData.Set(_splitVariables, string.Join(' ', SplitOff(home).Concat(variables.Select(variable => variable.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
        MarkConverted(home);
    }

    /// <summary>Dates a change the upgrade made a second after the entry's latest version, not now, so two copies that each make it hold the same entry.</summary>
    private static void MarkConverted(PwEntry entry)
    {
        PruneLayout(entry);
        PruneHiddenNotes(entry);
        entry.LastModificationTime = After(entry.History.Append(entry).Select(version => version.LastModificationTime));
    }

    /// <summary>The group <c>env/&lt;project&gt;</c>, matched group by group, or null when the vault has none.</summary>
    private PwGroup? FolderOf(string project) =>
        _database.RootGroup.Groups.Where(group => string.Equals(group.Name, EnvConvention.RootGroup, StringComparison.Ordinal))
            .SelectMany(root => root.Groups)
            .FirstOrDefault(group => string.Equals(group.Name, project, StringComparison.Ordinal) && !IsInBin(group));

    /// <summary>A home item's tags, or, when it is in no project now, those of the latest version that was.</summary>
    private static List<string> TagsWhenStaged(PwEntry home) =>
        VersionsByDate(home).Reverse().Select(TagsOf).FirstOrDefault(tags => ProjectOf(tags) is not null) ?? TagsOf(home);

    private static string? ProjectOf(List<string> tags) =>
        tags.Select(ProjectTag.Read).FirstOrDefault(tag => tag.Kind == ProjectTagKind.Member && EnvConvention.IsValidProject(tag.Project!, out _))?.Project;

    /// <summary>The tags that put a home item, now or when it last was in a project, into this project's stages.</summary>
    private static List<string> StagesOf(PwEntry home, string project) =>
        TagsWhenStaged(home).FindAll(tag => ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member } member && string.Equals(member.Project, project, StringComparison.Ordinal));

    private static bool WasHomeItem(PwEntry entry) =>
        entry.History.Append(entry).Any(version => HomeItems.IsHomeTitle(version.Strings.ReadSafe(PwDefs.TitleField)));
}
