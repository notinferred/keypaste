extern alias KeePass;

using System.Globalization;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>The field of a record in <see cref="ReservedGroups.EnvItems"/> holding the UUID of the home item it is about.</summary>
    private const string _envHome = "keypaste.env-item";

    /// <summary>The field holding, line by line, what was read, taken or answered (<see cref="EnvRecordLines"/>).</summary>
    private const string _envRead = "keypaste.env-read";

    /// <summary>The field naming the variable whose value waits for the person.</summary>
    private const string _envName = "keypaste.env-name";

    /// <summary>The field holding that value; a record without it is about a removal.</summary>
    private const string _envValue = "keypaste.env-value";

    /// <summary>The field holding when that value was set, or the variable removed, in seconds since 1970, and when it was last set again if it was.</summary>
    private const string _envSet = "keypaste.env-set";

    /// <summary>The field holding which readings of the home item had that value.</summary>
    private const string _envSeen = "keypaste.env-seen";

    /// <summary>The field holding the home item's tags, a line each, which say what project and stages the variable was in.</summary>
    private const string _envTags = "keypaste.env-tags";

    /// <summary>What stands for a variable the home item does not hold, where another has its value's fingerprint.</summary>
    private const string _envAbsent = "-";

    /// <summary>Where a value one copy's upgrade took, and another's did not, was seen.</summary>
    private const string _seenTaken = "taken";

    /// <summary>What names a move of the home item, before its second, where others name a version by its own.</summary>
    private const string _seenMoved = "moved-";

    /// <summary>What names a value listed because it is later than the one in use, before its second (<see cref="ListLaterChanges"/>).</summary>
    private const string _seenLater = "later-";

    /// <summary>Every difference a home item shows since its split that the person has not answered.</summary>
    internal IReadOnlyList<EnvDifference> ReadEnvDifferences()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<EnvFinding> findings = ReadEnvFindings();

        if (findings.Count == 0)
        {
            return [];
        }

        HomeItemWork work = StartWork(findings);

        return
        [
            .. work.Findings.Where(finding => !IsAnswered(work.Readings, finding))
                .GroupBy(finding => (finding.Home, finding.Name, finding.Print))
                .Select(same => DifferenceOf(work, same.MinBy(finding => finding.Set)!))
                .OfType<EnvDifference>()
                .OrderBy(difference => difference.Project, StringComparer.Ordinal)
                .ThenBy(difference => string.Join(' ', difference.Environments), StringComparer.Ordinal)
                .ThenBy(difference => difference.Key, StringComparer.Ordinal)
                .ThenBy(difference => difference.EnvChangedAgain ?? difference.EnvChanged),
        ];
    }

    /// <summary>The value a listed difference has on the home item.</summary>
    /// <param name="difference">The difference, as <see cref="ReadEnvDifferences"/> gave it.</param>
    /// <returns>The value, or null when the home item lost the variable or the difference no longer waits.</returns>
    internal string? ReadEnvDifferenceValue(EnvDifference difference)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return WaitingFor(StartWork(ReadEnvFindings()), difference).FirstOrDefault()?.Value?.ReadString();
    }

    /// <summary>Records the answer for every listed value of one variable, putting one of them in use or none.</summary>
    /// <param name="listed">The variable's differences, as <see cref="ReadEnvDifferences"/> gave them.</param>
    /// <param name="taken">The one to use, or null to leave the variable as it is.</param>
    /// <returns>Whether each still waited for an answer. Nothing changes otherwise.</returns>
    internal bool AnswerEnvDifferences(IReadOnlyList<EnvDifference> listed, EnvDifference? taken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        HomeItemWork work = StartWork(ReadEnvFindings());

        if (listed.Count == 0 || listed.Any(difference => WaitingFor(work, difference).Count == 0))
        {
            return false;
        }

        if (taken is not null)
        {
            Take(work, WaitingFor(work, taken).MinBy(finding => finding.Set)!);
        }

        foreach (EnvDifference difference in listed)
        {
            Settle(work, difference.Home, difference.Key, difference.Print, byPerson: true);
        }

        return true;
    }

    private HomeItemWork StartWork(List<EnvFinding> findings) =>
        new(EntriesByUuid(), ReadEnvReadings(), findings, new(() => new ProjectPlaces(ProjectRecords.Parse(ReadProjectRecords()))));

    private static List<EnvFinding> WaitingFor(HomeItemWork work, EnvDifference difference) => work.Findings.FindAll(finding =>
        finding.Home == difference.Home && finding.Name == difference.Key && finding.Print == difference.Print && !IsAnswered(work.Readings, finding));

    /// <summary>Puts a home item's value in use on the variable's own item, brought back or made where there is none, or removes the variable as the home item did.</summary>
    /// <remarks>With the Trash off an item stays without the variable, whose value its history keeps, as when a person removes one (<see cref="EnvStore.Remove"/>).</remarks>
    private void Take(HomeItemWork work, EnvFinding finding)
    {
        Dictionary<PwUuid, PwEntry> entries = work.Entries;
        string name = finding.Name;
        List<string> tags = TagsNow(work, finding.Home, name, finding.Tags);
        List<PwEntry> owners = OwnersOf(work, finding.Home, name, tags);

        if (finding.Value is not { } value)
        {
            foreach (PwEntry owner in owners)
            {
                string held = FieldHolding(owner, name);

                if (!RecyclesItems || HoldsMore(owner, FieldsOf(owner).FindAll(field => string.Equals(field.Name, held, StringComparison.Ordinal))))
                {
                    KeepRevision(owner);
                    owner.Strings.Remove(held);
                    MarkEdited(owner);
                }
                else
                {
                    _ = Recycle(owner.ParentGroup, owner);
                }
            }

            WriteKept(work, finding.Home, name, [], Now);
            return;
        }

        PwUuid id = SplitId(finding.Home, name);
        VariableVersion version = VersionFor(entries, finding, value) with { Tags = tags };

        if ((owners.Count > 0 ? owners[0] : entries.GetValueOrDefault(id)) is not { } own)
        {
            PwGroup group = ProjectOf(tags) is { } project ? FolderOf(project) ?? EnsureGroup(EnvConvention.GroupPath(project)) : _database.RootGroup;
            PwEntry made = MakeOwnItem(group, id, name, [version], finding.Set, Now);
            StampAfter(made, [.. Deletions(_database).Where(deleted => deleted.Key.Equals(id)).Select(deleted => deleted.Value), Now]);
            Untombstone(id);
            return;
        }

        if (IsInBin(own.ParentGroup))
        {
            PwGroup back = ProjectOf(tags) is { } project ? FolderOf(project) ?? EnsureGroup(EnvConvention.GroupPath(project)) : _database.RootGroup;
            own.ParentGroup.Entries.Remove(own);
            MoveInto(back, own);
            Rejoin(own);
        }

        KeepRevision(own);

        if (TagsOf(own) is var had && TagsNow(work, finding.Home, name, had) is var now && !now.SequenceEqual(had, StringComparer.Ordinal))
        {
            IdentifiedItem before = Identify(own);
            Retag(own, now);
            FollowTags(own, before);
        }

        SetVariable(own, FieldHolding(own, name), name, version);
        MarkEdited(own);
    }

    /// <summary>A value as the home item held it, with its type, or, once the home item no longer has it, with a guessed one.</summary>
    private static VariableVersion VersionFor(Dictionary<PwUuid, PwEntry> entries, EnvFinding finding, ProtectedString value)
    {
        VariableVersion? held = entries.GetValueOrDefault(ToPwUuid(finding.Home)) is { } home
            ? VersionsOf(home, finding.Name).FindLast(version => SameValue(version.Value, value))
            : null;
        return held ?? new VariableVersion(value, FieldTypeGuesser.Guess(finding.Name, value.ReadString(), true), true, new HiddenNotes([], null), finding.Tags, finding.Set);
    }

    private EnvDifference? DifferenceOf(HomeItemWork work, EnvFinding finding)
    {
        List<string> tags = TagsNow(work, finding.Home, finding.Name, finding.Tags);
        List<PwEntry> owners = OwnersOf(work, finding.Home, finding.Name, tags);

        if (ProjectOf(tags) is not { } project || IsInUse(owners, finding))
        {
            return null;
        }

        PwEntry? own = owners.FirstOrDefault();
        string held = own is null ? finding.Name : FieldHolding(own, finding.Name);

        // A person can put the variable's own item in another project or stage, and it is listed where it is.
        if (own is not null && ProjectOf(TagsOf(own)) is { } elsewhere)
        {
            tags = TagsOf(own);
            project = tags.Exists(tag => string.Equals(ProjectTag.Read(tag).Project, project, StringComparison.Ordinal)) ? project : elsewhere;
        }

        return new EnvDifference(
            project,
            [.. tags.Select(ProjectTag.Read).Where(tag => string.Equals(tag.Project, project, StringComparison.Ordinal)).Select(tag => tag.Environment!).Distinct(StringComparer.Ordinal)],
            finding.Name,
            finding.Value is null ? EnvDifferenceKind.Removed : own is null ? EnvDifferenceKind.Added : EnvDifferenceKind.Changed)
        {
            Item = own is null ? null : new EntryName(PathOf(own.ParentGroup) ?? string.Empty, own.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = own.Uuid.ToHexString() },
            Field = own is null ? null : held,
            Changed = own is null ? null : new DateTimeOffset(Dated(own, version => version.Strings.Get(held) ?? version.Strings.Get(finding.Name)).Last().Since),
            EnvChanged = new DateTimeOffset(finding.Set),
            EnvChangedAgain = finding.SetAgain > finding.Set ? new DateTimeOffset(finding.SetAgain) : null,
            Home = finding.Home,
            Print = finding.Print,
        };
    }

    /// <summary>A home item's tags with the names its project and stages have now: a rename changes the tags of a person's items, not of a <c>.env</c> item set aside or a record.</summary>
    /// <param name="work">The pass.</param>
    /// <param name="home">The home item.</param>
    /// <param name="name">The variable, whose own item's links tell too, or null.</param>
    /// <param name="tags">The tags as they were.</param>
    private static List<string> TagsNow(HomeItemWork work, Guid home, string? name, List<string> tags)
    {
        List<ItemLink> links =
        [
            .. new[] { ToPwUuid(home), name is null ? null : SplitId(home, name) }
                .Select(id => id is null ? null : work.Entries.GetValueOrDefault(id)).OfType<PwEntry>()
                .SelectMany(entry => ReadIdentity(entry)?.Links ?? []),
        ];
        return [.. tags.Select(tag => work.Places.Value.TagNow(tag, links)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Whether the variable already is what the home item says: it has the value, or is on no item where the home item lost it.</summary>
    private static bool IsInUse(List<PwEntry> owners, EnvFinding finding) => IsInUse(owners, finding.Name, finding.Value);

    private static bool IsInUse(List<PwEntry> owners, string name, ProtectedString? value) =>
        value is null ? owners.Count == 0 : owners.Exists(owner => SameValue(owner.Strings.Get(FieldHolding(owner, name)), value));

    /// <summary>The items outside the Trash that hold a variable of a home item: its own, wherever it is, then any in the project's folder that is in the home item's stages.</summary>
    private List<PwEntry> OwnersOf(HomeItemWork work, Guid home, string name, List<string> tagged)
    {
        List<string> tags = TagsNow(work, home, name, tagged);
        List<PwEntry> owners = [];

        if (work.Entries.TryGetValue(SplitId(home, name), out PwEntry? own) && !IsInBin(own.ParentGroup) && own.Strings.Exists(FieldHolding(own, name)))
        {
            owners.Add(own);
        }

        if (ProjectOf(tags) is { } project && FolderOf(project) is { } folder)
        {
            HashSet<string> stages = [.. tags.Where(tag => string.Equals(ProjectTag.Read(tag).Project, project, StringComparison.Ordinal))];
            owners.AddRange(OwnItemsOf(folder, ToPwUuid(home), name, stages).Where(held => !ReferenceEquals(held, own)));
        }

        return owners;
    }

    /// <summary>
    /// Reads a home item split before, every version of it, and writes a record for the person of each value that it did not hold when it was read
    /// and that the variable does not have. A removal is one. Nothing is put in use, and no order is concluded from the history: a value is new
    /// when no reading had that version.
    /// </summary>
    /// <remarks>
    /// A version with the value taken at the split, or one answered since, says nothing new by itself, as an older keypaste writes the whole
    /// item when it changes another variable. It is listed when the variable had another value in between, or when the history no longer reaches back to a version read before, which could hide one.
    /// </remarks>
    private void ReadAgain(HomeItemWork work, PwEntry home)
    {
        Guid id = IdOf(home);
        EnvReading known = work.Readings[id];
        List<string> tags = TagsWhenStaged(home);

        if (ProjectOf(tags) is null)
        {
            return;
        }

        var wasHome = WasHomeItem(home);
        var recycled = IsInBin(home.ParentGroup) || string.Equals(home.ParentGroup.Name, RecycleBinName, StringComparison.Ordinal);
        var moved = Seconds(home.LocationChanged) > known.Place;
        var back = moved && !recycled && ProjectOf(TagsNow(work, id, null, tags)) is { } current && ReferenceEquals(home.ParentGroup, FolderOf(current));
        HashSet<string> staying = recycled ? [] : [.. VariablesOf(home).Select(field => field.Name).Except(LeavingVariables(home).Select(field => field.Name), StringComparer.Ordinal)];

        foreach (string name in (wasHome ? VariablesEverIn(home).Union(known.Names, StringComparer.Ordinal) : known.Names).Order(StringComparer.Ordinal).ToList())
        {
            if (staying.Contains(name) && !known.HasTaken(name))
            {
                continue;
            }

            List<PwEntry> owners = OwnersOf(work, id, name, tags);

            // A variable first set after the split is not one removed before that.
            List<EnvFact> facts = [.. FactsOf(home, name).SkipWhile(fact => fact.Value is null && !known.HasTaken(name))];
            string at = string.Create(CultureInfo.InvariantCulture, $"{_seenMoved}{Seconds(home.LocationChanged)}");

            if (moved && recycled && wasHome)
            {
                facts.Add(new EnvFact(_envAbsent, null, at, home.LocationChanged));
            }
            else if (back && VersionsByDate(home).LastOrDefault(IsHomeVersion)?.Strings.Get(name) is { } held)
            {
                facts.Add(new EnvFact(PrintOf(id, name, held), held, at, home.LocationChanged));
            }

            List<EnvFinding> waiting = work.Findings.FindAll(finding => finding.Home == id && finding.Name == name && !IsAnswered(work.Readings, finding));
            List<EnvFact> fresh = facts.FindAll(fact => !known.Knows(name, fact));

            foreach (IGrouping<string, EnvFact> same in fresh.GroupBy(fact => fact.Print, StringComparer.Ordinal).ToList())
            {
                if (waiting.Exists(finding => finding.Print == same.Key) || !SaysSomethingNew(known, name, same, facts, waiting))
                {
                    continue;
                }

                EnvFact fact = same.First();

                if (IsInUse(owners, name, fact.Value))
                {
                    Settle(work, id, name, fact.Print, byPerson: false, [.. same.Select(each => each.Seen)]);
                    continue;
                }

                // A value that came back was set again then, or is what another copy still had when it changed something else.
                List<DateTime> set = fact.Value is null
                    ? [same.Min(each => each.At)]
                    : [.. Dated(home, version => version.Strings.Get(name)).Where(version => SameValue(version.Value, fact.Value)).Select(version => version.Since)];
                WriteEnvFinding(work, new EnvFinding(null, id, name, fact.Print, fact.Value, set[0], set[^1], [.. same.Select(each => each.Seen)], tags));
            }
        }
    }

    /// <summary>Whether versions of a home item that no reading had, all with one value, say something the person was not told (<see cref="ReadAgain"/>).</summary>
    private static bool SaysSomethingNew(EnvReading known, string name, IGrouping<string, EnvFact> same, List<EnvFact> facts, List<EnvFinding> waiting)
    {
        if (!known.IsSettled(name, same.Key) || same.Any(fact => fact.IsMove) || waiting.Count > 0)
        {
            return true;
        }

        if (!facts.Exists(fact => known.Knows(name, fact)) || facts.Exists(fact => fact.Print != same.Key && !known.Knows(name, fact)))
        {
            return true;
        }

        long last = known.TimesOf(name, print => print == same.Key).DefaultIfEmpty(long.MinValue).Max();
        return known.TimesOf(name, print => print != same.Key).Any(time => time > last && time < same.Max(fact => Seconds(fact.At)));
    }

    private static bool IsHomeVersion(PwEntry version) => HomeItems.IsHomeTitle(version.Strings.ReadSafe(PwDefs.TitleField));

    /// <summary>What each version of a home item says of one variable. One without it says it was removed only while the title is a home item's: the split takes both away.</summary>
    private static List<EnvFact> FactsOf(PwEntry home, string name)
    {
        Guid id = IdOf(home);
        return
        [
            .. VersionsByDate(home)
                .Where(version => version.Strings.Exists(name) || IsHomeVersion(version))
                .Select(version => new EnvFact(PrintOf(id, name, version.Strings.Get(name)), version.Strings.Get(name), Seconds(version.LastModificationTime).ToString(CultureInfo.InvariantCulture), version.LastModificationTime)),
        ];
    }

    /// <summary>Takes a home item split before out of use again when a merge or a person brought it back with variables, which <see cref="ReadAgain"/> read.</summary>
    private void SetAsideAgain(HomeItemWork work, PwEntry home)
    {
        string title = home.Strings.ReadSafe(PwDefs.TitleField);

        if (!IsInBin(home.ParentGroup)
            && (HomeItems.IsHomeTitle(title) || HomeItems.IsRetiredTitle(title))
            && ProjectOf(TagsOf(home)) is { } project
            && LeavingVariables(home) is { Count: > 0 } variables)
        {
            SetAside(work, home, project, variables);
        }

        if (Seconds(home.LocationChanged) > work.Readings[IdOf(home)].Place)
        {
            EnvRecordLines place = new();
            place.Place(home);
            WriteEnvReading(work, IdOf(home), place);
        }
    }

    private static List<EntryField> VariablesOf(PwEntry home) => FieldsOf(home).FindAll(field => HomeItems.IsVariable(field.Name));

    private static List<EntryField> LeavingVariables(PwEntry home) => WithoutPlaceholders(home, VariablesOf(home));

    /// <summary>Names the item each variable of a home item is on now, so what another copy still points at the home item follows it.</summary>
    private void FollowOwnItems(HomeItemWork work, PwEntry home)
    {
        List<string> tags = TagsWhenStaged(home);

        foreach (string name in work.Readings[IdOf(home)].Names.Union(WasHomeItem(home) ? VariablesEverIn(home) : [], StringComparer.Ordinal).Where(name => !work.Moved.Exists(moved => moved.Field == name && moved.Home.Uuid == home.Uuid.ToHexString())).ToList())
        {
            if (OwnersOf(work, IdOf(home), name, tags) is [var own, ..])
            {
                work.Settled.Add(SplitOf(home, name, own, FieldHolding(own, name), ProjectOf(tags)));
            }
        }
    }

    /// <summary>
    /// Compares what copies upgraded apart took from one home item. Where they took different values no date picks: each value that is not in use
    /// goes on an item beside the variable's own, so a run asks for one. Where one copy's home item had lost the variable, or the person deleted
    /// its item, the difference is listed instead.
    /// </summary>
    /// <remarks>It also asks where the copies took one value but read different histories and the variable was set since, as the merge then chose between two dates.</remarks>
    private void OfferValuesTakenApart(HomeItemWork work, Guid home, EnvReading known)
    {
        List<string> unasked = [.. known.Splits.Keys.Where(split => !known.Asked.Contains(split)).Order(StringComparer.Ordinal)];

        if (known.Splits.Count < 2 || unasked.Count == 0)
        {
            return;
        }

        PwEntry? item = work.Entries.GetValueOrDefault(ToPwUuid(home));

        foreach (string name in known.Splits.Values.SelectMany(split => split.Taken.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList())
        {
            List<string> tags = item is not null ? TagsWhenStaged(item)
                : work.Entries.GetValueOrDefault(SplitId(home, name)) is { } split ? TagsOf(split) : [];
            List<KeyValuePair<string, EnvSplit>> took = [.. known.Splits.Where(split => split.Value.Taken.ContainsKey(name)).OrderBy(split => split.Key, StringComparer.Ordinal)];
            List<string> prints = [.. took.Select(split => split.Value.Taken[name]).Distinct(StringComparer.Ordinal)];
            List<PwEntry> owners = OwnersOf(work, home, name, tags);
            PwEntry? own = owners.FirstOrDefault();
            List<VariableVersion> versions = [.. item is null ? [] : VersionsOf(item, name), .. own is null ? [] : OwnVersionsOf(own, name)];
            HashSet<string> read = [.. known.Splits.Values.SelectMany(split => split.PrintsRead(name))];
            string inUse = PrintOf(home, name, own?.Strings.Get(FieldHolding(own, name)));

            if (prints.Count < 2 && !ReadDifferentValues(took, name))
            {
                continue;
            }

            List<(string Print, string Id)> offered =
            [
                .. prints.Where(print => !known.IsAnswered(name, print) && !took.Exists(split => known.Asked.Contains(split.Key) && split.Value.Taken[name] == print))
                    .Select(print => (print, took.Find(split => split.Value.Taken[name] == print).Key)),
            ];

            // What one copy's person set on the item since, where the other's value came to replace it.
            if (prints.Contains(inUse) && own is not null
                && OwnVersionsOf(own, name).FindLast(version => !read.Contains(PrintOf(home, name, version.Value))) is { } since)
            {
                offered.Add((PrintOf(home, name, since.Value), own.Uuid.ToHexString()));
            }

            foreach (var (print, from) in offered)
            {
                VariableVersion? version = versions.FindLast(held => PrintOf(home, name, held.Value) == print);

                if (print == inUse || (!prints.Contains(inUse) && IsReplaced(took, name, print)) || (version is null && print != _envAbsent) || IsInUse(owners, name, version?.Value))
                {
                    continue;
                }

                if (own is not null && version is not null)
                {
                    PutBeside(work, own, name, version, ToPwUuid(SplitVariable.IdOf(Guid.ParseExact(from, "N"), name)));
                    Settle(work, home, name, print, byPerson: false);
                }
                else if (!work.Findings.Exists(finding => finding.Home == home && finding.Name == name && finding.Print == print && !IsAnswered(work.Readings, finding)))
                {
                    WriteEnvFinding(work, new EnvFinding(null, home, name, print, version?.Value, version?.Since ?? AbsentSince(item, name), version?.Since ?? AbsentSince(item, name), [_seenTaken], tags));
                }
            }
        }

        EnvRecordLines asked = new();
        unasked.ForEach(asked.Ask);
        WriteEnvReading(work, home, asked);
    }

    /// <summary>Whether one of the readings had a value of the variable that another had not.</summary>
    private static bool ReadDifferentValues(List<KeyValuePair<string, EnvSplit>> splits, string name) =>
        splits.Exists(split => !split.Value.PrintsRead(name).SetEquals(splits[0].Value.PrintsRead(name)));

    /// <summary>Whether every copy that took another value had read each version with this one that the copies taking it had: it was replaced where it was known, and by a value set since.</summary>
    private static bool IsReplaced(List<KeyValuePair<string, EnvSplit>> splits, string name, string print) =>
        splits.Exists(split => split.Value.Taken[name] != print)
            && splits.Where(split => split.Value.Taken[name] == print).SelectMany(split => split.Value.VersionsRead(name, print)).ToList() is { Count: > 0 } versions
            && splits.Where(split => split.Value.Taken[name] != print).All(split => versions.TrueForAll(split.Value.VersionsRead(name, print).Contains));

    private static DateTime AbsentSince(PwEntry? home, string name) =>
        home is null ? DateTime.UnixEpoch : VersionsByDate(home).Where(version => !version.Strings.Exists(name)).Select(version => version.LastModificationTime).DefaultIfEmpty(home.LocationChanged).Max();

    /// <summary>Each value an item's variable had, the earliest first.</summary>
    private static List<VariableVersion> OwnVersionsOf(PwEntry own, string name)
    {
        string field = FieldHolding(own, name);
        return
        [
            .. Dated(own, version => version.Strings.Get(field) ?? version.Strings.Get(name))
                .Where(held => held.Value is not null)
                .Select(held => new VariableVersion(
                    held.Value!, FieldTypeGuesser.Guess(name, held.Value!.ReadString(), held.Value.IsProtected), true, new HiddenNotes([], null), TagsOf(held.Version), held.Since)),
        ];
    }

    /// <summary>Puts another value of a variable on an item like its own, beside it, so the variable is on two items. The UUID is the same in every copy that does it, and one the person took away is not made again.</summary>
    private void PutBeside(HomeItemWork work, PwEntry own, string name, VariableVersion version, PwUuid id)
    {
        if (work.Entries.ContainsKey(id) || Deletions(_database).ContainsKey(id))
        {
            return;
        }

        string field = FieldHolding(own, name);
        PwEntry other = own.CloneDeep();
        other.SetUuid(id, false);
        other.History.Clear();
        SetVariable(other, field, name, version);
        SetField(other, PwDefs.TitleField, FreeTitle(own.ParentGroup, name));
        other.CreationTime = version.Since;
        other.LastModificationTime = version.Since;
        own.ParentGroup.AddEntry(other, true);
        work.Entries[id] = other;
        work.Recorded++;
    }

    /// <summary>Records that this vault does without each variable of a home item that was in the Trash, or had lost them all, before any split, so another copy's value for one is compared with that.</summary>
    private void RecordEmptiedHomeItems(HomeItemWork work)
    {
        foreach (PwEntry home in work.Entries.Values.Where(entry => (IsInBin(entry.ParentGroup) || VariablesOf(entry).Count == 0)
            && HomeItems.IsHomeTitle(entry.Strings.ReadSafe(PwDefs.TitleField))
            && !work.Readings.ContainsKey(IdOf(entry))
            && ProjectOf(TagsWhenStaged(entry)) is not null
            && VariablesEverIn(entry).Any()).ToList())
        {
            EnvRecordLines read = new();
            read.Read(home, []);
            read.Place(home);

            foreach (string name in VariablesEverIn(home))
            {
                read.Took(name, null, IdOf(home));

                if (IsInBin(home.ParentGroup))
                {
                    read.Moved(home, name, null);
                }
            }

            WriteEnvReading(work, IdOf(home), read);
            work.First.Add(IdOf(home));
        }
    }

    /// <summary>
    /// Records as answered that a home item is without a variable another item of the stage held when it was first read: whoever deleted the one
    /// kept the other, as when a <c>.env</c> item is replaced by a new one.
    /// </summary>
    private void SettleWhatWasSeenTogether(HomeItemWork work)
    {
        foreach (Guid home in work.First)
        {
            EnvReading known = work.Readings[home];
            PwEntry item = work.Entries[ToPwUuid(home)];

            foreach (string name in known.Names.Order(StringComparer.Ordinal).ToList())
            {
                if (known.Splits.Values.All(split => split.Taken.GetValueOrDefault(name) == _envAbsent) && OwnersOf(work, home, name, TagsWhenStaged(item)).Count > 0)
                {
                    Settle(work, home, name, _envAbsent, byPerson: true, [.. known.MovesOf(name).Select(move => string.Create(CultureInfo.InvariantCulture, $"{_seenMoved}{Seconds(move.At)}"))]);
                }
            }
        }
    }

    /// <summary>
    /// Lists the latest value or removal of a variable, on the home item or on the variable's own item, when it is later than the value in use
    /// and the person was not asked about it. No order is enough to change a value, and any order is enough to ask.
    /// </summary>
    /// <remarks>It holds whatever the merges in between read, answered or replaced, so nothing later than what is in use stays unsaid.</remarks>
    private void ListLaterChanges(HomeItemWork work, Guid home, EnvReading known)
    {
        PwEntry? item = work.Entries.GetValueOrDefault(ToPwUuid(home));

        foreach (string name in known.Names.Order(StringComparer.Ordinal).ToList())
        {
            PwUuid id = SplitId(home, name);
            PwEntry? own = work.Entries.GetValueOrDefault(id);
            List<string> tags = item is not null ? TagsWhenStaged(item) : own is not null ? TagsOf(own) : [];
            List<PwEntry> owners = OwnersOf(work, home, name, tags);
            List<string> inUse = [.. owners.Select(owner => PrintOf(home, name, owner.Strings.Get(FieldHolding(owner, name)))).DefaultIfEmpty(_envAbsent).Distinct(StringComparer.Ordinal)];
            DateTime? deleted = Deletions(_database).TryGetValue(id, out DateTime at) ? at : null;
            List<EnvKept> kept = known.KeptOf(name);

            if (ProjectOf(tags) is null || inUse is not [var held] || (owners.Count == 0 && own is null && deleted is null && kept.Count == 0))
            {
                continue;
            }

            // Another value may wait already, which must not hide one set since.
            List<string> waiting = [.. work.Findings.Where(finding => finding.Home == home && finding.Name == name && !IsAnswered(work.Readings, finding)).Select(finding => finding.Print)];
            List<EnvFinding> gone = owners.Count == 0 ? KeptItemsGone(work, item, own, home, name, known, tags) : [];
            gone.RemoveAll(finding => waiting.Contains(finding.Print));
            gone.ForEach(finding => WriteEnvFinding(work, finding));
            waiting.AddRange(gone.Select(finding => finding.Print));

            // An answer covers whatever was there before what it was about, and so does deleting one of the variable's items.
            List<(EnvFact Fact, bool IsDecided)> facts = LatestFactsOf(item, own, deleted, home, name, known);
            facts.AddRange(FactsOfOtherItems(work, home, name, known, isOnNone: owners.Count == 0));
            DateTime since = owners.Select(owner => OwnVersionsOf(owner, name)[^1].Since)
                .Concat(facts.Where(fact => fact.IsDecided).Select(fact => fact.Fact.At))
                .Concat(kept.Where(pick => owners.Count == 0 ? pick.Item is null : owners.Exists(owner => owner.Uuid.Equals(pick.Item))).Select(pick => pick.At))
                .DefaultIfEmpty(DateTime.MinValue).Max();
            EnvFact? latest = facts.Select(fact => fact.Fact)
                .Where(fact => Second(fact.At) > Second(since))
                .OrderBy(fact => Second(fact.At)).ThenBy(fact => fact.Print == held)
                .LastOrDefault();

            if (latest is not null && latest.Print != held && !waiting.Contains(latest.Print))
            {
                WriteEnvFinding(work, new EnvFinding(null, home, name, latest.Print, latest.Value, latest.At, latest.At, [latest.Seen], tags));
            }
        }
    }

    /// <summary>
    /// The value of each item the person kept when deleting another of the variable's, where it is gone now too: two copies whose persons each
    /// kept the item the other deleted leave the variable on none, which neither chose. Deleting the last one in keypaste says the person wants none.
    /// </summary>
    private List<EnvFinding> KeptItemsGone(HomeItemWork work, PwEntry? item, PwEntry? own, Guid home, string name, EnvReading known, List<string> tags)
    {
        List<EnvKept> kept = known.KeptOf(name);
        DateTime none = kept.Where(pick => pick.Item is null).Select(pick => pick.At).DefaultIfEmpty(DateTime.MinValue).Max();
        List<EnvFinding> gone = [];

        foreach (EnvKept pick in kept.Where(pick => pick.Item is not null && pick.At > none).GroupBy(pick => pick.Item).Select(same => same.MaxBy(pick => pick.At)!))
        {
            PwEntry? held = work.Entries.GetValueOrDefault(pick.Item!);

            // One outside the Trash lost the variable by an edit, which is a person's.
            if (held is not null && !IsInBin(held.ParentGroup))
            {
                continue;
            }

            VariableVersion? version = held is not null
                ? OwnVersionsOf(held, name).LastOrDefault()
                : (item is null ? [] : VersionsOf(item, name)).Concat(own is null ? [] : OwnVersionsOf(own, name)).LastOrDefault(each => PrintOf(home, name, each.Value) == pick.Print);

            if (version is null)
            {
                continue;
            }

            string print = PrintOf(home, name, version.Value);
            string[] seen = [LaterAt(pick.At), LaterAt(version.Since)];

            if (!known.IsDecided(name, print, seen[..1]) && !gone.Exists(finding => finding.Print == print))
            {
                gone.Add(new EnvFinding(null, home, name, print, version.Value, version.Since, version.Since, seen, tags));
            }
        }

        return gone;
    }

    /// <summary>What the variable's other items in the Trash say of it: a value set after the item was deleted, as on another copy, or, where the variable is on none, the deletion.</summary>
    private IEnumerable<(EnvFact Fact, bool IsDecided)> FactsOfOtherItems(HomeItemWork work, Guid home, string name, EnvReading known, bool isOnNone)
    {
        IEnumerable<PwUuid> others = known.Splits.Keys.Select(split => ToPwUuid(SplitVariable.IdOf(Guid.ParseExact(split, "N"), name)))
            .Concat(known.KeptOf(name).Select(pick => pick.Item).OfType<PwUuid>())
            .Where(id => !id.Equals(SplitId(home, name)))
            .Distinct();

        foreach (PwEntry other in others.Select(work.Entries.GetValueOrDefault).OfType<PwEntry>().Where(entry => IsInBin(entry.ParentGroup)))
        {
            if (OwnVersionsOf(other, name).LastOrDefault() is { } last && Second(last.Since) > Second(other.LocationChanged))
            {
                string print = PrintOf(home, name, last.Value);
                yield return (new EnvFact(print, last.Value, LaterAt(last.Since), last.Since), known.IsDecided(name, print, [LaterAt(last.Since)]));
            }
            else if (isOnNone)
            {
                yield return (new EnvFact(_envAbsent, null, LaterAt(other.LocationChanged), other.LocationChanged), false);
            }
        }
    }

    private static string LaterAt(DateTime at) => string.Create(CultureInfo.InvariantCulture, $"{_seenLater}{Seconds(at)}");

    /// <summary>What the home item last held of a variable, each move of it, and what the variable's own item last held or that it is deleted, each with whether the person answered it.</summary>
    private List<(EnvFact Fact, bool IsDecided)> LatestFactsOf(PwEntry? item, PwEntry? own, DateTime? deleted, Guid home, string name, EnvReading known)
    {
        List<EnvFact> versions = item is null ? [] : [.. FactsOf(item, name).SkipWhile(fact => fact.Value is null && !known.HasTaken(name))];
        List<(EnvFact Fact, bool IsDecided)> facts = [];
        void Add(string print, ProtectedString? value, DateTime at, params string[] seen) =>
            facts.Add((new EnvFact(print, value, LaterAt(at), at), known.IsDecided(name, print, [LaterAt(at), .. seen])));

        if (versions is [.., var current])
        {
            List<EnvFact> run = [.. versions.AsEnumerable().Reverse().TakeWhile(fact => fact.Print == current.Print)];
            Add(current.Print, current.Value, run[^1].At, [.. run.Select(fact => fact.Seen)]);
        }

        List<VariableVersion> owned = own is null ? [] : OwnVersionsOf(own, name);
        Dictionary<string, ProtectedString?> values = new(StringComparer.Ordinal) { [_envAbsent] = null };

        foreach (ProtectedString value in versions.Select(fact => fact.Value).Concat(owned.Select(version => version.Value)).OfType<ProtectedString>())
        {
            values[PrintOf(home, name, value)] = value;
        }

        foreach (var (print, moved) in known.MovesOf(name).Where(move => values.ContainsKey(move.Print)))
        {
            Add(print, values[print], moved, string.Create(CultureInfo.InvariantCulture, $"{_seenMoved}{Seconds(moved)}"));
        }

        if (own is not null)
        {
            string field = FieldHolding(own, name);
            var (_, value, since) = Dated(own, version => version.Strings.Get(field) ?? version.Strings.Get(name)).Last();
            Add(PrintOf(home, name, value), value, since);

            if (IsInBin(own.ParentGroup))
            {
                Add(_envAbsent, null, own.LocationChanged);
            }
        }

        if (deleted is { } gone)
        {
            Add(_envAbsent, null, gone);
        }

        return facts;
    }

    /// <summary>
    /// Records which items still hold a variable of a home item when the person deletes one that did: that picks those, so the deletion is not
    /// listed as a change, and a kept one that is gone after a merge is (<see cref="KeptItemsGone"/>).
    /// </summary>
    private void RecordPick(PwEntry removed)
    {
        HomeItemWork work = StartWork([]);
        DateTime at = Deletions(_database).TryGetValue(removed.Uuid, out DateTime deleted) ? deleted : removed.LocationChanged;

        foreach (var (home, known) in work.Readings.Where(read => !ToPwUuid(read.Key).Equals(removed.Uuid)).ToList())
        {
            foreach (string name in known.Names.Where(name => removed.Strings.Exists(FieldHolding(removed, name))).ToList())
            {
                PwUuid id = SplitId(home, name);
                List<string> tags = TagsNow(work, home, name, work.Entries.GetValueOrDefault(ToPwUuid(home)) is { } item ? TagsWhenStaged(item) : TagsOf(work.Entries.GetValueOrDefault(id) ?? removed));

                if (removed.Uuid.Equals(id)
                    || (ProjectOf(tags) is { } project && EnvConvention.IsVariableField(name, removed.Strings.ReadSafe(PwDefs.TitleField))
                        && tags.Where(tag => string.Equals(ProjectTag.Read(tag).Project, project, StringComparison.Ordinal)).All(TagsOf(removed).Contains)))
                {
                    WriteKept(work, home, name, OwnersOf(work, home, name, tags), at);
                }
            }
        }
    }

    /// <summary>Records the items a person kept a variable on, or that they left it on none, which says something only after an earlier pick.</summary>
    private void WriteKept(HomeItemWork work, Guid home, string name, List<PwEntry> owners, DateTime at)
    {
        if (owners.Count == 0 && work.Readings.GetValueOrDefault(home)?.KeptOf(name) is not { Count: > 0 })
        {
            return;
        }

        EnvRecordLines pick = new();
        pick.Kept(name, [.. owners.Select(owner => (PrintOf(home, name, owner.Strings.Get(FieldHolding(owner, name))), owner.Uuid))], at);
        WriteEnvReading(work, home, pick);
    }

    /// <summary>Removes each waiting value that was answered, in this copy or another, or that the variable has by now, whose record is then no longer needed.</summary>
    private void CloseSettledFindings(HomeItemWork work)
    {
        foreach (EnvFinding finding in work.Findings.ToList())
        {
            if (IsAnswered(work.Readings, finding))
            {
                Drop(work, finding);
            }
            else if (IsInUse(OwnersOf(work, finding.Home, finding.Name, finding.Tags), finding))
            {
                Settle(work, finding.Home, finding.Name, finding.Print, byPerson: false);
            }
        }
    }

    /// <summary>Records that the person answered one value of a home item, or that the variable has it already: every version that holds it is known from then on.</summary>
    private void Settle(HomeItemWork work, Guid home, string name, string print, bool byPerson, params string[] also)
    {
        List<EnvFinding> answered = work.Findings.FindAll(finding => finding.Home == home && finding.Name == name && finding.Print == print);
        List<string> seen =
        [
            .. work.Entries.GetValueOrDefault(ToPwUuid(home)) is { } item ? FactsOf(item, name).Where(fact => fact.Print == print).Select(fact => fact.Seen) : [],
            .. answered.SelectMany(finding => finding.Seen),
            .. also,
        ];
        EnvRecordLines answer = new();
        answer.Answer(name, print, seen, byPerson);
        WriteEnvReading(work, home, answer);
        answered.ForEach(finding => Drop(work, finding));
    }

    private void Drop(HomeItemWork work, EnvFinding finding)
    {
        if (finding.Entry is { ParentGroup: { } group } entry)
        {
            Forget(group, entry);
            work.Recorded++;
        }

        work.Findings.Remove(finding);
    }

    private static bool IsAnswered(Dictionary<Guid, EnvReading> readings, EnvFinding finding) =>
        readings.TryGetValue(finding.Home, out EnvReading? known) && Array.Exists(finding.Seen, seen => known.Knows(finding.Name, finding.Print, seen));

    /// <summary>
    /// The fingerprint of a variable's value: the first 16 bytes of its HMAC-SHA256 keyed with the home item's UUID and the variable's name, in
    /// Base64, or <see cref="_envAbsent"/> for no value. Every copy of the vault makes the same one, and one value in two variables gives two.
    /// </summary>
    private static string PrintOf(Guid home, string name, ProtectedString? value)
    {
        if (value is null)
        {
            return _envAbsent;
        }

        byte[] held = value.ReadUtf8();

        try
        {
            return Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes($"{home:N}/{name}"), held).AsSpan(0, 16));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(held);
        }
    }

    /// <summary>A time in the whole seconds since 1970 that a record names it by.</summary>
    private static long Seconds(DateTime time) => Second(time) - Second(DateTime.UnixEpoch);

    /// <summary>What one version of a home item says of a variable.</summary>
    /// <param name="Print">The value's fingerprint, or <see cref="_envAbsent"/>.</param>
    /// <param name="Value">The value, or null.</param>
    /// <param name="Seen">What names the version: its second, or a move of the item.</param>
    /// <param name="At">When the version was made.</param>
    private sealed record EnvFact(string Print, ProtectedString? Value, string Seen, DateTime At)
    {
        internal bool IsMove => Seen.StartsWith(_seenMoved, StringComparison.Ordinal);
    }

    /// <summary>An item the person kept a variable on when deleting another that held it.</summary>
    /// <param name="Print">The fingerprint of its value then.</param>
    /// <param name="Item">The item, or null when the person left the variable on none.</param>
    /// <param name="At">When the other was deleted.</param>
    private sealed record EnvKept(string Print, PwUuid? Item, DateTime At);

    /// <summary>One value of a home item that waits for the person, as its record holds it.</summary>
    private sealed record EnvFinding(PwEntry? Entry, Guid Home, string Name, string Print, ProtectedString? Value, DateTime Set, DateTime SetAgain, string[] Seen, List<string> Tags);

    /// <summary>What one upgrade took from a home item, and what it read there.</summary>
    private sealed class EnvSplit
    {
        internal Dictionary<string, string> Taken { get; } = new(StringComparer.Ordinal);

        internal HashSet<(string Name, string Print, string Seen)> Read { get; } = [];

        internal HashSet<string> PrintsRead(string name) => [.. Read.Where(fact => fact.Name == name).Select(fact => fact.Print)];

        internal HashSet<string> VersionsRead(string name, string print) => [.. Read.Where(fact => fact.Name == name && fact.Print == print && !fact.Seen.StartsWith(_seenMoved, StringComparison.Ordinal)).Select(fact => fact.Seen)];
    }

    /// <summary>What every record of a home item says together.</summary>
    private sealed class EnvReading
    {
        private readonly HashSet<(string Name, string Print, string Seen)> _known = [];
        private readonly HashSet<(string Name, string Print)> _answered = [];
        private readonly HashSet<(string Name, string Print)> _same = [];
        private readonly HashSet<(string Name, string Print, string Seen)> _decided = [];
        private readonly List<(string Name, EnvKept Pick)> _kept = [];

        /// <summary>Each upgrade that split the item, by its record's UUID.</summary>
        internal Dictionary<string, EnvSplit> Splits { get; } = new(StringComparer.Ordinal);

        /// <summary>The splits already compared with the others.</summary>
        internal HashSet<string> Asked { get; } = new(StringComparer.Ordinal);

        /// <summary>When keypaste last put the item where it is.</summary>
        internal long Place { get; private set; } = long.MinValue;

        internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>Whether a version was read, or the one of the second before was, with the same value: keypaste dates what it changes itself a second after the version it changed.</summary>
        internal bool Knows(string name, EnvFact fact) =>
            Knows(name, fact.Print, fact.Seen) || (!fact.IsMove && Knows(name, fact.Print, (Seconds(fact.At) - 1).ToString(CultureInfo.InvariantCulture)));

        internal bool Knows(string name, string print, string seen) => _known.Contains((name, print, seen));

        internal bool HasTaken(string name) => Splits.Values.Any(split => split.Taken.ContainsKey(name));

        /// <summary>Whether the person took or left a value.</summary>
        internal bool IsAnswered(string name, string print) => _answered.Contains((name, print));

        /// <summary>Whether the person took or left a value as one of these showed it.</summary>
        internal bool IsDecided(string name, string print, IEnumerable<string> seen) => seen.Any(at => _decided.Contains((name, print, at)));

        /// <summary>The items the person kept the variable on, one for each time they deleted another.</summary>
        internal List<EnvKept> KeptOf(string name) => [.. _kept.Where(kept => kept.Name == name).Select(kept => kept.Pick)];

        /// <summary>Each value the item was moved with, back or to the Trash, and when.</summary>
        internal IEnumerable<(string Print, DateTime At)> MovesOf(string name) =>
            _known.Where(fact => fact.Name == name && fact.Seen.StartsWith(_seenMoved, StringComparison.Ordinal)).Select(fact => (fact.Print, TimeIn(fact.Seen[_seenMoved.Length..])));

        internal bool IsSettled(string name, string print) =>
            IsAnswered(name, print) || _same.Contains((name, print)) || Splits.Values.Any(split => split.Taken.TryGetValue(name, out string? taken) && taken == print);

        internal IEnumerable<long> TimesOf(string name, Func<string, bool> print) =>
            _known.Where(fact => fact.Name == name && print(fact.Print))
                .Select(fact => long.TryParse(fact.Seen, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long time) ? time : (long?)null).OfType<long>();

        /// <summary>Adds one record's lines; one no keypaste of this version writes is passed over.</summary>
        internal void Add(string record, string lines)
        {
            foreach (string[] line in lines.Split('\n').Select(line => line.Split(' ')))
            {
                switch (line)
                {
                    case ["took", var name, var print]:
                        SplitIn(record).Taken[name] = print;
                        Names.Add(name);
                        break;
                    case ["answered", var name, var print]:
                        _answered.Add((name, print));
                        Names.Add(name);
                        break;
                    case ["same", var name, var print]:
                        _same.Add((name, print));
                        Names.Add(name);
                        break;
                    case ["read", var name, var print, .. var seen]:
                        _known.UnionWith(seen.Select(at => (name, print, at)));
                        break;
                    case ["kept", var name, var print, var item, var at]:
                        _kept.Add((name, new EnvKept(print, Guid.TryParseExact(item, "N", out Guid id) ? ToPwUuid(id) : null, TimeIn(at))));
                        Names.Add(name);
                        break;
                    case ["compared", var split]:
                        Asked.Add(split);
                        break;
                    case ["place", var at] when long.TryParse(at, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long time):
                        Place = Math.Max(Place, time);
                        break;
                    default:
                        break;
                }
            }

            List<string[]> words = [.. lines.Split('\n').Select(line => line.Split(' '))];
            HashSet<(string, string)> decided = [.. words.Where(line => line is ["answered", _, _]).Select(line => (line[1], line[2]))];
            List<(string Name, string Print, string Seen)> read = [.. words.Where(line => line is ["read", _, _, ..]).SelectMany(line => line.Skip(3).Select(at => (line[1], line[2], at)))];
            _decided.UnionWith(read.Where(fact => decided.Contains((fact.Name, fact.Print))));

            if (Splits.TryGetValue(record, out EnvSplit? made))
            {
                made.Read.UnionWith(read);
            }
        }

        private EnvSplit SplitIn(string record)
        {
            if (!Splits.TryGetValue(record, out EnvSplit? split))
            {
                Splits[record] = split = new EnvSplit();
            }

            return split;
        }
    }

    /// <summary>The lines of a record being written: <c>took</c>, <c>answered</c>, <c>same</c>, <c>read</c>, <c>kept</c>, <c>compared</c> and <c>place</c> (docs/kdbx.md).</summary>
    private sealed class EnvRecordLines
    {
        private readonly HashSet<string> _lines = new(StringComparer.Ordinal);

        internal string Text => string.Join('\n', _lines);

        internal void Took(string name, ProtectedString? value, Guid home) => _lines.Add($"took {name} {PrintOf(home, name, value)}");

        internal void Answer(string name, string print, IEnumerable<string> seen, bool byPerson)
        {
            _lines.Add($"{(byPerson ? "answered" : "same")} {name} {print}");
            _lines.Add($"read {name} {print} {string.Join(' ', seen.Distinct(StringComparer.Ordinal))}");
        }

        /// <summary>The items a person kept a variable on when deleting another, with their values' fingerprints; none when it was the last.</summary>
        internal void Kept(string name, List<(string Print, PwUuid Item)> items, DateTime at)
        {
            foreach (var (print, item) in items.Select(kept => (kept.Print, kept.Item.ToHexString())).DefaultIfEmpty((_envAbsent, _envAbsent)))
            {
                _lines.Add(string.Create(CultureInfo.InvariantCulture, $"kept {name} {print} {item.ToLowerInvariant()} {Seconds(at)}"));
            }
        }

        internal void Ask(string split) => _lines.Add($"compared {split}");

        internal void Place(PwEntry home) => _lines.Add(string.Create(CultureInfo.InvariantCulture, $"place {Seconds(home.LocationChanged)}"));

        /// <summary>That a home item was put where it is with this value for a variable, or with none.</summary>
        internal void Moved(PwEntry home, string name, ProtectedString? value) =>
            _lines.Add(string.Create(CultureInfo.InvariantCulture, $"read {name} {PrintOf(IdOf(home), name, value)} {_seenMoved}{Seconds(home.LocationChanged)}"));

        /// <summary>Each value every version of a home item has for each variable it ever held but <paramref name="except"/>, with the versions that have it.</summary>
        internal void Read(PwEntry home, HashSet<string> except)
        {
            foreach (string name in VariablesEverIn(home).Where(name => !except.Contains(name)))
            {
                foreach (IGrouping<string, EnvFact> same in FactsOf(home, name).GroupBy(fact => fact.Print, StringComparer.Ordinal))
                {
                    _lines.Add($"read {name} {same.Key} {string.Join(' ', same.Select(fact => fact.Seen).Distinct(StringComparer.Ordinal))}");
                }
            }
        }
    }

    private Dictionary<Guid, EnvReading> ReadEnvReadings()
    {
        Dictionary<Guid, EnvReading> readings = [];

        foreach (var (entry, home) in EnvRecords())
        {
            if (entry.Strings.Get(_envRead) is { } lines)
            {
                AddReading(readings, home, entry.Uuid.ToHexString(), lines.ReadString());
            }
        }

        return readings;
    }

    private static void AddReading(Dictionary<Guid, EnvReading> readings, Guid home, string record, string lines)
    {
        if (!readings.TryGetValue(home, out EnvReading? reading))
        {
            readings[home] = reading = new EnvReading();
        }

        reading.Add(record, lines);
    }

    private List<EnvFinding> ReadEnvFindings() =>
    [
        .. EnvRecords().Where(record => record.Entry.Strings.Exists(_envName)).Select(record => new EnvFinding(
            record.Entry,
            record.Home,
            ReadField(record.Entry, _envName),
            PrintOf(record.Home, ReadField(record.Entry, _envName), record.Entry.Strings.Get(_envValue)),
            record.Entry.Strings.Get(_envValue),
            TimeIn(ReadField(record.Entry, _envSet).Split(' ')[0]),
            TimeIn(ReadField(record.Entry, _envSet).Split(' ')[^1]),
            ReadField(record.Entry, _envSeen).Split(' '),
            [.. ReadField(record.Entry, _envTags).Split('\n', StringSplitOptions.RemoveEmptyEntries)])),
    ];

    private static DateTime TimeIn(string seconds) =>
        DateTime.UnixEpoch.AddSeconds(uint.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out uint at) ? at : 0);

    /// <summary>Whether a home item was split in this vault.</summary>
    internal bool HoldsEnvRecords() => EnvRecords().Any();

    private IEnumerable<(PwEntry Entry, Guid Home)> EnvRecords()
    {
        foreach (var (_, entry) in InNamedGroups(ReservedGroups.EnvItems))
        {
            if (Guid.TryParseExact(ReadField(entry, _envHome), "N", out Guid home))
            {
                yield return (entry, home);
            }
        }
    }

    private void WriteEnvReading(HomeItemWork work, Guid home, EnvRecordLines lines)
    {
        PwEntry entry = NewEnvRecord(home, "Read of an old .env item", (_envRead, lines.Text));
        AddReading(work.Readings, home, entry.Uuid.ToHexString(), lines.Text);
        work.Recorded++;
    }

    private void WriteEnvFinding(HomeItemWork work, EnvFinding finding)
    {
        PwEntry entry = NewEnvRecord(
            finding.Home,
            "Value of an old .env item, waiting for an answer",
            (_envName, finding.Name),
            (_envSet, string.Create(CultureInfo.InvariantCulture, $"{Seconds(finding.Set)} {Seconds(finding.SetAgain)}")),
            (_envSeen, string.Join(' ', finding.Seen)),
            (_envTags, string.Join('\n', finding.Tags)));

        if (finding.Value is { } value)
        {
            entry.Strings.Set(_envValue, value.WithProtection(true));
        }

        work.Findings.Add(finding with { Entry = entry });
        work.Recorded++;
    }

    /// <summary>A new record under a random UUID, so two copies that each write one keep both and none says what it holds. Its fields are protected, as a value is.</summary>
    private PwEntry NewEnvRecord(Guid home, string title, params (string Name, string Value)[] fields)
    {
        PwEntry entry = NewEntry();
        SetField(entry, PwDefs.TitleField, title);
        SetField(entry, PwDefs.UserNameField, string.Empty);
        SetField(entry, PwDefs.PasswordField, string.Empty);
        SetField(entry, PwDefs.UrlField, string.Empty);
        SetField(entry, PwDefs.NotesField, string.Empty);
        entry.Strings.Set(_envHome, new ProtectedString(false, home.ToString("N")));

        foreach (var (name, value) in fields)
        {
            entry.Strings.Set(name, new ProtectedString(true, value));
        }

        EnsureGroup(ReservedGroups.EnvItems).AddEntry(entry, true);
        return entry;
    }
}
