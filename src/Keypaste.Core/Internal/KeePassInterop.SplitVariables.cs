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
    /// <returns>What it did.</returns>
    internal HomeItemSplit SplitHomeItems()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var earlier = (FormatVersion ?? 0) < VaultFormat.Current;
        SplitTally tally = new(EntriesByUuid(), Deletions(_database));
        List<PwEntry> splitBefore = HomeItemsSplitBefore(tally);
        var retired = 0;

        foreach (var (group, home, project) in FindHomeItems())
        {
            List<EntryField> variables = Splittable(home, earlier);
            List<string> stages = StagesOf(home, project);
            HashSet<string> elsewhere = new(StringComparer.Ordinal);

            foreach (EntryField variable in variables)
            {
                if (Settle(tally, home, variable.Name, project, group, returned: true) is { } own && !own.Uuid.Equals(SplitId(home, variable.Name)))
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
                SetField(home, PwDefs.TitleField, FreeTitle(group, HomeItems.Retired(home.Strings.ReadSafe(PwDefs.TitleField))));

                foreach (string tag in stages)
                {
                    _ = RemoveTagFrom(home, tag);
                }

                MarkConverted(home);
                continue;
            }

            group.Entries.Remove(home);
            home.PreviousParentGroup = group.Uuid;
            MoveInto(EnsureBin(), home);
        }

        foreach (PwEntry home in splitBefore)
        {
            foreach (EntryField variable in WithoutPlaceholders(home, FieldsOf(home).FindAll(field => HomeItems.IsVariable(field.Name))))
            {
                Settle(tally, home, variable.Name, ProjectOf(TagsWhenStaged(home)), group: null, returned: false);
            }
        }

        return new HomeItemSplit(tally.Moved, tally.Settled, retired, tally.InTrash);
    }

    /// <summary>What a split has found and done so far.</summary>
    /// <param name="Entries">Every entry in the vault, the Trash's included, by UUID.</param>
    /// <param name="Deletions">When each object deleted for good was deleted.</param>
    private sealed record SplitTally(Dictionary<PwUuid, PwEntry> Entries, Dictionary<PwUuid, DateTime> Deletions)
    {
        internal List<SplitVariable> Moved { get; } = [];

        internal List<SplitVariable> Settled { get; } = [];

        internal List<EntryName> InTrash { get; } = [];

        internal bool Knows(PwUuid id) => Entries.ContainsKey(id) || Deletions.ContainsKey(id);
    }

    /// <summary>One value a variable had on its home item, as its own item holds it, and when it became the value.</summary>
    private sealed record VariableVersion(ProtectedString Value, FieldType Type, bool Guessed, HiddenNotes Hidden, List<string> Tags, DateTime Since);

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
    private List<PwEntry> HomeItemsSplitBefore(SplitTally tally) =>
    [
        .. _database.RootGroup.GetEntries(true)
            .Where(entry => (IsInBin(entry.ParentGroup) || HomeItems.IsRetiredTitle(entry.Strings.ReadSafe(PwDefs.TitleField)))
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
    /// <returns>The variable's own item, or null when there is none and none is made, since the person deleted it after this value was set.</returns>
    private PwEntry? Settle(SplitTally tally, PwEntry home, string name, string? project, PwGroup? group, bool returned)
    {
        PwUuid id = SplitId(home, name);
        List<VariableVersion> versions = VersionsOf(home, name, ShowsKnownValues && (FormatVersion ?? 0) < VaultFormat.Current, ShowsKnownValues);
        VariableVersion latest = versions[^1];
        PwGroup? folder = group ?? (project is null ? null : FolderOf(project));
        PwEntry? split = tally.Entries.GetValueOrDefault(id);
        PwEntry? own = split is not null && !IsInBin(split.ParentGroup)
            ? split
            : (folder is null || project is null ? null : OwnItemOf(folder, home, name, [.. StagesOf(home, project)])) ?? split;
        EntryName homeName = new(project is null ? string.Empty : EnvConvention.GroupPath(project), home.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = home.Uuid.ToHexString() };

        if (own is not null)
        {
            var field = FieldHolding(own, name);
            var took = TakeIfLater(own, name, field, latest, keepsOther: returned);
            EntryName ownName = new(PathOf(own.ParentGroup) ?? string.Empty, own.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = own.Uuid.ToHexString() };

            if (!IsInBin(own.ParentGroup))
            {
                (returned || took ? tally.Moved : tally.Settled).Add(new SplitVariable(homeName, name, ownName) { OwnField = field });
            }
            else if (took)
            {
                tally.InTrash.Add(ownName);
            }

            return own;
        }

        var deleted = tally.Deletions.TryGetValue(id, out DateTime at);

        if (project is null
            || (deleted && Second(latest.Since) <= Second(at))
            || (!deleted && !returned && !WasHomeItem(home)))
        {
            return null;
        }

        PwEntry made = MakeOwnItem(folder ?? EnsureGroup(EnvConvention.GroupPath(project)), home, id, name, versions);
        Untombstone(id);
        tally.Entries[id] = made;
        tally.Moved.Add(new SplitVariable(homeName, name, new EntryName(EnvConvention.GroupPath(project), made.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = id.ToHexString() }));
        return made;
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
    private static List<VariableVersion> VersionsOf(PwEntry home, string name, bool protectedByDefault, bool showsKnownValues)
    {
        List<VariableVersion> versions = [];

        foreach (var (version, value, since) in Dated(home, version => version.Strings.Get(name)))
        {
            if (value is null)
            {
                continue;
            }

            EntryField variable = FieldsOf(version).Single(field => string.Equals(field.Name, name, StringComparison.Ordinal));
            (FieldType type, bool guessed) = variable.Type is { } kept
                ? (kept, variable.IsTypeGuessed)
                : (FieldTypeGuesser.Guess(name, value.ReadString(), value.IsProtected && !protectedByDefault, showsKnownValues), true);
            var keptProtected = value.IsProtected && (variable.Type is not null || !protectedByDefault);

            // A value protected since it was typed as one shown in the clear, as KeePassXC can, stays protected, as a guessed Secret.
            if (keptProtected && FieldTypes.Of(type).Group == FieldMenuGroup.CanBeShown)
            {
                (type, guessed) = (FieldType.Secret, true);
            }

            var protect = keptProtected || type == FieldType.Note || FieldTypes.Of(type).StartsHidden;
            VariableVersion own = new(
                value.WithProtection(protect),
                type,
                guessed,
                new HiddenNotes(variable.IsMarkedHidden ? [name] : [], HiddenNotesOf(version).Unread),
                TagsOf(version),
                since);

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
    private static IEnumerable<(PwEntry Version, ProtectedString? Value, DateTime Since)> Dated(PwEntry entry, Func<PwEntry, ProtectedString?> read)
    {
        ProtectedString? before = null;
        DateTime since = default;
        DateTime? latest = null;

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
            }

            before = value;
            latest = new[] { latest ?? since, since, version.LastModificationTime }.Max();
            yield return (version, value, since);
        }
    }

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

        KeepRevision(home);
        variables.ForEach(variable => home.Strings.Remove(variable.Name));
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
