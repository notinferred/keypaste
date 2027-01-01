extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    private static readonly string[] _whatMarksReadFrom =
    [
        ProjectRecordText.IdField, ProjectRecordText.NameField, ProjectRecordText.NotSecretField, ProjectRecordText.StagesField, ProjectRecordText.SameField, ProjectRecordText.EarlierField,
    ];

    // The records' own strings, never changed in place, tell whether what was read of them still holds.
    private List<ProtectedString?> _marksReadFrom = [];
    private IReadOnlyList<ProjectRecord> _markedIn = [];
    private readonly Dictionary<string, IReadOnlySet<string>> _notSecret = new(StringComparer.Ordinal);

    /// <summary>How many times a project's marked keys were looked up, each time over every project's record. A test seam.</summary>
    internal int MarkLookups { get; private set; }

    /// <summary>The keys of a project the person marked "not secret". It reads every project's record to tell whether what it read before still holds, so a read of many items looks each project up once (<see cref="ProjectValuesOf"/>).</summary>
    private IReadOnlySet<string> NotSecretIn(string project)
    {
        MarkLookups++;
        List<ProtectedString?> read = [.. InNamedGroups(ReservedGroups.Projects).SelectMany(found => _whatMarksReadFrom.Select(found.Entry.Strings.Get))];

        if (read.Count != _marksReadFrom.Count || read.Zip(_marksReadFrom).Any(pair => !ReferenceEquals(pair.First, pair.Second)))
        {
            _marksReadFrom = read;
            _markedIn = ProjectRecordText.Parse(ReadProjectRecords());
            _notSecret.Clear();
        }

        return _notSecret.TryGetValue(project, out var keys) ? keys : _notSecret[project] = ProjectRecords.NotSecret(_markedIn, project);
    }

    /// <summary>
    /// The fields of an item that are values of a project, each with whether its key's mark reaches it: marked in every project the item is in,
    /// and on an item of that project's own, never a login another app or the person put in it.
    /// </summary>
    /// <param name="entry">The item.</param>
    /// <param name="marks">The marked keys looked up so far in one read of many items, by project, so each project's are looked up once.</param>
    private Dictionary<string, bool> ProjectValuesOf(PwEntry entry, Dictionary<string, IReadOnlySet<string>>? marks = null)
    {
        var projects = ProjectsOf(entry);
        Dictionary<string, bool> values = new(StringComparer.Ordinal);

        if (projects.Count == 0)
        {
            return values;
        }

        var groups = NamesOf(entry.ParentGroup);
        List<IReadOnlySet<string>?> marked = [.. projects.Select(project => EnvConvention.IsHomeGroup(groups, project) ? Marked(project) : null)];

        foreach (var (name, _) in VariableFieldsOf(entry, entry.Strings.ReadSafe(PwDefs.TitleField)))
        {
            values[name] = marked.TrueForAll(keys => keys?.Contains(name) == true);
        }

        return values;

        IReadOnlySet<string> Marked(string project) =>
            marks is null ? NotSecretIn(project) : MarkedIn(project, marks);
    }

    private IReadOnlySet<string> MarkedIn(string project, Dictionary<string, IReadOnlySet<string>> marks) =>
        marks.TryGetValue(project, out var keys) ? keys : marks[project] = NotSecretIn(project);

    /// <summary>Whether a mark shows a field of an item, once the file protects it no longer.</summary>
    internal bool IsNotSecret(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && ProjectValuesOf(found.Entry).GetValueOrDefault(field);
    }

    /// <summary>Each value a mark shows under one field's name in the projects its item is in, the field's own among them, with the item's UUID as hex.</summary>
    internal IReadOnlyList<(string Item, FieldType Type)> ShownAlongside(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return [];
        }

        var projects = ProjectsOf(found.Entry);
        Dictionary<string, IReadOnlySet<string>> marks = new(StringComparer.Ordinal);

        return
        [
            .. from entry in _database.RootGroup.GetEntries(true)
               where entry.Strings.Exists(field) && !IsInBin(entry.ParentGroup) && ProjectsOf(entry).Intersect(projects, StringComparer.Ordinal).Any()
               let values = ProjectValuesOf(entry, marks)
               where values.GetValueOrDefault(field)
               from shown in ShownFieldsOf(entry, entry, values)
               where string.Equals(shown.Name, field, StringComparison.Ordinal) && !shown.IsProtected
               select (entry.Uuid.ToHexString(), shown.Type ?? FieldType.Text),
        ];
    }

    /// <summary>
    /// Carries each renamed key's mark to its new name in the projects where the item was the last to hold the old one and no other holds the
    /// new one, so the rename reached the whole project. Otherwise the value is hidden under its new name.
    /// </summary>
    internal void FollowMarks(EntryName name, IReadOnlyList<(string From, string To)> renames)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return;
        }

        foreach (var project in ProjectsOf(found.Entry))
        {
            foreach (var (from, to) in renames)
            {
                List<PwEntry> holders = [.. _database.RootGroup.GetEntries(true).Where(entry => !IsInBin(entry.ParentGroup) && ProjectsOf(entry).Contains(project, StringComparer.Ordinal))];

                if (!holders.Exists(entry => entry.Strings.Exists(from) || (entry.Strings.Exists(to) && !ReferenceEquals(entry, found.Entry))))
                {
                    ProjectRecords.MoveMark(ReadProjectRecords(), project, from, to, WriteProjectRecord);
                }
            }
        }
    }

    /// <summary>The projects an item's own tags put it in, each once. Asked of every item several times in a save, so a tag that is no project's is passed over unread.</summary>
    private static List<string> ProjectsOf(PwEntry entry)
    {
        List<string> projects = [];

        lock (_tagsGate)
        {
            foreach (string tag in entry.Tags)
            {
                if (tag.StartsWith(ProjectTag.Prefix, StringComparison.Ordinal)
                    && ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member, Project: { } project }
                    && !projects.Contains(project, StringComparer.Ordinal))
                {
                    projects.Add(project);
                }
            }
        }

        return projects;
    }

    /// <summary>
    /// An item's or a revision's custom fields as they show: a project's value is one the file protects, whatever its flag or type says, unless
    /// its key is marked "not secret", the file doesn't protect it, and it is no kind of value a mark never shows.
    /// </summary>
    /// <param name="entry">The item or one of its revisions.</param>
    /// <param name="item">The item, whose place and tags decide for each of its revisions.</param>
    private List<EntryField> ShownFieldsOf(PwEntry entry, PwEntry item) => ShownFieldsOf(entry, item, ProjectValuesOf(item));

    private static List<EntryField> ShownFieldsOf(PwEntry entry, PwEntry item, Dictionary<string, bool> values)
    {
        List<EntryField> fields = FieldsOf(entry);

        if (!ReferenceEquals(entry, item))
        {
            // A field only an earlier version holds was a value of the project all the same.
            foreach (var name in ProjectsOf(item).Count == 0 ? [] : VariableFieldsOf(entry, entry.Strings.ReadSafe(PwDefs.TitleField)).Select(field => field.Key))
            {
                values.TryAdd(name, false);
            }
        }

        return values.Count == 0 ? fields : fields.ConvertAll(field => !values.TryGetValue(field.Name, out var notSecret) ? field : AsShown(field, notSecret && !field.IsProtected && !field.IsMarkedHidden) with { FillsThoughHidden = KnownPlainFields.IsPlainOnSomeKind(field.Name) });

        EntryField AsShown(EntryField field, bool shows)
        {
            if (!shows)
            {
                // The item's page shows a note whatever the file protects.
                return field with { IsProtected = true, Type = field.Type == FieldType.Note ? FieldType.Secret : field.Type, IsMarkedHidden = false };
            }

            // Read each time, as another program may since have put a key of another kind there.
            var kind = NotSecretKeys.TypeOf(field.Name, Uncached(entry.Strings.Get(field.Name)!));
            var type = !NotSecretKeys.IsNeverShown(kind) && field.Type is { } stored && (NotSecretKeys.IsNeverShown(stored) || !NotSecretKeys.Protects(true, stored)) ? stored : kind;
            return field with { Type = type, IsTypeGuessed = false, IsProtected = NotSecretKeys.IsNeverShown(type) };
        }
    }

    /// <summary>
    /// Protects every value of a project that no mark shows, however it was written, as the vault is saved. The value stays as it is, so the
    /// item keeps its modification time and gains no revision.
    /// </summary>
    private void ProtectProjectValues(IReadOnlyList<PwEntry> entries)
    {
        Dictionary<string, IReadOnlySet<string>> marks = new(StringComparer.Ordinal);
        Dictionary<string, IReadOnlyList<string>> everMarked = new(StringComparer.Ordinal);

        foreach (PwEntry entry in entries)
        {
            foreach (var (name, notSecret) in ProjectValuesOf(entry, marks))
            {
                if (entry.Strings.Get(name) is { IsProtected: false } value && (!notSecret || NotSecretKeys.IsNeverShown(NotSecretKeys.TypeOf(name, Uncached(value)))))
                {
                    entry.Strings.Set(name, value.WithProtection(true));
                }
            }

            ProtectEarlierValues(entry, EverMarkedIn);
        }

        IReadOnlyList<string> EverMarkedIn(string project)
        {
            if (!everMarked.TryGetValue(project, out var keys))
            {
                // Its look-up, made here or for an item before, has the records read as they are now.
                _ = MarkedIn(project, marks);
                everMarked[project] = keys = [.. ProjectRecords.EverMarked(_markedIn, project)];
            }

            return keys;
        }
    }

    /// <summary>
    /// Protects a project's values in an item's earlier versions. A key marked now or once keeps them as they were written, since another copy
    /// of the vault holds the same versions, and a merge knows them by their content.
    /// </summary>
    private static void ProtectEarlierValues(PwEntry entry, Func<string, IReadOnlyList<string>> everMarkedIn)
    {
        var projects = entry.History.UCount == 0 ? [] : ProjectsOf(entry);

        if (projects.Count == 0)
        {
            return;
        }

        var kept = projects.SelectMany(everMarkedIn).ToHashSet(StringComparer.Ordinal);

        foreach (var version in entry.History)
        {
            foreach (var (name, value) in VariableFieldsOf(version, version.Strings.ReadSafe(PwDefs.TitleField)).Where(field => !field.Value.IsProtected && !kept.Contains(field.Key)).ToList())
            {
                version.Strings.Set(name, value.WithProtection(true));
            }
        }
    }
}
