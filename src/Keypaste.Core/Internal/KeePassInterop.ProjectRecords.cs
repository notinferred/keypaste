extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Each project record in <see cref="ReservedGroups.Projects"/>, by its groups' own names: every entry holding a project ID, with its <c>keypaste.</c> fields.</summary>
    internal IReadOnlyList<StoredProjectRecord> ReadProjectRecords()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return
        [
            .. InNamedGroups(ReservedGroups.Projects)
                .Where(found => found.Entry.Strings.Get(ProjectRecords.IdField) is not null)
                .Select(found => new StoredProjectRecord(
                    new Guid(found.Entry.Uuid.UuidBytes, bigEndian: true),
                    found.Entry.CreationTime,
                    RecordFields(found.Entry))
                {
                    Modified = found.Entry.LastModificationTime,
                    History = [.. found.Entry.History.Select(RecordFields)],
                }),
        ];
    }

    /// <summary>A record entry's or history version's <c>keypaste.</c> fields, the seal key keypaste 1.0 kept there left out, which nothing reads.</summary>
    private static IReadOnlyDictionary<string, string> RecordFields(PwEntry entry) =>
        entry.Strings
            .Where(field => field.Key.StartsWith(ProjectRecords.FieldPrefix, StringComparison.Ordinal)
                && !string.Equals(field.Key, ProjectRecords.SealKeyField, StringComparison.Ordinal))
            .ToDictionary(field => field.Key, field => field.Value.ReadString(), StringComparer.Ordinal);

    /// <summary>
    /// Writes a project record's fields, each unprotected, and its title: into the record with this UUID in
    /// <see cref="ReservedGroups.Projects"/>, or a new entry under a random UUID when there is none, so two copies that each
    /// create a project's record keep both through any merge.
    /// </summary>
    /// <param name="entry">The record's UUID, or null for a new record.</param>
    /// <param name="title">The title another KeePass app lists it under: the project's name.</param>
    /// <param name="fields">Its <c>keypaste.</c> fields; a field it holds and this does not name is kept.</param>
    /// <returns>Whether anything changed; an edit is one history revision.</returns>
    internal bool WriteProjectRecord(Guid? entry, string title, IReadOnlyDictionary<string, string> fields)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        PwEntry? kept = entry is { } id
            ? InNamedGroups(ReservedGroups.Projects).Select(found => found.Entry).FirstOrDefault(candidate => candidate.Uuid.Equals(ToPwUuid(id)))
            : null;

        if (kept is null)
        {
            kept = NewEntry();
            SetField(kept, PwDefs.TitleField, title);
            SetField(kept, PwDefs.UserNameField, string.Empty);
            SetField(kept, PwDefs.PasswordField, string.Empty);
            SetField(kept, PwDefs.UrlField, string.Empty);
            SetField(kept, PwDefs.NotesField, string.Empty);

            foreach (var (key, value) in fields)
            {
                kept.Strings.Set(key, new ProtectedString(false, value));
            }

            EnsureGroup(ReservedGroups.Projects).AddEntry(kept, true);
            return true;
        }

        bool same = string.Equals(ReadField(kept, PwDefs.TitleField), title, StringComparison.Ordinal)
            && fields.All(field => kept.Strings.Get(field.Key) is { IsProtected: false } held && string.Equals(held.ReadString(), field.Value, StringComparison.Ordinal));

        if (same)
        {
            return false;
        }

        KeepRevision(kept);
        SetField(kept, PwDefs.TitleField, title);

        foreach (var (key, value) in fields)
        {
            kept.Strings.Set(key, new ProtectedString(false, value));
        }

        MarkEdited(kept);
        return true;
    }
}
