extern alias KeePass;

using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>What every time this vault stamps is read from: the system's clock, unless a test gives its own.</summary>
    /// <remarks>
    /// KeePassLib dates what it creates, touches and moves from the system's clock, so each method here that calls one of those
    /// dates the object again from this clock, as one reading, straight after.
    /// </remarks>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Now on <see cref="Clock"/>, as KeePassLib keeps times.</summary>
    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    /// <summary>The record of <paramref name="id"/>'s deletion, which a merge and KeePassXC honour, dated <paramref name="at"/> or now.</summary>
    private PwDeletedObject Tombstone(PwUuid id, DateTime? at = null) => new(id, at ?? Now);

    /// <summary>Takes <paramref name="entry"/> out of <paramref name="group"/> for good, leaving the record of its deletion, dated <paramref name="at"/> or now, and never before its own last change, which a clock ahead dates later.</summary>
    private void Forget(PwGroup group, PwEntry entry, DateTime? at = null)
    {
        group.Entries.Remove(entry);
        _database.DeletedObjects.Add(Tombstone(entry.Uuid, entry.History.Append(entry).Select(version => version.LastModificationTime).Append(entry.LocationChanged).Append(at ?? Now).Max()));
    }

    /// <summary>Takes <paramref name="group"/> out of <paramref name="parent"/> for good, leaving the record of its deletion, dated as an entry's is.</summary>
    private void Forget(PwGroup parent, PwGroup group, DateTime? at = null)
    {
        parent.Groups.Remove(group);
        _database.DeletedObjects.Add(Tombstone(group.Uuid, new[] { group.LastModificationTime, group.LocationChanged, at ?? Now }.Max()));
    }

    /// <summary>Dates every time a new database starts with now, over the system's time KeePassLib gave them.</summary>
    private void DateCreation()
    {
        DateTime now = Now;
        _database.SettingsChanged = now;
        _database.NameChanged = now;
        _database.DescriptionChanged = now;
        _database.DefaultUserNameChanged = now;
        _database.MasterKeyChanged = now;
        _database.RecycleBinChanged = now;
        _database.EntryTemplatesGroupChanged = now;
        _database.RootGroup.CreationTime = now;
        _database.RootGroup.LastModificationTime = now;
        _database.RootGroup.LastAccessTime = now;
        _database.RootGroup.LocationChanged = now;
    }

    /// <summary>A new entry with a new UUID, created, changed, used and placed now.</summary>
    private PwEntry NewEntry()
    {
        PwEntry entry = new(true, true);
        DateTime now = Now;
        entry.CreationTime = now;
        entry.LastModificationTime = now;
        entry.LastAccessTime = now;
        entry.LocationChanged = now;
        return entry;
    }

    /// <summary>A new group with a new UUID, created, changed, used and placed now.</summary>
    private PwGroup NewGroup(string name, PwIcon icon)
    {
        PwGroup group = new(true, true, name, icon);
        DateTime now = Now;
        group.CreationTime = now;
        group.LastModificationTime = now;
        group.LastAccessTime = now;
        group.LocationChanged = now;
        return group;
    }

    /// <summary>Marks <paramref name="entry"/> and every group above it changed and used now, as KeePassLib's <c>Touch</c> does.</summary>
    private void Touch(PwEntry entry)
    {
        entry.Touch(true);
        DateTime now = Now;
        entry.LastModificationTime = now;
        entry.LastAccessTime = now;
        Dated(entry.ParentGroup, now, parents: true);
    }

    /// <summary>Marks <paramref name="group"/>, and with <paramref name="parents"/> every group above it, changed and used now, as KeePassLib's <c>Touch</c> does.</summary>
    private void Touch(PwGroup group, bool parents = true)
    {
        group.Touch(true, parents);
        Dated(group, Now, parents);
    }

    private static void Dated(PwGroup? group, DateTime now, bool parents)
    {
        for (; group is not null; group = parents ? group.ParentGroup : null)
        {
            group.LastModificationTime = now;
            group.LastAccessTime = now;
        }
    }

    /// <summary>Puts <paramref name="entry"/> in <paramref name="group"/>, dating its move now; the caller takes it out of where it was.</summary>
    private void MoveInto(PwGroup group, PwEntry entry)
    {
        group.AddEntry(entry, true, false);
        entry.LocationChanged = Now;
    }

    /// <summary>Puts <paramref name="child"/> in <paramref name="group"/>, dating its move now; the caller takes it out of where it was.</summary>
    private void MoveInto(PwGroup group, PwGroup child)
    {
        group.AddGroup(child, true, false);
        child.LocationChanged = Now;
    }
}
