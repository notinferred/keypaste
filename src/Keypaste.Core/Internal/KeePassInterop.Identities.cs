extern alias KeePass;

using KeePass::KeePassLib;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>What each item outside keypaste's own groups, the recycle bin's among them, is to each project.</summary>
    internal ProjectMemberships ReadMemberships()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return new ProjectMemberships(ProjectRecordText.Parse(ReadProjectRecords()), ReadIdentifiedItems);
    }

    /// <summary>What says which projects each item outside keypaste's own groups is in, the recycle bin's among them.</summary>
    internal IReadOnlyList<IdentifiedItem> ReadIdentifiedItems() => [.. ItemEntries().Select(Identify)];

    /// <summary>What the upgrade calculates the projects' IDs from, read before it makes or moves an item.</summary>
    internal ProjectIdSeeds ReadProjectIdSeeds() => new(_database.RootGroup.Uuid.ToHexString(), ReadIdentifiedItems());

    /// <summary>
    /// Gives every project, stage and tagged item of an earlier format its ID (<see cref="ProjectIdUpgrade"/>), what another app renamed
    /// matched back first, the links without a new time.
    /// </summary>
    /// <param name="seeds">What <see cref="ReadProjectIdSeeds"/> read before the upgrade changed an item.</param>
    internal void GiveProjectIds(ProjectIdSeeds seeds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        ProjectRecords.Repair(ReadProjectRecords(), () => ReadEnvEntries(), WriteConvertedRecord);
        var plan = ProjectIdUpgrade.Plan(ProjectRecordText.Parse(ReadProjectRecords()), seeds, ReadIdentifiedItems());
        ProjectRecords.Write(plan.Records, WriteConvertedRecord);

        foreach (var entry in ItemEntries())
        {
            if (plan.Links.TryGetValue(entry.Uuid.ToHexString(), out var links))
            {
                WriteIdentity(entry, links);
            }
        }
    }

    /// <summary>
    /// Joins what a merge left of the project records, matches back what another app renamed, makes again a record or stage only the items'
    /// links still name, and then settles the links, in memory, once the vault is in the current format.
    /// </summary>
    /// <returns>Whether anything changed.</returns>
    internal bool SettleProjects()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var changed = false;
        var stored = ReadProjectRecords();

        // Before another program's looser type can take a stricter one's place, so agents get neither by it.
        if (stored.Count > 0)
        {
            SeeEveryType();
        }

        ProjectRecords.Repair(stored, ReadEnvNames, Write);

        if (FormatVersion < VaultFormat.Current)
        {
            return changed;
        }

        ProjectRecords.Rebuild(ReadProjectRecords(), ReadIdentifiedItems(), Write);
        return SettleMemberships() || changed;

        bool Write(Guid? entry, string title, IReadOnlyDictionary<string, string> fields)
        {
            var written = WriteProjectRecord(entry, title, fields);
            changed |= written;
            return written;
        }
    }

    /// <summary>
    /// Writes down what the items' links leave to be worked out (<see cref="ProjectMemberships.Settled"/>), in memory and without a new
    /// time, so a later save can't erase the reason an item asks.
    /// </summary>
    /// <param name="founding">Projects just given their ID, whose tagged items are their first members.</param>
    /// <returns>Whether any link was written.</returns>
    internal bool SettleMemberships(IReadOnlySet<string>? founding = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var memberships = ReadMemberships();
        List<(PwEntry Entry, ItemIdentity Settled)> settled =
            [.. ItemEntries().Select(entry => (entry, memberships.Settled(Identify(entry), founding)!)).Where(pair => pair.Item2 is not null)];

        foreach (var (entry, links) in settled)
        {
            WriteIdentity(entry, links);
        }

        return settled.Count > 0;
    }

    /// <summary>
    /// Links an item to every project and stage its tags name, as the person confirmed them, and drops the links its tags no longer bear
    /// out, as an edit with one history revision. A name two projects share is linked to neither until <paramref name="project"/> says which.
    /// </summary>
    /// <param name="name">The item.</param>
    /// <param name="project">Any ID of the project meant, where two share a name, or null.</param>
    /// <returns>0 when there is no such item or its links already say so, otherwise 1.</returns>
    internal int ConfirmMemberships(EntryName name, string? project)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return 0;
        }

        var before = Identify(found.Entry);
        GivePlaces(before.Named);
        var memberships = ReadMemberships();
        var kept = before.EveryLink.Where(link => link.State == LinkState.Left && !before.Named.Contains(link.Named!)).ToList();
        var confirmed = Linked(memberships, before, kept, before.Named, project);

        if (!before.IsUnclear && ItemIdentity.Same(before.Identity, confirmed with { Number = before.Identity?.Number ?? 0 }))
        {
            return 0;
        }

        KeepRevision(found.Entry);
        WriteIdentity(found.Entry, confirmed);
        MarkEdited(found.Entry);
        return 1;
    }

    /// <summary>Replaces tags of an item as its project or stage is renamed, its links following the tags and saying what they said, as an edit with one history revision.</summary>
    /// <param name="name">The item.</param>
    /// <param name="renames">Each tag, and the one it becomes.</param>
    /// <returns>0 when there is no such item or it carries none of the tags, otherwise 1.</returns>
    internal int RenameTags(EntryName name, IReadOnlyList<(string From, string To)> renames)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || !renames.Any(rename => HasTag(found.Entry, rename.From)))
        {
            return 0;
        }

        var before = Identify(found.Entry);
        var settled = ReadMemberships().Settled(before) ?? before.Identity;
        KeepRevision(found.Entry);

        foreach (var (from, to) in renames.Where(rename => HasTag(found.Entry, rename.From)).ToList())
        {
            RemoveTagFrom(found.Entry, from);
            AddTagTo(found.Entry, to);
        }

        if (settled is not null)
        {
            var renamed = renames.Select(rename => (ProjectTag.Read(rename.From), rename.To)).ToList();
            WriteIdentity(found.Entry, settled with
            {
                Number = NextNumber(before),
                Links =
                [
                    .. settled.Links.Select(link => link.Named is { } named
                        && renamed.Find(rename => rename.Item1.Project == named.Project && rename.Item1.Environment == named.Environment) is { To: { } to }
                            ? link with { Tag = to }
                            : link),
                ],
            });
        }

        MarkEdited(found.Entry);
        return 1;
    }

    /// <summary>
    /// Marks every link to a project or stage being deleted as left, on items in Trash too, without a new time. So is one whose tag spells
    /// that place and means another: the tag goes with the deletion, and the person took the item out of nothing.
    /// </summary>
    /// <param name="deleted">Their IDs.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="stage">The stage's name, or null for the whole project.</param>
    /// <returns>Whether any link changed.</returns>
    internal bool LeavePlaces(IReadOnlySet<string> deleted, string project, string? stage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var places = ReadMemberships().Places;
        var keys = deleted.Select(places.KeyOf).ToHashSet(StringComparer.Ordinal);
        var changed = false;

        foreach (var entry in ItemEntries())
        {
            var item = Identify(entry);
            bool IsLeaving(ItemLink link) => link.State != LinkState.Left && (keys.Contains(places.KeyOf(link.Project)) || keys.Contains(places.KeyOf(link.Stage))
                || (link.Named is { } named && string.Equals(named.Project, project, StringComparison.Ordinal) && (stage is null || string.Equals(named.Environment, stage, StringComparison.Ordinal))));

            if (item.Identity is { } held && held.Links.Any(IsLeaving))
            {
                WriteIdentity(entry, held with { Number = NextNumber(item), Links = [.. held.Links.Select(link => IsLeaving(link) ? link with { State = LinkState.Left } : link)] });
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Has an item back from Trash join the deleted project or stage it was in, which comes back with it (<see cref="ProjectRecords.Revive"/>).</summary>
    private void Rejoin(PwEntry entry)
    {
        var before = Identify(entry);
        var back = ProjectRecords.Revive(ReadProjectRecords(), before.EveryLink.Where(link => link.Named is { } named && before.Named.Contains(named)).ToList(), WriteProjectRecord);

        if (back.Count > 0)
        {
            WriteIdentity(entry, Linked(ReadMemberships(), before, [.. before.EveryLink.Except(back)], back.Select(link => link.Named!).Distinct(), project: null));
        }
    }

    /// <summary>Has an item's links follow an edit of its tags in keypaste: a tag taken off takes its link along, but for one to a project or stage that had the name before the one the tag means now, and one put on links the item, its project and stage given IDs first.</summary>
    /// <param name="entry">The item, already retagged.</param>
    /// <param name="before">The item as it was.</param>
    private void FollowTags(PwEntry entry, IdentifiedItem before)
    {
        var after = Identify(entry);
        List<ProjectMembership> added = [.. after.Named.Except(before.Named)];
        List<ProjectMembership> removed = [.. before.Named.Except(after.Named)];

        if ((added.Count == 0 && removed.Count == 0) || (entry.ParentGroup is { } group && ReservedGroups.IsReserved(PathOf(group) ?? string.Empty)))
        {
            return;
        }

        var founded = GivePlaces(added);
        var memberships = ReadMemberships();
        var held = memberships.Settled(before, founded) ?? before.Identity;
        List<ItemLink> kept =
        [
            .. from link in held?.Links ?? []
               let isOff = link.State != LinkState.Left && link.Named is { } named && removed.Contains(named)
               where !isOff || memberships.IsSpelledElsewhere(link)
               select isOff ? link with { State = LinkState.Left } : link,
        ];
        var linked = Linked(memberships, after, kept, added, project: null);

        if (held is not null || linked.Links.Count > 0)
        {
            WriteIdentity(entry, linked with { Number = NextNumber(before) });
        }
    }

    private static ItemIdentity Linked(ProjectMemberships memberships, IdentifiedItem item, List<ItemLink> links, IEnumerable<ProjectMembership> joining, string? project)
    {
        var places = memberships.Places;

        foreach (var named in joining)
        {
            var live = places.LiveNamed(named.Project);
            var meant = live.Count == 1 ? live[0] : live.FirstOrDefault(place => project is not null && string.Equals(place.Key, places.KeyOf(project), StringComparison.Ordinal));

            if (meant?.LiveStages(named.Environment) is not [var stage])
            {
                continue;
            }

            var replaced = links.FindAll(link => string.Equals(places.KeyOf(link.Project), meant.Key, StringComparison.Ordinal)
                && (link.Named == named || string.Equals(places.KeyOf(link.Stage), stage.Key, StringComparison.Ordinal)));
            links.RemoveAll(replaced.Contains);
            links.Add(new ItemLink(meant.Id, stage.Id, ProjectMemberships.TagFor(item, named), LinkState.Member) { Later = replaced.Select(link => link.Later).Aggregate(default(string), LaterParts.Joined) });
        }

        return new ItemIdentity(item.Uuid, NextNumber(item), links) { Later = item.Identity?.Later };
    }

    /// <summary>Gives each named project and stage without an ID one, a project's tagged items becoming its first members.</summary>
    private IReadOnlySet<string> GivePlaces(IReadOnlyList<ProjectMembership> named)
    {
        var founded = ProjectRecords.GivePlaces(ReadProjectRecords(), named, ReadIdentifiedItems, WriteProjectRecord);

        if (founded.Count > 0)
        {
            SettleMemberships(founded);
        }

        return founded;
    }

    private static long NextNumber(IdentifiedItem item) => Math.Max(Math.Max(item.Identity?.Number ?? 0, item.EarlierNumber), 0) + 1;

    private IEnumerable<PwEntry> ItemEntries() =>
        _database.RootGroup.GetEntries(true).Where(entry => entry.ParentGroup is { } group && !ReservedGroups.IsReserved(PathOf(group) ?? string.Empty));

    private IdentifiedItem Identify(PwEntry entry) => new(entry.Uuid.ToHexString(), TagsOf(entry), ReadIdentity(entry))
    {
        InTrash = entry.ParentGroup is { } group && IsInBin(group),
        Created = entry.CreationTime,
        HasHistory = entry.History.UCount > 0,
        HoldsKeypasteData = entry.CustomData.Exists(ItemKinds.CustomDataKey) || entry.CustomData.Exists(_fieldLayout),
        EarlierIdentities = [.. entry.History.Select(ReadIdentity).OfType<ItemIdentity>()],
        UnlinkedNamed = Unlinked(entry),
        EarlierNamed = [.. entry.History.SelectMany(version => Memberships(TagsOf(version))).Distinct().Select(named => new ProjectMembership(named.Project, named.Environment))],
    };

    private static IReadOnlyList<ProjectMembership> Unlinked(PwEntry entry)
    {
        List<PwEntry> versions = [.. entry.History.OrderBy(version => version.LastModificationTime)];
        List<long> numbers = [.. versions.Append(entry).Select(version => ReadIdentity(version)?.Number ?? -1)];
        var last = versions.FindLastIndex(version => version.CustomData.Exists(ItemIdentity.CustomDataKey));

        // A version without links counts until keypaste gives the item links of a higher number, which take in what it knew then. Where the
        // links went with the version put back, only the versions left without any hidden data say where the item was.
        var unlinked = last >= 0 ? versions.Where((_, index) => numbers[index] < 0 && (index > last || (index > 0 && numbers.Take(index).Max() is var before and >= 0 && numbers.Skip(index).Max() <= before)))
            : numbers[^1] >= 0 ? [] : versions.Where(version => version.CustomData.Count == 0);
        return [.. unlinked.SelectMany(version => Memberships(TagsOf(version))).Distinct().Select(named => new ProjectMembership(named.Project, named.Environment))];
    }

    private static ItemIdentity? ReadIdentity(PwEntry entry) => ItemIdentity.Read(entry.CustomData.Get(ItemIdentity.CustomDataKey));

    private static void WriteIdentity(PwEntry entry, ItemIdentity identity) => entry.CustomData.Set(ItemIdentity.CustomDataKey, identity.Written());
}
