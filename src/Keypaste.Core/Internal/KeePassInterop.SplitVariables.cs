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
            foreach (EntryField variable in WithoutPlaceholders(home, FieldsOf(home).FindAll(field => HomeItems.IsVariable(field.Name))))
            {
                Settle(tally, home, variable.Name, ProjectOf(TagsWhenStaged(home)), group: null, returned: false);
            }
        }

        return new HomeItemSplit(tally.Moved, tally.Settled, retired, tally.InTrash) { Removed = removed };
    }

    /// <summary>The custom data of a home item's version naming, space-separated, each variable the upgrade took out of it, which no person removed.</summary>
    private const string _splitVariables = "keypaste.split";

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

                if (tally.Entries.TryGetValue(id, out PwEntry? own))
                {
                    // Another app's merge applies no deletion, so the item of a value removed in another copy goes here, unless it was changed or moved since.
                    if (!IsInBin(own.ParentGroup) && Second(own.LastModificationTime) < Second(at) && Second(own.LocationChanged) <= Second(home.LocationChanged))
                    {
                        if (RecyclesItems)
                        {
                            _ = Recycle(own.ParentGroup, own);
                        }
                        else
                        {
                            Forget(own.ParentGroup, own);
                            tally.Entries.Remove(id);
                            tally.Deletions[id] = at;
                        }

                        recorded++;
                    }
                }
                else if (!tally.Deletions.ContainsKey(id))
                {
                    _database.DeletedObjects.Add(Tombstone(id, at));
                    tally.Deletions[id] = at;
                    recorded++;
                }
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

        List<PwEntry> versions = [.. VersionsByDate(home)];
        List<int?> parents = ParentsOf(versions);

        foreach (string name in versions.SelectMany(version => version.Strings).Select(field => field.Key).Distinct(StringComparer.Ordinal).Where(HomeItems.IsVariable))
        {
            // The version the last removal was made from; what the item holds now was not removed, but for a deletion of the whole.
            int? from = home.Strings.Exists(name)
                ? isDeleted ? versions.Count - 1 : null
                : Enumerable.Range(0, versions.Count).Reverse()
                    .Where(at => !versions[at].Strings.Exists(name) && parents[at] is { } parent && versions[parent].Strings.Exists(name) && !IsSplitOff(versions, parents, at, name))
                    .Select(at => parents[at]).FirstOrDefault();

            if (from is { } last)
            {
                removals.Add((name, After([SetAt(versions, parents, last, name, [])])));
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

        if (!returned && tally.Entries.GetValueOrDefault(id) is { } same && !IsInBin(same.ParentGroup) && SameValue(same.Strings.Get(name), home.Strings.Get(name)))
        {
            // What every open finds of a home item whose variables nobody changed.
            tally.Settled.Add(Split(same, name));
            return same;
        }

        List<VariableVersion> versions = VersionsOf(home, name);
        DateTime set = SetAt(home, name, [.. new[] { tally.Entries.GetValueOrDefault(id), tally.Seen.GetValueOrDefault(id), tally.Seen.GetValueOrDefault(home.Uuid) }.OfType<PwEntry>()]);
        VariableVersion latest = versions[^1] with { Since = set };

        if (versions[^1].IsFirst)
        {
            // Nothing before it is left here to be dated by, so an earlier date another item knows is written too.
            DateTime since = versions[^1].Since;
            versions = versions.ConvertAll(version => version.Since == since ? version with { Since = set } : version);
        }

        PwGroup? folder = group ?? (project is null ? null : FolderOf(project));
        PwEntry? split = tally.Entries.GetValueOrDefault(id);
        PwEntry? own = split is not null && !IsInBin(split.ParentGroup)
            ? split
            : (folder is null || project is null ? null : OwnItemOf(folder, home, name, [.. StagesOf(home, project)])) ?? split;

        if (own is not null)
        {
            var field = FieldHolding(own, name);
            var took = TakeIfLater(own, name, field, latest, keepsOther: returned);

            if (!IsInBin(own.ParentGroup))
            {
                (returned || took ? tally.Moved : tally.Settled).Add(Split(own, field));
            }
            else if (took)
            {
                tally.InTrash.Add(Split(own, field).Own);
            }

            return own;
        }

        var deleted = tally.Deletions.TryGetValue(id, out DateTime at);

        if (project is null
            || (deleted && !isBack && Second(latest.Since) <= Second(at))
            || (!deleted && !returned && !WasHomeItem(home)))
        {
            return null;
        }

        PwEntry made = MakeOwnItem(folder ?? EnsureGroup(EnvConvention.GroupPath(project)), home, id, name, versions);

        if (deleted)
        {
            // Changed after its deletion, which another copy may already have merged.
            StampAfter(made, [at]);
        }

        Untombstone(id);
        tally.Entries[id] = made;
        tally.Moved.Add(Split(made, name));
        return made;

        SplitVariable Split(PwEntry item, string field) => new(
            new EntryName(project is null ? string.Empty : EnvConvention.GroupPath(project), home.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = home.Uuid.ToHexString() },
            name,
            new EntryName(PathOf(item.ParentGroup) ?? string.Empty, item.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = item.Uuid.ToHexString() })
        {
            OwnField = field,
        };
    }

    /// <summary>
    /// When a home item's current value of a variable was set, to compare it with a value or a deletion elsewhere: the date of the version that
    /// brought it in, going back from each version to the one it was edited from (<see cref="EditedFrom"/>). Another app's merge lists two
    /// copies' versions in one history, so a version beside it that has another value, or that the upgrade took the variable out of, says
    /// nothing of when this value was set.
    /// </summary>
    /// <param name="home">The home item.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="others">Items that may hold the value from before the history starts: the variable's own, and another copy's of both.</param>
    private static DateTime SetAt(PwEntry home, string variable, List<PwEntry> others)
    {
        List<PwEntry> versions = [.. VersionsByDate(home)];
        return SetAt(versions, ParentsOf(versions), versions.Count - 1, variable, others);
    }

    private static DateTime SetAt(List<PwEntry> versions, List<int?> parents, int at, string variable, List<PwEntry> others)
    {
        ProtectedString? value = versions[at].Strings.Get(variable);

        while (parents[at] is { } from)
        {
            if (!SameValue(versions[from].Strings.Get(variable), value))
            {
                if (IsSplitOff(versions, parents, from, variable))
                {
                    break;
                }

                DateTime before = versions[from].LastModificationTime;
                return Second(versions[at].LastModificationTime) > Second(before) ? versions[at].LastModificationTime : After([before]);
            }

            at = from;
        }

        return others.SelectMany(VersionsByDate).Where(version => SameValue(version.Strings.Get(variable), value))
            .Append(versions[at]).Min(version => version.LastModificationTime);
    }

    /// <summary>For each version of a history the one it was edited from (<see cref="EditedFrom"/>), by index.</summary>
    private static List<int?> ParentsOf(List<PwEntry> versions) => [.. Enumerable.Range(0, versions.Count).Select(at => EditedFrom(versions, at))];

    /// <summary>
    /// The version of a history, by index, that the one at <paramref name="at"/> was edited from, or null for the first: the latest of those before it that differ
    /// from it in the fewest fields, one that differs in a single field before one that is the same, since an edit changes something. A variable the
    /// upgrade took out of a version counts twice against it, since an edit of a version from before that is likelier than one that put it back.
    /// </summary>
    private static int? EditedFrom(List<PwEntry> versions, int at) =>
        at == 0 ? null : Enumerable.Range(0, at).Reverse().MinBy(before => (Differences(versions[before], versions[at]) + TakenOut(versions, before).Count(versions[at].Strings.Exists)) switch
        {
            0 => 1,
            1 => 0,
            var many => many,
        });

    /// <summary>The variables the upgrade took out of a version: those it names, or, dated the second after the one before it by date, those only that one has.</summary>
    private static IEnumerable<string> TakenOut(List<PwEntry> versions, int at) => (at > 0 && Second(versions[at].LastModificationTime) == Second(versions[at - 1].LastModificationTime) + 1
            ? versions[at - 1].Strings.Select(field => field.Key).Where(HomeItems.IsVariable)
            : SplitOff(versions[at]))
        .Where(name => !versions[at].Strings.Exists(name));

    /// <summary>How many fields two versions of an item differ in, their tags counted as one.</summary>
    private static int Differences(PwEntry one, PwEntry other) =>
        one.Strings.Concat(other.Strings).Select(field => field.Key).Distinct(StringComparer.Ordinal).Count(name => !SameValue(one.Strings.Get(name), other.Strings.Get(name)))
        + (TagsOf(one).SequenceEqual(TagsOf(other), StringComparer.Ordinal) ? 0 : 1);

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

    /// <summary>
    /// Whether a version of a home item is without a variable because the upgrade took it out: it says so, or one edited from it does, or it is dated
    /// the second after the version it was edited from, as the upgrade dates its change, since KeePassXC 2.7 keeps no custom data in a history.
    /// </summary>
    private static bool IsSplitOff(List<PwEntry> versions, List<int?> parents, int at, string variable) =>
        !versions[at].Strings.Exists(variable)
        && (SplitOff(versions[at]).Contains(variable, StringComparer.Ordinal)
            || (parents[at] is { } from && versions[from].Strings.Exists(variable) && Second(versions[at].LastModificationTime) == Second(versions[from].LastModificationTime) + 1)
            || Enumerable.Range(at + 1, versions.Count - at - 1).Any(next => parents[next] == at && IsSplitOff(versions, parents, next, variable)));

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
