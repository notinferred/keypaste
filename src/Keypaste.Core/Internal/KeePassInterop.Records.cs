extern alias KeePass;

using System.Globalization;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Each live entry directly in each group at this path by its groups' own names, by UUID and title, with one of its string fields, in traversal order.</summary>
    internal IReadOnlyList<ReservedRecord> ReadRecords(string groupPath, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return
        [
            .. InNamedGroups(groupPath).Select(found => new ReservedRecord(
                new Guid(found.Entry.Uuid.UuidBytes, bigEndian: true),
                ReadField(found.Entry, PwDefs.TitleField),
                found.Entry.Strings.Get(field)?.ReadString())),
        ];
    }

    /// <summary>
    /// Sets one unprotected string field of the entry with the UUID of this name's title, keeping it
    /// directly in the name's group under that title, and the same field of every other entry there
    /// with the title.
    /// </summary>
    /// <param name="name">Where the entry belongs, and its title.</param>
    /// <param name="idOf">The UUID of the entry for a title.</param>
    /// <param name="field">The field.</param>
    /// <param name="value">What it holds.</param>
    /// <returns>Whether anything changed: false when every entry with the title already holds the value where it belongs.</returns>
    /// <remarks>
    /// <para>
    /// Every copy of the vault that writes the title writes that one entry, so a merge, KeePass's or
    /// KeePassXC's, settles it by time and keeps the older version in its history. It is found wherever
    /// it is: from the recycle bin or another group it is moved back, stamped as moved so a merge
    /// carries the move too. Titled otherwise in the group it is that title's record, so before it is
    /// retitled a copy keeps the other title there, under that title's UUID where no object holds it.
    /// Created, it takes the UUID unless a group holds it, and any record of its deletion is dropped; where
    /// a group holds it, the entry made under a random one is found again by its title in the group, so a
    /// later write changes it rather than making another.
    /// </para>
    /// <para>
    /// Every other entry with the title, which a person or another program made, is given the value
    /// rather than a tombstone: KeePassXC's merge applies no deletion and would bring it back,
    /// while one holding the value settles by time like the first.
    /// </para>
    /// </remarks>
    internal bool WriteRecord(EntryName name, Func<string, Guid> idOf, string field, string value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        PwUuid id = ToPwUuid(idOf(name.Title));
        List<(PwGroup Group, PwEntry Entry)> inGroup = InNamedGroups(name.GroupPath);
        PwEntry? kept = _database.RootGroup.FindEntry(id, true)
            ?? (Holds(id) ? inGroup.Select(found => found.Entry).FirstOrDefault(IsTitled) : null);
        bool placed = kept is not null && inGroup.Exists(found => ReferenceEquals(found.Entry, kept));
        bool titled = kept is not null && IsTitled(kept);
        List<PwEntry> others = [.. inGroup.Select(found => found.Entry).Where(entry => !ReferenceEquals(entry, kept) && IsTitled(entry))];

        if (kept is not null && placed && titled && !Tombstoned(kept.Uuid) && others.Prepend(kept).All(HoldsValue))
        {
            return false;
        }

        if (kept is null)
        {
            kept = NewEntry();
            kept.Uuid = Holds(id) ? new PwUuid(true) : id;
            SetField(kept, PwDefs.TitleField, name.Title);
            SetField(kept, PwDefs.UserNameField, string.Empty);
            SetField(kept, PwDefs.PasswordField, string.Empty);
            SetField(kept, PwDefs.UrlField, string.Empty);
            SetField(kept, PwDefs.NotesField, string.Empty);
            kept.Strings.Set(field, new ProtectedString(false, value));
            EnsureGroup(name.GroupPath).AddEntry(kept, true);
        }
        else
        {
            if (placed && !titled)
            {
                PwUuid otherId = ToPwUuid(idOf(ReadField(kept, PwDefs.TitleField)));
                PwEntry copy = kept.CloneDeep();
                copy.SetUuid(Holds(otherId) ? new PwUuid(true) : otherId, true);
                Untombstone(copy.Uuid);
                MoveInto(kept.ParentGroup, copy);
            }

            if (!placed)
            {
                kept.ParentGroup.Entries.Remove(kept);
                kept.PreviousParentGroup = PwUuid.Zero;
                MoveInto(EnsureGroup(name.GroupPath), kept);
            }

            if (!titled || !HoldsValue(kept))
            {
                KeepRevision(kept);
                SetField(kept, PwDefs.TitleField, name.Title);
                kept.Strings.Set(field, new ProtectedString(false, value));
                MarkEdited(kept);
            }
        }

        Untombstone(kept.Uuid);

        foreach (PwEntry other in others.Where(entry => !HoldsValue(entry)))
        {
            KeepRevision(other);
            other.Strings.Set(field, new ProtectedString(false, value));
            MarkEdited(other);
        }

        return true;

        bool IsTitled(PwEntry entry) => string.Equals(ReadField(entry, PwDefs.TitleField), name.Title, StringComparison.Ordinal);

        bool HoldsValue(PwEntry entry) =>
            entry.Strings.Get(field) is { IsProtected: false } current
            && string.Equals(current.ReadString(), value, StringComparison.Ordinal);

        bool Tombstoned(PwUuid uuid) => _database.DeletedObjects.Any(tombstone => tombstone.Uuid.Equals(uuid));
    }

    /// <summary>The suffix of every note keypaste writes on its records, which says not to edit them.</summary>
    private const string _recordNoteEnd = " keypaste reads and writes it; do not edit, move or delete it.";

    /// <summary>The time a generated value's record is titled with.</summary>
    private const string _generatedTitleFormat = "yyyy-MM-dd HH:mm:ss'Z'";

    /// <summary>Each of keypaste's own groups whose records it marks: what its note says a record is, and how keypaste knows a record it wrote there.</summary>
    /// <remarks>
    /// By what keypaste writes, never by place alone, so an entry another app put in the group is left as it is: a key's title, an
    /// agent's UUID its title derives, an anchor's field, a token's or a share's data in its notes, a generated value's time as its
    /// title, an import's own custom data, a project's ID.
    /// </remarks>
    private static readonly (string Group, string What, Func<PwEntry, bool> IsRecord)[] _recordGroups =
    [
        (ReservedGroups.Keys, "A key keypaste keeps for this vault", entry =>
            new[] { ReservedGroups.AgentRulesKey, ReservedGroups.BrowserPairingsKey, ReservedGroups.AuditCheckpointsKey, ReservedGroups.SiteIconsKey }
                .Any(key => ReadField(entry, PwDefs.TitleField) is var title && (title == key || title.StartsWith(key + "-", StringComparison.Ordinal)))),
        (ReservedGroups.Tokens, "A scoped token's verifier, never the token", HoldsDataInNotes),
        (ReservedGroups.Shares, "A share link's revoke token, never its key", HoldsDataInNotes),
        (ReservedGroups.Agents, "An agent's access, as an earlier keypaste kept it", entry =>
            entry.Uuid.Equals(ToPwUuid(Agents.AcafIds.Agent(ReadField(entry, PwDefs.TitleField))))),
        (ReservedGroups.Audit, "Where one computer's keypaste audit log stood at this vault's last save", entry => entry.Strings.Get(ReservedGroups.AuditAnchorField) is not null),
        (ReservedGroups.Generated, "A password keypaste generated, kept so it is never lost", entry =>
            DateTime.TryParseExact(ReadField(entry, PwDefs.TitleField), _generatedTitleFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)),
        (ReservedGroups.Imports, "A .env file an earlier keypaste converted to references, deleted 7 days after", entry => entry.CustomData.Get(_importRecord) is not null),
        (ReservedGroups.Projects, "A project's IDs: the project's, its stages' and each variable's, with the item and field that hold it", entry =>
            entry.Strings.Get(Projects.ProjectRecords.IdField) is not null),
        (ReservedGroups.EnvItems, "What keypaste read of an old .env item, or a value of one that waits for your answer", entry => entry.Strings.Get(_envHome) is not null),
    ];

    /// <summary>
    /// Marks each record keypaste wrote in its own groups as keypaste's: a note saying what it is and not to edit it where its notes are
    /// empty, <c>BrowserHideEntry</c> on it, on its group and on <see cref="ReservedGroups.Root"/>, and KDBX 4.1's <c>QualityCheck</c> off on all but a project's and a <c>.env</c> item's,
    /// so no KeePass app offers one to a browser or reports its value as a weak password.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The marks change no modification time and add no history version: every save marks again, so a merge settles a record by the
    /// changes made to it, and a copy marked first never outdates another copy's later change to the record.
    /// </para>
    /// <para>
    /// Only the groups keypaste writes, by their exact names (<see cref="InNamedGroups"/>), so a person's <c>.KeyPaste</c> group is left
    /// as it is, and in them only what keypaste wrote. A record whose notes hold its data, as a token's and a share's do, keeps them, and
    /// its group's notes say what it is.
    /// </para>
    /// </remarks>
    private void MarkRecords()
    {
        foreach (PwGroup root in NamedLevels(ReservedGroups.Root)[0])
        {
            MarkRecordGroup(root, "keypaste's records for this vault. keypaste reads and writes them; do not edit, move or delete them.");
        }

        foreach (var (groupPath, what, isRecord) in _recordGroups)
        {
            string note = what + "." + _recordNoteEnd;

            foreach (PwGroup group in NamedLevels(groupPath)[^1])
            {
                MarkRecordGroup(group, note);

                foreach (PwEntry entry in group.Entries.Where(isRecord))
                {
                    entry.CustomData.Set(_browserHideEntry, "true");

                    // These records have no password for a report to read, and this alone would make every vault with a project KDBX 4.1.
                    if (groupPath is not (ReservedGroups.Projects or ReservedGroups.EnvItems))
                    {
                        entry.QualityCheck = false;
                    }

                    if (entry.Strings.Get(PwDefs.NotesField) is null or { IsEmpty: true })
                    {
                        SetField(entry, PwDefs.NotesField, note);
                    }
                }
            }
        }
    }

    /// <summary>Whether a record's notes hold keypaste's JSON for it, as a token's and a share's do.</summary>
    private static bool HoldsDataInNotes(PwEntry entry) => ReadField(entry, PwDefs.NotesField).StartsWith('{', StringComparison.Ordinal);

    /// <summary>Whether a record differs from a copy at most in the marks <see cref="MarkRecords"/> writes, which no save counts as a change.</summary>
    private static bool OnlyMarksDiffer(PwEntry one, PwEntry other) =>
        one.LastModificationTime.Ticks / TimeSpan.TicksPerSecond == other.LastModificationTime.Ticks / TimeSpan.TicksPerSecond
        && Unmarked(one).EqualsEntry(
            Unmarked(other),
            PwCompareOptions.IgnoreParentGroup | PwCompareOptions.IgnoreTimes | PwCompareOptions.IgnoreHistory | PwCompareOptions.NullEmptyEquivStd,
            MemProtCmpMode.Full);

    private static PwEntry Unmarked(PwEntry entry)
    {
        PwEntry copy = entry.CloneDeep();
        copy.QualityCheck = true;
        copy.CustomData.Remove(_browserHideEntry);
        copy.CustomData.Remove(_keePassXcStamp);

        if (ReadField(copy, PwDefs.NotesField).EndsWith(_recordNoteEnd, StringComparison.Ordinal))
        {
            copy.Strings.Remove(PwDefs.NotesField);
        }

        return copy;
    }

    /// <summary>Hides a group of records from browsers and notes what it holds where its notes are empty, with no new modification time.</summary>
    private static void MarkRecordGroup(PwGroup group, string note)
    {
        group.CustomData.Set(_browserHideEntry, "true");

        if (group.Notes.Length == 0)
        {
            group.Notes = note;
        }
    }

    private static PwUuid ToPwUuid(Guid id) => new(id.ToByteArray(bigEndian: true));

    /// <summary>Whether any group or entry of the vault, the root and the recycle bin's included, has this UUID.</summary>
    private bool Holds(PwUuid id) =>
        _database.RootGroup.Uuid.Equals(id) || _database.RootGroup.FindGroup(id, true) is not null || _database.RootGroup.FindEntry(id, true) is not null;

    /// <summary>Drops every record that the object with this UUID was deleted, as KeePass's own merge drops one an object has outlived.</summary>
    private void Untombstone(PwUuid id)
    {
        foreach (PwDeletedObject tombstone in _database.DeletedObjects.Where(deleted => deleted.Uuid.Equals(id)).ToList())
        {
            _database.DeletedObjects.Remove(tombstone);
        }
    }
}
