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
    /// keeps its protection and a hidden note stays hidden. Then sets the home item aside (<see cref="SetAside"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// It happens once for each home item, and from then on a variable's own item is the truth: what the home item holds later is only ever
    /// listed for the person (<see cref="ReadAgain"/>). A record of what was read and taken says it happened (<see cref="EnvReading"/>).
    /// </para>
    /// <para>
    /// Copies of a vault are upgraded apart and merged later, so everything here follows from the home item alone, never from this computer or
    /// its clock: the item's UUID (<see cref="SplitVariable.IdOf"/>), its times, and its history, which holds the variable's earlier values.
    /// </para>
    /// </remarks>
    /// <param name="into">The vault this copy is to be merged into, whose home items are left to it, or null.</param>
    /// <returns>What it did.</returns>
    internal HomeItemSplit SplitHomeItems(KeePassInterop? into = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var earlier = (FormatVersion ?? 0) < VaultFormat.Current;
        HomeItemWork work = new(EntriesByUuid(), ReadEnvReadings(), ReadEnvFindings());

        foreach (var (group, home, project) in FindHomeItems())
        {
            // The vault a copy is merged into reads the copy's home items itself; only what an earlier format counted on other items ends with this copy's.
            if (!work.Readings.ContainsKey(IdOf(home))
                && (into is null || (!HomeItems.IsHomeTitle(home.Strings.ReadSafe(PwDefs.TitleField)) && into._database.RootGroup.FindEntry(home.Uuid, true) is null)))
            {
                Split(work, group, home, project, Splittable(home, earlier), earlier);
            }
        }

        if (into is null)
        {
            RecordEmptiedHomeItems(work);
            SettleWhatWasSeenTogether(work);

            foreach (PwEntry home in work.Entries.Values.Where(entry => work.Readings.ContainsKey(IdOf(entry))).OrderBy(entry => entry.Uuid.ToHexString(), StringComparer.Ordinal).ToList())
            {
                ReadAgain(work, home);
                SetAsideAgain(work, home);
                FollowOwnItems(work, home);
            }

            // From here on only records are deleted, never a variable's item.
            Dictionary<PwUuid, DateTime> deletions = Deletions(_database);

            foreach (var (home, reading) in work.Readings.OrderBy(held => held.Key).ToList())
            {
                OfferValuesTakenApart(work, home, reading, deletions);
                ListLaterChanges(work, home, reading, deletions);
            }

            CloseSettledFindings(work);
        }

        return new HomeItemSplit(work.Moved, work.Settled, work.Retired, work.Recorded);
    }

    /// <summary>What one pass over the home items has found and done so far.</summary>
    /// <param name="Entries">Every entry in the vault, the Trash's included, by UUID.</param>
    /// <param name="Readings">What was read, taken and answered of each home item, by its UUID.</param>
    /// <param name="Findings">Each value of a home item that waits for the person.</param>
    private sealed record HomeItemWork(Dictionary<PwUuid, PwEntry> Entries, Dictionary<Guid, EnvReading> Readings, List<EnvFinding> Findings)
    {
        private readonly HashSet<(Guid Home, string Field)> _moved = [];
        private readonly Dictionary<PwGroup, FolderItems> _folders = [];
        private readonly Dictionary<PwEntry, HomeVersion> _versions = [];

        internal List<SplitVariable> Moved { get; } = [];

        internal List<SplitVariable> Settled { get; } = [];

        /// <summary>The home items read for the first time in this pass.</summary>
        internal List<Guid> First { get; } = [];

        internal int Retired { get; set; }

        internal int Recorded { get; set; }

        internal void Move(Guid home, SplitVariable moved)
        {
            Moved.Add(moved);
            _moved.Add((home, moved.Field));
        }

        internal bool HasMoved(Guid home, string field) => _moved.Contains((home, field));

        /// <summary>A folder's items, read once: whatever this pass adds, renames or takes out there it says here too.</summary>
        internal FolderItems In(PwGroup folder)
        {
            if (!_folders.TryGetValue(folder, out FolderItems? items))
            {
                _folders[folder] = items = new FolderItems(folder);
            }

            return items;
        }

        /// <summary>A version of a home item, read once until the item changes (<see cref="Forget"/>).</summary>
        internal HomeVersion Read(PwEntry version)
        {
            if (!_versions.TryGetValue(version, out HomeVersion? read))
            {
                _versions[version] = read = new HomeVersion(
                    version.Strings.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal),
                    FieldsOf(version).ToDictionary(field => field.Name, StringComparer.Ordinal),
                    HiddenNotesOf(version).Unread);
            }

            return read;
        }

        internal void Forget(PwEntry home)
        {
            foreach (PwEntry version in home.History.Append(home))
            {
                _versions.Remove(version);
            }
        }
    }

    /// <summary>What one version of a home item says of its fields, each by exactly its name: where the culture passes over a character nobody sees, KeePassLib would find another name's.</summary>
    /// <param name="Values">Its fields' values.</param>
    /// <param name="Fields">Its custom fields by name.</param>
    /// <param name="UnreadHidden">Its mark of hidden notes when this version can't read it (<see cref="HiddenNotes.Unread"/>).</param>
    private sealed record HomeVersion(Dictionary<string, ProtectedString> Values, Dictionary<string, EntryField> Fields, string? UnreadHidden)
    {
        internal ProtectedString? ValueOf(string name) => Values.GetValueOrDefault(name);
    }

    /// <summary>A folder's items by title and by the fields they hold, in the folder's order.</summary>
    private sealed class FolderItems
    {
        private readonly Dictionary<string, int> _titles = new(StringComparer.Ordinal);

        // KeePassLib's own comparison of field names, by the culture, so a field is found here exactly where an item says it holds it.
        private readonly SortedDictionary<string, List<PwEntry>> _holding = [];

        internal FolderItems(PwGroup folder)
        {
            foreach (PwEntry entry in folder.Entries)
            {
                Add(entry);
            }
        }

        internal bool HasTitle(string title) => _titles.GetValueOrDefault(title) > 0;

        /// <summary>The items that hold a field, and any that lost it in this pass.</summary>
        internal List<PwEntry> Holding(string field) => _holding.TryGetValue(field, out List<PwEntry>? holding) ? holding : [];

        /// <summary>Adds an item last, as the folder does, once it has its title and fields.</summary>
        internal void Add(PwEntry entry)
        {
            Count(entry.Strings.ReadSafe(PwDefs.TitleField), 1);

            foreach (string field in entry.Strings.Select(field => field.Key))
            {
                if (!_holding.TryGetValue(field, out List<PwEntry>? holding))
                {
                    _holding[field] = holding = [];
                }

                holding.Add(entry);
            }
        }

        internal void Remove(PwEntry entry)
        {
            Count(entry.Strings.ReadSafe(PwDefs.TitleField), -1);

            foreach (string field in entry.Strings.Select(field => field.Key))
            {
                Holding(field).Remove(entry);
            }
        }

        internal void Rename(string from, string to)
        {
            Count(from, -1);
            Count(to, 1);
        }

        private void Count(string title, int by) => _titles[title] = _titles.GetValueOrDefault(title) + by;
    }

    /// <summary>
    /// Moves a home item's variables to items of their own. One another item of the stage holds already with the same value stays there. With
    /// another value both stay at the upgrade, as the variable was on two items before it, and the person picks one; a home item that arrives in a
    /// vault upgraded before changes no variable, so its value is listed (<see cref="ReadAgain"/>).
    /// </summary>
    private void Split(HomeItemWork work, PwGroup group, PwEntry home, string project, List<EntryField> variables, bool isUpgrade)
    {
        HashSet<string> stages = [.. StagesOf(home, project)];
        List<PwEntry> OwnersOf(string name) => [.. OwnItemsOf(work.In(group), home.Uuid, name, stages)];
        bool IsOwn(PwEntry held, string name) => SameValue(held.Strings.Get(name), home.Strings.Get(name));
        HashSet<string> listed = isUpgrade ? [] : [.. variables.Select(variable => variable.Name).Where(name => OwnersOf(name) is { Count: > 0 } owners && !owners.Exists(held => IsOwn(held, name)))];
        EnvRecordLines read = new();
        read.Read(work, home, listed);

        foreach (string name in variables.Select(variable => variable.Name).Where(name => !listed.Contains(name)).ToList())
        {
            PwUuid id = SplitId(IdOf(home), name);
            PwEntry? own = OwnersOf(name).Find(held => IsOwn(held, name));

            if (own is null)
            {
                own = MakeOwnItem(work, group, work.Entries.ContainsKey(id) ? new PwUuid(true) : id, name, VersionsOf(work, home, name), home.CreationTime, home.LocationChanged);
                work.Entries[own.Uuid] = own;
            }

            read.Took(name, home.Strings.Get(name), IdOf(home));
            read.Moved(home, name, home.Strings.Get(name));
            work.Move(IdOf(home), SplitOf(home, name, own, name, project));
        }

        // A variable the person had taken out before is one this vault does without, which a copy that took a value for it is compared with.
        foreach (string name in WasHomeItem(home) ? VariablesEverIn(home).Where(name => work.Read(home).ValueOf(name) is null) : [])
        {
            read.Took(name, null, IdOf(home));
        }

        SetAside(work, home, project, variables);
        read.Read(work, home, listed);
        read.Place(home);
        WriteEnvReading(work, IdOf(home), read);
        work.First.Add(IdOf(home));
        work.Forget(home);
    }

    /// <summary>
    /// Takes a home item whose variables have items of their own out of use: whole to the Trash when it holds nothing else, or, with the Trash
    /// off, in place, out of its stages. One holding more keeps that without the variables, in a revision. Either that stays gets a title that is no home item's.
    /// </summary>
    private void SetAside(HomeItemWork work, PwEntry home, string project, List<EntryField> variables)
    {
        var holdsMore = HoldsMore(home, variables);

        if (holdsMore || !RecyclesItems)
        {
            KeepRevision(home);

            if (holdsMore)
            {
                variables.ForEach(variable => home.Strings.Remove(variable.Name));
            }
            else
            {
                foreach (string tag in StagesOf(home, project))
                {
                    _ = RemoveTagFrom(home, tag);
                }
            }

            string title = home.Strings.ReadSafe(PwDefs.TitleField);

            if (HomeItems.IsHomeTitle(title))
            {
                FolderItems folder = work.In(home.ParentGroup);
                string free = FreeTitle(folder, HomeItems.Retired(title));
                SetField(home, PwDefs.TitleField, free);
                folder.Rename(title, free);
            }

            MarkConverted(home);
        }
        else
        {
            // Dated by its last move and not now, so another copy's move of it since, such as to its Trash, is the later one.
            DateTime moved = After([home.LocationChanged]);
            PwUuid from = home.ParentGroup.Uuid;
            work.In(home.ParentGroup).Remove(home);
            home.ParentGroup.Entries.Remove(home);
            home.PreviousParentGroup = from;
            PwGroup bin = BinOfUpgrade();
            FolderItems trash = work.In(bin);
            MoveInto(bin, home);
            trash.Add(home);
            home.LocationChanged = moved;
        }

        work.Forget(home);
        work.Retired++;
    }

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

    /// <summary>One value a variable had on its home item, as its own item holds it, and when it became the value.</summary>
    /// <param name="Value">The value.</param>
    /// <param name="Type">Its type.</param>
    /// <param name="Guessed">Whether the type is a guess.</param>
    /// <param name="Hidden">Whether it is a hidden note.</param>
    /// <param name="Tags">The home item's tags then.</param>
    /// <param name="Since">When it became the value.</param>
    private sealed record VariableVersion(ProtectedString Value, FieldType Type, bool Guessed, HiddenNotes Hidden, List<string> Tags, DateTime Since);

    private static Guid IdOf(PwEntry entry) => new(entry.Uuid.UuidBytes, bigEndian: true);

    private static PwUuid SplitId(Guid home, string variable) => ToPwUuid(SplitVariable.IdOf(home, variable));

    private PwEntry MakeOwnItem(HomeItemWork work, PwGroup group, PwUuid id, string name, List<VariableVersion> versions, DateTime created, DateTime moved)
    {
        DateTime since = versions[^1].Since;
        PwEntry own = new(false, false)
        {
            Uuid = id,
            CreationTime = created,
            ExpiryTime = created,
            LastAccessTime = since,

            // Its place is the home item's, so a person's later move of it on another copy, such as to the Trash, wins there.
            LocationChanged = moved,
        };
        FolderItems folder = work.In(group);
        SetField(own, PwDefs.TitleField, FreeTitle(folder, name));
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
        folder.Add(own);
        return own;
    }

    private Dictionary<PwUuid, PwEntry> EntriesByUuid()
    {
        Dictionary<PwUuid, PwEntry> entries = [];

        foreach (PwEntry entry in _database.RootGroup.GetEntries(true))
        {
            entries.TryAdd(entry.Uuid, entry);
        }

        return entries;
    }

    private SplitVariable SplitOf(PwEntry home, string name, PwEntry own, string field, string? project) => new(
        new EntryName(project is null ? string.Empty : EnvConvention.GroupPath(project), home.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = home.Uuid.ToHexString() },
        name,
        new EntryName(PathOf(own.ParentGroup) ?? string.Empty, own.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = own.Uuid.ToHexString() })
    {
        OwnField = field,
    };

    /// <summary>
    /// Every value a variable had on its home item, the earliest first and the current one last, each dated when it became the value. A version
    /// that changed only something else, such as another variable, is none; one that changed the tags or the type is another at the same date.
    /// </summary>
    private static List<VariableVersion> VersionsOf(HomeItemWork work, PwEntry home, string name)
    {
        List<VariableVersion> versions = [];

        foreach (var (version, value, since) in Dated(home, version => work.Read(version).ValueOf(name)))
        {
            if (value is null)
            {
                continue;
            }

            HomeVersion read = work.Read(version);
            EntryField variable = read.Fields[name];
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
                new HiddenNotes(variable.IsMarkedHidden ? [name] : [], read.UnreadHidden),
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

        if (versions.Count == 0)
        {
            return versions;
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

    /// <summary>Dates a change the upgrade made a second after the entry's latest version, not now, so two copies that each make it hold the same entry.</summary>
    private static void MarkConverted(PwEntry entry)
    {
        PruneLayout(entry);
        PruneHiddenNotes(entry);
        PruneFormerNames(entry);
        entry.LastModificationTime = After(entry.History.Append(entry).Select(version => version.LastModificationTime));
    }

    /// <summary>The group <c>env/&lt;project&gt;</c>, matched group by group, or null when the vault has none.</summary>
    private PwGroup? FolderOf(string project) =>
        _database.RootGroup.Groups.Where(group => string.Equals(group.Name, EnvConvention.RootGroup, StringComparison.Ordinal))
            .SelectMany(root => root.Groups)
            .FirstOrDefault(group => string.Equals(group.Name, project, StringComparison.Ordinal) && !IsInBin(group));

    private static IEnumerable<string> VariablesEverIn(PwEntry home) => NamedLikeVariablesIn(home).Where(HomeItems.IsVariable);

    private static IEnumerable<string> NamedLikeVariablesIn(PwEntry home) =>
        home.History.Append(home).SelectMany(version => version.Strings).Select(field => field.Key).Distinct(StringComparer.Ordinal).Where(EnvConvention.IsAnyVariableName);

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
