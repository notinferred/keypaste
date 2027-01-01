extern alias KeePass;
using System.Runtime.CompilerServices;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Collections;
using KeePass::KeePassLib.Interfaces;
using KeePass::KeePassLib.Security;
using Keypaste.Core.Agents;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Creates one empty group inside an existing one.</summary>
    internal GroupOutcome CreateGroup(string parentGroupPath, string name, out string created)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        created = string.Empty;

        if (LocateGroup(parentGroupPath) is not { } parent)
        {
            return GroupOutcome.ParentMissing;
        }

        if (!VaultNameRules.IsValidGroupName(name, out _))
        {
            return GroupOutcome.NameRefused;
        }

        if (IsReserved(parentGroupPath, name))
        {
            return GroupOutcome.NameReserved;
        }

        if (HasChildNamed(parent.Group, name, except: null))
        {
            return GroupOutcome.DestinationOccupied;
        }

        // Constructed exactly as EnsureGroup constructs one, so a group keypaste made is the same
        // object however it came to exist.
        var group = NewGroup(name, PwIcon.Folder);
        parent.Group.AddGroup(group, true);

        created = ChildPath(parentGroupPath, name);
        return GroupOutcome.Created;
    }

    /// <summary>Renames one group in place, carrying everything under it.</summary>
    internal GroupOutcome RenameGroup(string groupPath, string name, out string renamedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        renamedPath = string.Empty;

        // The root group has no name a person gave it and no parent to be renamed within.
        if (LocateGroup(groupPath) is not { Parent: { } parent } located)
        {
            return GroupOutcome.NothingMatched;
        }

        if (string.Equals(located.Group.Name, name, StringComparison.Ordinal))
        {
            return GroupOutcome.DestinationUnchanged;
        }

        if (!VaultNameRules.IsValidGroupName(name, out _))
        {
            return GroupOutcome.NameRefused;
        }

        string parentPath = PathOf(parent) ?? string.Empty;

        // Both directions of the same rule: a root group cannot become the env root, and the env
        // root cannot stop being it. Either silently moves a whole subtree into or out of where
        // keypaste writes a project's variables' own items.
        if (IsReserved(parentPath, name)
            || (parentPath.Length == 0
                && string.Equals(located.Group.Name, EnvConvention.RootGroup, StringComparison.Ordinal)))
        {
            return GroupOutcome.NameReserved;
        }

        if (HasChildNamed(parent, name, except: located.Group))
        {
            return GroupOutcome.DestinationOccupied;
        }

        string target = ChildPath(parentPath, name);

        if (RefuseCollision(Projected(null, null, located.Group, target), movedTogether: true) is { } collision)
        {
            return collision == OrganizeOutcome.DestinationOccupied
                ? GroupOutcome.DestinationOccupied
                : GroupOutcome.DestinationAmbiguous;
        }

        located.Group.Name = name;
        Touch(located.Group);

        renamedPath = target;
        return GroupOutcome.Renamed;
    }

    /// <summary>Moves one group, with everything under it, into another parent, mutating it in place.</summary>
    /// <remarks>
    /// Every check is a read and happens before the move, for the reason <see cref="Relocate"/> gives. Like
    /// an entry's move, it records nothing about where the group came from, so the file stays KDBX 4.0.
    /// </remarks>
    internal GroupOutcome MoveGroup(string groupPath, string destinationParentPath, out string movedPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        movedPath = string.Empty;

        if (LocateGroup(groupPath) is not { Parent: { } parent } located)
        {
            return GroupOutcome.NothingMatched;
        }

        if (IsKeypastesOwn(groupPath))
        {
            return GroupOutcome.NameReserved;
        }

        if (LocateGroup(destinationParentPath) is not { } destination)
        {
            return GroupOutcome.ParentMissing;
        }

        if (ReferenceEquals(destination.Group, located.Group) || destination.Group.IsContainedIn(located.Group))
        {
            return GroupOutcome.DestinationInside;
        }

        if (ReferenceEquals(destination.Group, parent))
        {
            return GroupOutcome.DestinationUnchanged;
        }

        string name = located.Group.Name;
        string target = ChildPath(destinationParentPath, name);

        // A move into keypaste's own groups would plant records there, and one out to the root under a
        // reserved name would make a group keypaste assigns meaning to.
        if (ReservedGroups.IsReserved(destinationParentPath)
            || ReservedGroups.IsReserved(target)
            || IsReserved(destinationParentPath, name))
        {
            return GroupOutcome.NameReserved;
        }

        if (HasChildNamed(destination.Group, name, except: null))
        {
            return GroupOutcome.DestinationOccupied;
        }

        if (RefuseCollision(Projected(null, null, located.Group, target), movedTogether: true) is { } collision)
        {
            return collision == OrganizeOutcome.DestinationOccupied
                ? GroupOutcome.DestinationOccupied
                : GroupOutcome.DestinationAmbiguous;
        }

        // Added before it is taken out, so a tree too deep for KeePassLib to hold is refused where it was.
        MoveInto(destination.Group, located.Group);
        parent.Groups.Remove(located.Group);

        movedPath = target;
        return GroupOutcome.Moved;
    }

    /// <summary>Deletes one folder and every folder inside it for good, moving each item they hold loose into the recycle bin.</summary>
    /// <remarks>
    /// <para>
    /// Each group removed leaves a tombstone, so a merge or another app does not bring it back, and none goes into the bin. Each item is
    /// recycled as <see cref="RemoveEntry"/> recycles one: its UUID, fields and history stay, and it names the group it was in, which a
    /// merge can keep because another copy put an item in it and <see cref="RestoreDeletedGroup"/> puts back.
    /// </para>
    /// <para>
    /// Without a recycle bin only an empty group is deleted; one holding anything is refused, because nothing could bring back what it holds.
    /// </para>
    /// </remarks>
    internal GroupOutcome DeleteGroup(string groupPath, out DeletedGroup? deleted)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        deleted = null;

        if (LocateGroup(groupPath) is not { Parent: not null } located)
        {
            return GroupOutcome.NothingMatched;
        }

        if (!VaultFolders.IsFolder(groupPath))
        {
            return GroupOutcome.NameReserved;
        }

        if (Bin() is { } held && held.IsContainedIn(located.Group))
        {
            return GroupOutcome.HoldsRecycleBin;
        }

        if (!_database.RecycleBinEnabled && (located.Group.Entries.UCount > 0 || located.Group.Groups.UCount > 0))
        {
            return GroupOutcome.NotEmpty;
        }

        List<PwGroup> groups = [located.Group, .. located.Group.GetGroups(true)];
        DeletedTree tree = new(
            [.. groups.Select(group => new RemovedGroup(group, group.ParentGroup.Uuid, group.ParentGroup.Groups.IndexOf(group)))],
            [.. groups.SelectMany(group => group.Entries.Select((entry, index) => new RecycledChild(IdentityOf(entry), group.Uuid, index, entry.PreviousParentGroup)))]);

        foreach (PwGroup group in groups)
        {
            foreach (PwEntry entry in group.Entries.ToList())
            {
                Recycle(group, entry);
            }
        }

        foreach (PwGroup group in Enumerable.Reverse(groups))
        {
            Forget(group.ParentGroup, group);
        }

        deleted = tree;
        return GroupOutcome.Deleted;
    }

    /// <summary>Puts a folder <see cref="DeleteGroup"/> removed back in its place, with every folder and item that was in it, or changes nothing.</summary>
    internal GroupOutcome RestoreDeletedGroup(DeletedGroup deleted, out string restoredPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        restoredPath = string.Empty;
        var tree = (DeletedTree)deleted;

        if (LiveGroup(tree.Groups[0].Parent) is not { } parent)
        {
            return GroupOutcome.ParentMissing;
        }

        if (HasChildNamed(parent, tree.Groups[0].Group.Name, except: null) || tree.Groups.Any(removed => Holds(removed.Group.Uuid)))
        {
            return GroupOutcome.DestinationOccupied;
        }

        PwGroup? bin = Bin();

        if (tree.Entries.Any(entry => bin is null || LocateRecycled(bin, entry.Id) is null))
        {
            return GroupOutcome.NothingMatched;
        }

        Dictionary<PwUuid, PwGroup> back = new() { [parent.Uuid] = parent };

        foreach ((PwGroup group, PwUuid within, int index) in tree.Groups)
        {
            PwGroup holder = back[within];
            MoveInto(holder, group);
            PutAt(holder.Groups, group, index);
            Untombstone(group.Uuid);

            // Changed no earlier than its deletion, which another copy may already have merged.
            Touch(group, parents: false);
            back[group.Uuid] = group;
        }

        foreach ((RecycledEntryId id, PwUuid within, int index, PwUuid previousParent) in tree.Entries)
        {
            (PwGroup from, PwEntry entry) = LocateRecycled(bin!, id)!.Value;
            from.Entries.Remove(entry);
            MoveInto(back[within], entry);
            PutAt(back[within].Entries, entry, index);
            entry.PreviousParentGroup = previousParent;
        }

        restoredPath = PathOf(tree.Groups[0].Group)!;
        return GroupOutcome.Restored;
    }

    /// <summary>Moves <paramref name="item"/>, just added last, to the place it had among its siblings.</summary>
    private static void PutAt<T>(PwObjectList<T> siblings, T item, int index)
        where T : class, IDeepCloneable<T>
    {
        siblings.Remove(item);
        siblings.Insert(Math.Min((uint)index, siblings.UCount), item);
    }

    /// <summary>What a folder's deletion removed, for its undo: each group, emptied, with its place, every parent first, and where each item was. No value is held here.</summary>
    private sealed class DeletedTree(IReadOnlyList<RemovedGroup> groups, IReadOnlyList<RecycledChild> entries) : DeletedGroup
    {
        internal IReadOnlyList<RemovedGroup> Groups { get; } = groups;

        internal IReadOnlyList<RecycledChild> Entries { get; } = entries;

        public override IReadOnlyList<RecycledEntryId> Items { get; } = [.. entries.Select(entry => entry.Id)];
    }

    private sealed record RemovedGroup(PwGroup Group, PwUuid Parent, int Index);

    private sealed record RecycledChild(RecycledEntryId Id, PwUuid Parent, int Index, PwUuid PreviousParent);

    /// <summary>Moves a whole group into the recycle bin, as KeePassXC deletes one. A test seam; keypaste itself puts no group there.</summary>
    internal void RecycleGroupUnchecked(string groupPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        (PwGroup? parent, PwGroup group) = LocateGroup(groupPath) ?? throw new VaultException($"'{groupPath}' is not a group in this vault.");
        MoveInto(EnsureBin(), group);
        parent!.Groups.Remove(group);
        group.PreviousParentGroup = parent.Uuid;
    }

    /// <summary>Whether a group is one keypaste assigns meaning to: the env root, or one of its own.</summary>
    private static bool IsKeypastesOwn(string groupPath) =>
        ReservedGroups.IsReserved(groupPath) || string.Equals(groupPath, EnvConvention.RootGroup, StringComparison.Ordinal);

    /// <summary>Sets a group's Auto-Type settings, which only KeePass and KeePassXC write, for a fixture to hold them.</summary>
    internal void SetGroupAutoTypeUnchecked(string groupPath, bool? enabled, string sequence)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var group = LocateGroup(groupPath)?.Group ?? throw new VaultException($"'{groupPath}' is not a group in this vault.");
        group.EnableAutoType = enabled;
        group.DefaultAutoTypeSequence = sequence;
    }

    /// <summary>Sets a group's notes, for building what KeePass and KeePassXC write; a test seam.</summary>
    internal void SetGroupNotesUnchecked(string groupPath, string notes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureGroup(groupPath).Notes = notes;
    }

    /// <summary>
    /// Adds a group without applying any of the rules, for building the shapes KeePassXC can make
    /// and keypaste refuses to.
    /// </summary>
    /// <remarks>
    /// A test seam, visible only through <c>InternalsVisibleTo</c>, so a fixture can build
    /// a vault with its recycle bin switched off: two sibling groups of one name is a vault
    /// keypaste has to have an answer for and has no supported way to write.
    /// </remarks>
    internal void AddGroupUnchecked(string parentGroupPath, string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureGroup(parentGroupPath).AddGroup(NewGroup(name, PwIcon.Folder), true);
    }

    /// <summary>The one live group at this path, and the group holding it.</summary>
    /// <returns>
    /// The group and its parent, with a null parent for the root group, or null when no group has
    /// that path. The recycle bin is not a group any of this can reach.
    /// </returns>
    /// <exception cref="VaultException">More than one group answers to that path.</exception>
    /// <remarks>
    /// The counterpart <see cref="EnsureGroup"/> is not: that one creates, and takes the first
    /// child of a matching name. This walks the tree and joins names the way <see cref="Collect"/>
    /// does, so it cannot disagree with the paths a listing reports — the shape of the defect
    /// that duplicate names cause, at group level.
    /// </remarks>
    private (PwGroup? Parent, PwGroup Group)? LocateGroup(string groupPath)
    {
        if (groupPath.Length == 0)
        {
            return (null, _database.RootGroup);
        }

        List<(PwGroup? Parent, PwGroup Group)> found = [];
        PwGroup? bin = Bin();

        Search(_database.RootGroup, string.Empty);

        if (found.Count > 1)
        {
            throw new VaultException(
                $"'{groupPath}' names {found.Count} groups. keypaste will not guess which one you " +
                "meant; rename one of them in KeePassXC.");
        }

        return found.Count == 0 ? null : found[0];

        void Search(PwGroup group, string path)
        {
            foreach (PwGroup child in group.Groups)
            {
                if (ReferenceEquals(child, bin))
                {
                    continue;
                }

                string childPath = ChildPath(path, child.Name);

                if (string.Equals(childPath, groupPath, StringComparison.Ordinal))
                {
                    found.Add((group, child));
                }

                Search(child, childPath);
            }
        }
    }

    /// <summary>
    /// Whether a name means something keypaste assigns rather than something a group may be called, in any letter case.
    /// </summary>
    /// <remarks>
    /// The bin is asked for directly rather than looked for among the siblings, because it is
    /// excluded from every traversal: a sibling scan would happily make a second group of its name
    /// that KeePassXC then draws as two trash cans. Creating <c>env</c> through this surface is
    /// refused while a variable's own item still makes it: it is the group keypaste writes
    /// those items under, not a folder somebody chose to make. Case is ignored throughout, since a
    /// group differing only in case reads as the reserved one to a person and to <see cref="ReservedGroups.IsReserved"/>.
    /// </remarks>
    private bool IsReserved(string parentGroupPath, string name)
    {
        if (string.Equals(name, RecycleBinName, StringComparison.OrdinalIgnoreCase)
            || (Bin() is { } bin && string.Equals(name, bin.Name, StringComparison.OrdinalIgnoreCase))
            || ReservedGroups.IsReserved(ChildPath(parentGroupPath, name)))
        {
            return true;
        }

        return parentGroupPath.Length == 0
            && string.Equals(name, EnvConvention.RootGroup, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasChildNamed(PwGroup parent, string name, PwGroup? except)
    {
        foreach (PwGroup child in parent.Groups)
        {
            if (!ReferenceEquals(child, except) && string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The group's path, or null when it is not connected to the root group.</summary>
    /// <summary>Each group's own name from the top of the vault down to <paramref name="group"/>, which a joined path cannot tell apart from a name holding a <c>/</c>.</summary>
    private static List<string> NamesOf(PwGroup group)
    {
        List<string> names = [];

        for (PwGroup? current = group; current?.ParentGroup is not null; current = current.ParentGroup)
        {
            names.Add(current.Name);
        }

        names.Reverse();
        return names;
    }

    /// <summary>Every live entry's name, tags and folders, and every live folder, by UUID as lower-case hex; the recycle bin and keypaste's own groups are left out.</summary>
    /// <param name="only">The one item to read, by its UUID as hex, or null for every item.</param>
    internal (IReadOnlyList<MappedItem> Items, IReadOnlyDictionary<string, MappedFolder> Folders) ReadAccessPlaces(string? only = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (only is null)
        {
            CountWholeRead();
        }

        List<MappedItem> items = [];
        Dictionary<string, MappedFolder> folders = new(StringComparer.Ordinal);
        CollectAccessPlaces(_database.RootGroup, string.Empty, [], Bin(), only is null ? null : new PwUuid(Convert.FromHexString(only)), items, folders);
        return (items, folders);
    }

    // Whether each value holds a placeholder, told once for as long as the vault holds that value, so no reading of the places reads every secret again.
    private readonly ConditionalWeakTable<ProtectedString, object> _filling = [];

    private static bool HoldsPlaceholder(ProtectedString value)
    {
        char[] chars = value.ReadChars();

        try
        {
            if (!KeePassPlaceholders.MayHoldPlaceholder(chars))
            {
                return false;
            }
        }
        finally
        {
            Array.Clear(chars);
        }

        return KeePassPlaceholders.HoldsPlaceholder(Uncached(value));
    }

    /// <summary>The fields each of an entry's values fills in from, by the names a request gives them.</summary>
    private Dictionary<RequestSubject, IReadOnlyList<RequestSubject>> FillsOf(PwEntry entry, string groupPath)
    {
        Dictionary<RequestSubject, IReadOnlyList<RequestSubject>> fills = [];
        PlaceholderFields? fields = null;

        foreach (var field in entry.Strings.Where(field => (bool)_filling.GetValue(field.Value, value => HoldsPlaceholder(value))))
        {
            fields ??= PlaceholderFieldsOf(entry, groupPath);
            var read = KeePassPlaceholders.Reads(Uncached(field.Value), () => fields, field.Key).Where(filled => filled != PwDefs.TitleField && filled != field.Key).Select(KeePassPlaceholders.Requested);
            var requested = RequestSubject.OfField(KeePassPlaceholders.Requested(field.Key));

            // A standard field and a custom one another program named as a request names it, such as password, are one subject.
            fills[requested] = [.. fills.GetValueOrDefault(requested, []).Union(read.Select(RequestSubject.OfField))];
        }

        return fills;
    }

    private void CollectAccessPlaces(PwGroup group, string groupPath, IReadOnlyList<string> within, PwGroup? bin, PwUuid? only, List<MappedItem> items, Dictionary<string, MappedFolder> folders)
    {
        foreach (PwEntry entry in only is null ? group.Entries : group.Entries.Where(entry => entry.Uuid.Equals(only)))
        {
            var id = Convert.ToHexStringLower(entry.Uuid.UuidBytes);
            FormerNames former = FormerNamesOf(entry);
            items.Add(new MappedItem(id, new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() }, TagsOf(entry), within)
            {
                Held = Identify(entry),
                Kind = KindOf(entry),
                IsKindUnknown = entry.CustomData.Get(ItemKinds.CustomDataKey) is { Length: > 0 } kept && !ItemKinds.TryParse(kept, out _),
                Former = former.Names.ToDictionary(field => RequestSubject.OfField(field.Key), field => (IReadOnlyList<RequestSubject>)[.. field.Value.Select(RequestSubject.OfField)]),
                IsFormerUnread = former.Unread is not null,
                Subjects = [.. entry.Strings.Select(field => field.Key).Where(field => !PwDefs.IsStandardField(field)).Select(RequestSubject.OfField), .. entry.Binaries.Select(attachment => RequestSubject.OfAttachment(attachment.Key))],
                Fills = FillsOf(entry, groupPath),
                Types = FieldsOf(entry).ToDictionary(field => RequestSubject.OfField(field.Name), field => FieldTypes.OfCustom(field.Name, KindOf(entry), TypeOrShape(entry, field), field.IsProtected)),
            });
        }

        foreach (PwGroup child in group.Groups)
        {
            var childPath = ChildPath(groupPath, child.Name);

            if (ReferenceEquals(child, bin) || ReservedGroups.IsReserved(childPath))
            {
                continue;
            }

            var id = Convert.ToHexStringLower(child.Uuid.UuidBytes);
            folders[id] = new MappedFolder(childPath, within);
            CollectAccessPlaces(child, childPath, [id, .. within], bin, only, items, folders);
        }
    }

    /// <summary>The group names of the one live entry with this name, or null when the vault holds none.</summary>
    internal IReadOnlyList<string>? GroupNamesOf(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? NamesOf(found.Group) : null;
    }

    private string? PathOf(PwGroup group)
    {
        List<string> segments = [];

        PwGroup? current = group;
        while (current is not null && !ReferenceEquals(current, _database.RootGroup))
        {
            segments.Add(current.Name);
            current = current.ParentGroup;
        }

        if (current is null)
        {
            return null;
        }

        segments.Reverse();
        return string.Join("/", segments);
    }

    private static string ChildPath(string groupPath, string name)
    {
        return groupPath.Length == 0 ? name : groupPath + "/" + name;
    }

    /// <summary>
    /// Every live entry directly in each group reached from the root by exactly the path's names, one group
    /// per segment, outside the recycle bin, in traversal order.
    /// </summary>
    /// <remarks>
    /// For keypaste's own records, which a group whose own name holds a <c>/</c> must not stand in for: a
    /// root group named <c>.keypaste/tokens</c> joins to the same path as <c>tokens</c> inside
    /// <c>.keypaste</c>, and only the second holds tokens. Exact case, as keypaste writes them: a person's
    /// <c>.KeyPaste</c> group is hidden, but never read, merged or deleted as records.
    /// </remarks>
    private List<(PwGroup Group, PwEntry Entry)> InNamedGroups(string groupPath) =>
        [.. NamedLevels(groupPath)[^1].SelectMany(group => group.Entries.Select(entry => (group, entry)))];

    /// <summary>Whether a group is one <see cref="InNamedGroups"/> reads for this path.</summary>
    private bool IsNamedGroup(PwGroup group, string groupPath) =>
        NamedLevels(groupPath)[^1].Exists(named => ReferenceEquals(named, group));

    /// <summary>For each segment of the path in turn, every group reached from the root by the names so far, outside the recycle bin.</summary>
    private List<List<PwGroup>> NamedLevels(string groupPath)
    {
        PwGroup? bin = Bin();
        List<PwGroup> level = [_database.RootGroup];
        List<List<PwGroup>> levels = [];

        foreach (string segment in groupPath.Split('/'))
        {
            level =
            [
                .. level.SelectMany(group => group.Groups)
                    .Where(child => !ReferenceEquals(child, bin) && string.Equals(child.Name, segment, StringComparison.Ordinal)),
            ];
            levels.Add(level);
        }

        return levels;
    }

    /// <summary>Resolves a group path, creating any segment that does not exist yet.</summary>
    /// <remarks>
    /// The first child of a matching name wins, which is right here and nowhere else: this answers
    /// "where should a new entry go", and a person holding two sibling groups of one name in
    /// KeePassXC gets the one KeePassXC also lists first. Finding an entry that already exists is
    /// <see cref="Locate"/>'s question, and that one is answered by traversal.
    /// A path that leads into the recycle bin is refused before anything is created: every read
    /// skips the bin, so an entry written there would be reported created and then never found,
    /// and stepping past the bin to a sibling of its name would draw two trash cans.
    /// One of keypaste's own groups is created with the UUID its path derives (<see cref="AcafIds.Group"/>)
    /// where no object holds it, so two copies that each create it create the same group and a merge
    /// leaves one; a group holding it elsewhere, renamed or recycled, is not brought back, since what
    /// it holds was set aside.
    /// </remarks>
    private PwGroup EnsureGroup(string groupPath)
    {
        PwGroup current = _database.RootGroup;
        if (groupPath.Length == 0)
        {
            return current;
        }

        if (!StoredText.CanHold(groupPath))
        {
            throw new VaultException($"The group name {StoredText.Unstorable}. Choose another.");
        }

        PwGroup? bin = Bin();
        string path = string.Empty;

        foreach (string segment in groupPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = ChildPath(path, segment);
            PwGroup? next = null;
            foreach (PwGroup child in current.Groups)
            {
                if (string.Equals(child.Name, segment, StringComparison.Ordinal))
                {
                    next = child;
                    break;
                }
            }

            if (next is not null && ReferenceEquals(next, bin))
            {
                throw new VaultException(
                    $"'{groupPath}' is inside the Trash; keypaste does not write there. Restore the item or choose another group.");
            }

            if (next is null)
            {
                next = NewGroup(segment, PwIcon.Folder);

                if (ReservedGroups.IsReserved(path) && ToPwUuid(AcafIds.Group(path)) is var id && !Holds(id))
                {
                    next.Uuid = id;
                    Untombstone(id);
                }

                current.AddGroup(next, true);
            }

            current = next;
        }

        return current;
    }
}
