extern alias KeePass;

using System.Globalization;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>The vault's format version (<see cref="VaultFormat"/>): 0 for none, null for a value no keypaste writes.</summary>
    internal int? FormatVersion => VaultFormat.Read(_database.RootGroup.CustomData.Get(VaultFormat.Key));

    /// <summary>Why this build can't read the vault's format, or null when it can (<see cref="VaultFormat.Refusal"/>).</summary>
    internal VaultFormatException? FormatRefusal(bool isAnotherVault = false) => VaultFormat.Refusal(_database.RootGroup.CustomData.Get(VaultFormat.Key), isAnotherVault);

    /// <summary>Writes <see cref="VaultFormat.Current"/> as the vault's format version.</summary>
    internal void WriteFormatVersion()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (FormatVersion != VaultFormat.Current)
        {
            WriteRootData(VaultFormat.Key, VaultFormat.Written);
        }
    }

    /// <summary>
    /// Converts, in memory, every shape an earlier format or another program wrote into the current one and writes the current format
    /// version: retired type tokens and kind names, untyped fields, variables leaving home items with the records and references naming them, and an ID for each project, stage and tagged item. It protects every value of a project, so a copy to be merged reads as the vault does.
    /// </summary>
    /// <param name="into">The vault this copy is to be merged into, or null (<see cref="SplitHomeItems"/>).</param>
    /// <returns>What changed.</returns>
    /// <remarks>
    /// Nothing here is a person's edit, so nothing here is dated now, which would make an old copy's names, notes and records the later ones
    /// in a merge: every group keeps its times, the vault's own only a second later so the version reaches another copy.
    /// </remarks>
    /// <exception cref="VaultUpgradeException">It failed unexpectedly and may be half done, so nothing may be saved or used.</exception>
    internal VaultShapeChanges ConvertShapes(KeePassInterop? into = null) => VaultUpgrade.Checked(() => ConvertEachShape(into));

    private VaultShapeChanges ConvertEachShape(KeePassInterop? into)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<(PwGroup Group, DateTime Changed, DateTime Used)> times = GroupsOf(_database).ConvertAll(group => (group, group.LastModificationTime, group.LastAccessTime));
        var earlier = (FormatVersion ?? 0) < VaultFormat.Current;
        var adopted = AdoptUpgradeBin();
        var seeds = earlier ? ReadProjectIdSeeds() : null;
        var renamed = RenameRetiredTokens();
        var kinds = RenameFormerKinds();
        var typed = GuessUntypedFields();
        var split = SplitHomeItems(into);
        SplitVariables followed = new([.. split.Moved, .. split.Settled]);
        Projects.ProjectRecords.FollowSplit(ReadProjectRecords(), followed, WriteConvertedRecord);
        var references = FollowSplitReferences(followed);

        if (seeds is not null)
        {
            GiveProjectIds(seeds);
        }

        ProtectProjectValues([.. _database.RootGroup.GetEntries(true)]);
        WriteFormatVersion();

        foreach (var (group, changed, used) in times)
        {
            group.LastModificationTime = changed;
            group.LastAccessTime = used;
        }

        if (earlier)
        {
            _database.RootGroup.LastModificationTime = After([_database.RootGroup.LastModificationTime]);
        }

        return new VaultShapeChanges(earlier, renamed, typed, split.Moved.Count, split.Retired, references) { KindsRenamed = kinds, Moved = split.Moved, EnvRecorded = split.Recorded, TrashAdopted = adopted };
    }

    /// <summary>Writes a project's record as the upgrade does (<see cref="WriteProjectRecord"/>), one it changes dated a second after the version before.</summary>
    private bool WriteConvertedRecord(Guid? entry, string title, IReadOnlyDictionary<string, string> fields)
    {
        PwEntry? kept = entry is { } id ? _database.RootGroup.FindEntry(ToPwUuid(id), true) : null;
        DateTime? before = kept?.LastModificationTime;

        if (!WriteProjectRecord(entry, title, fields))
        {
            return false;
        }

        if (kept is not null && before is { } changed)
        {
            kept.LastModificationTime = changed;
            MarkConverted(kept);
        }

        return true;
    }

    /// <summary>Whether the vault holds a shape only an earlier format wrote: a retired field-type token, in any entry or revision, or a home item holding a variable.</summary>
    internal bool HoldsEarlierShapes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _database.RootGroup.GetEntries(true).Any(entry => RetiredTokens(entry) > 0 || entry.History.Any(revision => RetiredTokens(revision) > 0))
            || FindHomeItems().Count > 0;
    }

    /// <summary>
    /// Renames what keypaste 1.0.0 kept under earlier names, in every entry and revision, in custom data alone: a project item's kind, the
    /// mark of an item an agent created, and the kind names of smart groups.
    /// </summary>
    /// <returns>How many were renamed.</returns>
    internal int RenameFormerKinds()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var renamed = 0;

        foreach (PwEntry entry in _database.RootGroup.GetEntries(true).SelectMany(entry => new[] { entry }.Concat(entry.History)))
        {
            if (string.Equals(entry.CustomData.Get(ItemKinds.CustomDataKey), KindNameUpgrade.FormerProject, StringComparison.Ordinal))
            {
                entry.CustomData.Set(ItemKinds.CustomDataKey, ItemKinds.Name(ItemKind.Project));
                renamed++;
            }
        }

        foreach (PwEntry entry in _database.RootGroup.GetEntries(true).SelectMany(entry => new[] { entry }.Concat(entry.History)))
        {
            if (entry.CustomData.Get(RecordKeyUpgrade.FormerAgentCreated) is { } mark)
            {
                entry.CustomData.Remove(RecordKeyUpgrade.FormerAgentCreated);

                if (!entry.CustomData.Exists(_agentCreated))
                {
                    entry.CustomData.Set(_agentCreated, mark);
                }

                renamed++;
            }
        }

        if (KindNameUpgrade.RewriteSmartGroups(ReadRootData(SmartGroups.CustomDataKey)) is { } rewritten)
        {
            WriteRootData(SmartGroups.CustomDataKey, rewritten);
            renamed++;
        }

        return renamed;
    }

    /// <summary>
    /// Rewrites every retired field-type token, in every entry and revision, as the type that replaced it, in custom data alone.
    /// </summary>
    /// <returns>How many fields were rewritten.</returns>
    internal int RenameRetiredTokens()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var renamed = 0;

        foreach (PwEntry entry in _database.RootGroup.GetEntries(true))
        {
            renamed += RenameRetiredTokens(entry);

            foreach (PwEntry revision in entry.History)
            {
                renamed += RenameRetiredTokens(revision);
            }
        }

        return renamed;
    }

    private static int RetiredTokens(PwEntry entry) =>
        ReadStored(entry)?.Count(field => FieldTokenUpgrade.TryRead(field.Type, out _)) ?? 0;

    private static int RenameRetiredTokens(PwEntry entry)
    {
        if (ReadStored(entry) is not { } stored || !stored.Exists(field => FieldTokenUpgrade.TryRead(field.Type, out _)))
        {
            return 0;
        }

        var renamed = 0;
        List<StoredField> rewritten = [];

        foreach (StoredField field in stored)
        {
            if (FieldTokenUpgrade.TryRead(field.Type, out FieldType type))
            {
                rewritten.Add(field with { Type = FieldTypes.Token(type) });
                renamed++;
            }
            else
            {
                rewritten.Add(field);
            }
        }

        WriteStored(entry, rewritten);
        return renamed;
    }

    /// <summary>
    /// Gives every custom field without a type, on every live item outside keypaste's own records and the Trash, the type its kind fixes
    /// or else the one keypaste last kept for it (<see cref="DecidedOf"/>) or a guess, safe-first and marked guessed, in custom data alone.
    /// </summary>
    /// <returns>How many fields were typed.</returns>
    internal int GuessUntypedFields()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var typed = 0;

        foreach (PwEntry entry in LiveEntries())
        {
            List<EntryField> fields = FieldsOf(entry);

            HashSet<string> unmarked = GuessesLeftUnmarked(entry);

            if (unmarked.Count == 0 && fields.TrueForAll(field => field.Type is not null))
            {
                continue;
            }

            ItemKind kind = KindOf(entry);
            List<LayoutField> layout = [];

            foreach (EntryField field in fields)
            {
                if (field.Type is not null && !unmarked.Contains(field.Name))
                {
                    layout.Add(LayoutOf(field));
                    continue;
                }

                layout.Add(FieldTypes.OfKindField(kind, field.Name) is { } fixedType
                    ? new LayoutField(field.Name, fixedType, false)
                    : DecidedOf(entry, field.Name));
                typed++;
            }

            StoreLayout(entry, layout);
        }

        return typed;
    }

    /// <summary>
    /// Points every whole-value <c>kp:///</c> reference to a moved variable at its own item, in every live item's custom fields, each changed
    /// item keeping a revision and dated one second later, so two copies upgraded apart change it alike.
    /// </summary>
    /// <param name="moved">The variables moved.</param>
    /// <returns>How many references were rewritten.</returns>
    internal int FollowSplitReferences(SplitVariables moved)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (moved.IsEmpty)
        {
            return 0;
        }

        var rewritten = 0;

        foreach (PwEntry entry in LiveEntries())
        {
            List<(string Name, ProtectedString Value)> changes = [];

            foreach (EntryField field in FieldsOf(entry))
            {
                ProtectedString held = entry.Strings.Get(field.Name)!;

                if (FieldReferences.TryTarget(held.ReadString(), out var target)
                    && moved.Find(target.Item, target.Field) is { } variable)
                {
                    changes.Add((field.Name, new ProtectedString(held.IsProtected, FieldReferences.To(variable.Own, variable.OwnField))));
                }
            }

            if (changes.Count == 0)
            {
                continue;
            }

            KeepRevision(entry);

            foreach (var (name, value) in changes)
            {
                entry.Strings.Set(name, value);
            }

            MarkConverted(entry);
            rewritten += changes.Count;
        }

        return rewritten;
    }

    /// <summary>
    /// Every item in a project's own folder, tagged into it, holding a variable that can leave it (<see cref="Splittable"/>), with its group
    /// and its project, the earliest created first, so a title two of them would take goes to the same one in every copy.
    /// </summary>
    private List<(PwGroup Group, PwEntry Entry, string Project)> FindHomeItems()
    {
        var earlier = (FormatVersion ?? 0) < VaultFormat.Current;
        List<(PwGroup Group, PwEntry Entry, string Project)> found = [];

        foreach (PwGroup env in _database.RootGroup.Groups.Where(group => string.Equals(group.Name, EnvConvention.RootGroup, StringComparison.Ordinal)))
        {
            foreach (PwGroup own in env.Groups.Where(group => EnvConvention.IsValidProject(group.Name, out _)))
            {
                foreach (PwEntry entry in own.Entries)
                {
                    if (TagsOf(entry).Select(ProjectTag.Read).Any(tag => tag.Kind == ProjectTagKind.Member && string.Equals(tag.Project, own.Name, StringComparison.Ordinal))
                        && Splittable(entry, earlier).Count > 0)
                    {
                        found.Add((own, entry, own.Name));
                    }
                }
            }
        }

        return
        [
            .. found.OrderBy(home => Second(home.Entry.CreationTime))
                .ThenBy(home => home.Entry.Strings.ReadSafe(PwDefs.TitleField).Length)
                .ThenBy(home => home.Entry.Strings.ReadSafe(PwDefs.TitleField), StringComparer.Ordinal)
                .ThenBy(home => home.Entry.Uuid.ToHexString(), StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// The variables that leave an item in a project's own folder: on a home item every variable, and, at the upgrade from an earlier
    /// format, on any other item each lower-case one its title does not name, which those releases counted on every item there and this
    /// one counts only on the item titled with it. A variable whose value holds a placeholder stays, with every variable it names.
    /// </summary>
    private static List<EntryField> Splittable(PwEntry home, bool earlier)
    {
        var title = home.Strings.ReadSafe(PwDefs.TitleField);
        List<EntryField> variables = HomeItems.IsHomeTitle(title)
            ? VariablesOf(home)
            : earlier
                ? VariablesOf(home).FindAll(field => !EnvConvention.IsVariableField(field.Name, title))
                : [];

        return WithoutPlaceholders(home, variables);
    }

    /// <summary>The variables less each whose value holds a placeholder, which fills in from its own item, and every one it names.</summary>
    private static List<EntryField> WithoutPlaceholders(PwEntry home, List<EntryField> variables)
    {
        HashSet<string> staying = new(StringComparer.Ordinal);

        foreach (EntryField variable in variables)
        {
            var value = home.Strings.Get(variable.Name)!.ReadString();

            if (KeePassPlaceholders.HoldsPlaceholder(value))
            {
                staying.Add(variable.Name);
                staying.UnionWith(variables.Where(named => KeePassPlaceholders.Names(value, named.Name)).Select(named => named.Name));
            }
        }

        return variables.FindAll(variable => !staying.Contains(variable.Name));
    }

    /// <summary>The variable's title in its folder, or the first of <c>&lt;name&gt; (2)</c>, <c>(3)</c> and so on that no item there has.</summary>
    private static string FreeTitle(FolderItems folder, string name)
    {
        var title = name;

        for (var n = 2; folder.HasTitle(title); n++)
        {
            title = string.Create(CultureInfo.InvariantCulture, $"{name} ({n})");
        }

        return title;
    }

    /// <summary>Each item in the folder, other than the home item, that holds the variable as its own and is in every one of the home item's stages.</summary>
    private static IEnumerable<PwEntry> OwnItemsOf(FolderItems folder, PwUuid home, string name, HashSet<string> stages) =>
        folder.Holding(name).Where(entry => !entry.Uuid.Equals(home)
            && entry.Strings.Exists(name)
            && EnvConvention.IsVariableField(name, entry.Strings.ReadSafe(PwDefs.TitleField))
            && !HomeItems.IsHomeTitle(entry.Strings.ReadSafe(PwDefs.TitleField))
            && stages.IsSubsetOf(TagsOf(entry)));

    /// <summary>Whether a home item holds anything besides its variables: a standard field other than its title, another custom field or an attachment.</summary>
    private static bool HoldsMore(PwEntry entry, List<EntryField> variables)
    {
        HashSet<string> names = [.. variables.Select(variable => variable.Name)];
        return entry.Binaries.UCount > 0 || entry.Strings.Any(field => field.Key != PwDefs.TitleField && !field.Value.IsEmpty && !names.Contains(field.Key));
    }

    /// <summary>Every live item outside keypaste's own records and the Trash.</summary>
    private IEnumerable<PwEntry> LiveEntries()
    {
        PwGroup? bin = Bin();
        PwGroup? last = null;
        var isLive = false;

        foreach (PwEntry entry in _database.RootGroup.GetEntries(true))
        {
            if (entry.ParentGroup is not { } group)
            {
                continue;
            }

            // A group's entries come together, so each group's place is worked out once.
            if (!ReferenceEquals(group, last))
            {
                (last, isLive) = (group, !IsRecycled(entry, bin) && !ReservedGroups.IsReserved(PathOf(group) ?? string.Empty));
            }

            if (isLive)
            {
                yield return entry;
            }
        }
    }
}
