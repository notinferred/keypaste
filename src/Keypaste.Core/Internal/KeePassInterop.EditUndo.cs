extern alias KeePass;

using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>One item before an edit: a copy of everything in it, its history included, where it was, and what this computer knew its fields by.</summary>
    internal sealed record ItemFound(PwEntry Copy, PwUuid Group, PwUuid CameFrom, IReadOnlyDictionary<string, TypeLedger.KnownType> Known);

    /// <summary>One item no Undo of the edit can put back, by where it was and the second it last changed: one the edit was not expected to touch, or one of several under a UUID.</summary>
    internal readonly record struct ItemPassed(PwUuid Id, PwUuid Group, long Changed);

    /// <summary>The items before an edit.</summary>
    /// <param name="Held">Those the edit can change, copied.</param>
    /// <param name="Passed">Every other one, no value held.</param>
    /// <param name="AlsoInTrash">The UUIDs a copy in the Trash held too, so one of them deleted since can't be told from that copy.</param>
    internal sealed record ItemsFound(IReadOnlyList<ItemFound> Held, IReadOnlyList<ItemPassed> Passed, IReadOnlySet<PwUuid> AlsoInTrash);

    /// <summary>One item an edit made, changed, moved or deleted.</summary>
    /// <param name="Id">The item.</param>
    /// <param name="Name">The name it answered to.</param>
    /// <param name="Found">The item before the edit, or null for one the edit made.</param>
    /// <param name="Left">The item after it, which holds no value, or null for one it deleted for good.</param>
    internal sealed record EditedItem(PwUuid Id, EntryName Name, ItemFound? Found, ItemLeft? Left);

    /// <summary>An item as an edit left it: a keyed digest of all an undo would replace, its group with the second it went there, which tells two deletions apart, and what this computer takes its fields for.</summary>
    internal sealed record ItemLeft(string Digest, PwUuid Group, long Moved, string Types);

    /// <summary>Every item outside the Trash and keypaste's own records, for <see cref="EditedSince"/> to tell what an edit did to them.</summary>
    /// <param name="project">The project the edit is of, whose items it can change.</param>
    /// <param name="others">The items it changes besides, by UUID as hex.</param>
    internal ItemsFound FindItems(string project, IReadOnlySet<string> others)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<ItemFound> held = [];
        List<ItemPassed> passed = [];
        var live = LiveEntries().ToList();
        var shared = live.CountBy(entry => entry.Uuid).Where(held => held.Value > 1).Select(held => held.Key).ToHashSet();

        foreach (var entry in live)
        {
            if (!shared.Contains(entry.Uuid) && ((others.Count > 0 && others.Contains(entry.Uuid.ToHexString())) || ProjectsOf(entry).Contains(project, StringComparer.Ordinal)))
            {
                held.Add(new ItemFound(
                    entry.CloneDeep(),
                    entry.ParentGroup.Uuid,
                    entry.PreviousParentGroup,
                    FieldsOf(entry).ToDictionary(field => field.Name, field => Ledger?.KnownOf(entry.Uuid.ToHexString(), field.Name) ?? default, StringComparer.Ordinal)));
            }
            else
            {
                passed.Add(AsPassed(entry));
            }
        }

        return new ItemsFound(held, passed, Bin() is { } bin ? bin.GetEntries(true).Select(entry => entry.Uuid).ToHashSet() : []);
    }

    /// <summary>What an edit did to the items. Each edit of one dates it later (<see cref="MarkEdited"/>), so its times and its group tell.</summary>
    /// <param name="found">The items before the edit.</param>
    /// <param name="beyond">An item the edit changed that nothing can put back, so the edit can't be taken back; null when there is none.</param>
    internal IReadOnlyList<EditedItem> EditedSince(ItemsFound found, out EntryName? beyond)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var now = LiveFirst();
        List<PwEntry> entries = [.. LiveEntries()];
        var live = entries.ToLookup(entry => entry.Uuid);
        HashSet<PwUuid> passed = [.. found.Passed.Select(item => item.Id)];
        HashSet<PwUuid> known = [.. found.Held.Select(item => item.Copy.Uuid), .. passed];
        var changed = found.Held.Where(item => now.GetValueOrDefault(item.Copy.Uuid) is not { } entry || IsMoved(entry, item) || IsRewritten(entry, item)).ToList();
        var made = entries.Where(entry => !known.Contains(entry.Uuid)).ToList();

        // Before they are told as they are left, so what the save itself does to an item, which dates none, is no change since.
        SettleForTheFile([.. changed.Select(item => now.GetValueOrDefault(item.Copy.Uuid)).OfType<PwEntry>(), .. made]);
        using ContentDigests digests = new(_fieldStateKey);

        // Nearly always nothing else changed, which their order as walked tells at once.
        var untouched = found.Passed.SequenceEqual(entries.Where(entry => passed.Contains(entry.Uuid)).Select(AsPassed));
        beyond = (untouched ? [] : found.Passed.GroupBy(item => item.Id).Where(same => !InOrder(same).SequenceEqual(InOrder(live[same.Key].Select(AsPassed)))).Select(same => same.Key))
            .Concat(found.Held.Select(item => item.Copy.Uuid).Where(id => found.AlsoInTrash.Contains(id) && !live[id].Any()))
            .Select(id => live[id].FirstOrDefault() is { } entry ? NameOf((entry.ParentGroup, entry)) : new EntryName(string.Empty, string.Empty) { Uuid = id.ToHexString() })
            .FirstOrDefault();

        return
        [
            .. changed
                .Select(item => new EditedItem(
                    item.Copy.Uuid,
                    new EntryName(PathOf(_database.RootGroup.FindGroup(item.Group, true)) ?? string.Empty, ReadField(item.Copy, PwDefs.TitleField)) { Uuid = item.Copy.Uuid.ToHexString() },
                    item,
                    now.GetValueOrDefault(item.Copy.Uuid) is { } entry ? LeftAs(entry, digests) : null)),
            .. made.Select(entry => new EditedItem(entry.Uuid, NameOf((entry.ParentGroup, entry)), null, LeftAs(entry, digests))),
        ];
    }

    private static ItemPassed AsPassed(PwEntry entry) => new(entry.Uuid, entry.ParentGroup.Uuid, Second(entry.LastModificationTime));

    private static IEnumerable<ItemPassed> InOrder(IEnumerable<ItemPassed> items) => items.OrderBy(item => item.Group).ThenBy(item => item.Changed);

    /// <summary>Every item by its UUID, a live one before a copy the Trash keeps under it.</summary>
    private Dictionary<PwUuid, PwEntry> LiveFirst()
    {
        var entries = EntriesByUuid();

        foreach (var entry in LiveEntries().Reverse())
        {
            entries[entry.Uuid] = entry;
        }

        return entries;
    }

    /// <summary>The same edit, with what this computer takes each item's fields for now, once the person's own save confirmed them.</summary>
    /// <param name="edited">What the edit did.</param>
    internal IReadOnlyList<EditedItem> Retyped(IReadOnlyList<EditedItem> edited)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var now = LiveFirst();
        return [.. edited.Select(item => item.Left is { } left && now.TryGetValue(item.Id, out PwEntry? entry) ? item with { Left = left with { Types = TypesOf(entry) } } : item)];
    }

    /// <summary>The first item no longer as the edit left it, or whose group is gone, or null when all are.</summary>
    /// <param name="edited">What the edit did.</param>
    internal EditedItem? ChangedSince(IReadOnlyList<EditedItem> edited)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var now = LiveFirst();
        using ContentDigests digests = new(_fieldStateKey);

        return edited.FirstOrDefault(item =>
            (now.GetValueOrDefault(item.Id) is { } entry ? LeftAs(entry, digests) : null) != item.Left
            || (item.Found is { } found && LiveGroup(found.Group) is null));
    }

    /// <summary>Puts each item back as the edit found it, under its own UUID, a changed one as one more edit of it. The caller has asked <see cref="ChangedSince"/>.</summary>
    /// <param name="edited">What the edit did.</param>
    internal void TakeBack(IReadOnlyList<EditedItem> edited)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var now = LiveFirst();

        foreach (var item in edited)
        {
            if (item.Found is not { } found)
            {
                Unmake(now[item.Id]);
                continue;
            }

            var isGone = !now.TryGetValue(item.Id, out PwEntry? entry);
            entry ??= found.Copy.CloneDeep();

            if (isGone || IsMoved(entry, found))
            {
                Untombstone(item.Id);
                entry.ParentGroup?.Entries.Remove(entry);
                entry.PreviousParentGroup = found.CameFrom;
                MoveInto(LiveGroup(found.Group)!, entry);
                Rejoin(entry);
            }

            if (isGone || IsRewritten(entry, found))
            {
                Rewrite(entry, found);
                continue;
            }

            // A save protects a value whose key lost its mark, with no new time, so a marked key's shows again only as it was held.
            foreach (var field in found.Copy.Strings)
            {
                entry.Strings.Set(field.Key, field.Value);
            }
        }
    }

    private void Rewrite(PwEntry entry, ItemFound found)
    {
        var (accessed, used) = (entry.LastAccessTime, entry.UsageCount);

        if (IsRewritten(entry, found))
        {
            KeepRevision(entry);
            entry.AssignProperties(found.Copy, false, false, false);
            entry.LastAccessTime = accessed;
            entry.UsageCount = used;
        }

        MarkEdited(entry);

        foreach (var field in FieldsOf(entry))
        {
            Ledger?.PutBack(entry.Uuid.ToHexString(), field.Name, found.Known[field.Name], FieldTypes.OfCustom(field.Name, KindOf(entry), TypeOrShape(entry, field), field.IsProtected));
        }
    }

    // A value typed goes to the Trash, as a deleted one does; an item with nothing but its name goes for good.
    private void Unmake(PwEntry entry)
    {
        if (RecyclesItems && entry.Strings.Any(field => !PwDefs.IsStandardField(field.Key)))
        {
            Recycle(entry.ParentGroup, entry);
        }
        else
        {
            Forget(entry.ParentGroup, entry);
        }

        RecordPick(entry);
    }

    private static bool IsMoved(PwEntry entry, ItemFound found) => !entry.ParentGroup.Uuid.Equals(found.Group);

    private static bool IsRewritten(PwEntry entry, ItemFound found) => Second(entry.LastModificationTime) != Second(found.Copy.LastModificationTime);

    private ItemLeft LeftAs(PwEntry entry, ContentDigests digests) => new(Convert.ToHexString(digests.OfWhole(entry)), entry.ParentGroup.Uuid, Second(entry.LocationChanged), TypesOf(entry));

    private string TypesOf(PwEntry entry)
    {
        var (item, kind) = (entry.Uuid.ToHexString(), KindOf(entry));

        return string.Join(' ', FieldsOf(entry).Select(field =>
        {
            var type = FieldTypes.OfCustom(field.Name, kind, TypeOrShape(entry, field), field.IsProtected);
            return $"{field.Name}={(Ledger?.KnownOf(item, field.Name).Type is { } known ? FieldTypes.Stricter(type, known) : type)}";
        }));
    }
}
