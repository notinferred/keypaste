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

    /// <summary>Writes <see cref="VaultFormat.Current"/> as the vault's format version.</summary>
    internal void WriteFormatVersion()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (FormatVersion != VaultFormat.Current)
        {
            WriteRootData(VaultFormat.Key, VaultFormat.Written);
        }
    }

    /// <summary>Whether the vault holds a shape only an earlier format wrote: a retired field-type token, in any entry or revision, or a home item holding a variable.</summary>
    internal bool HoldsEarlierShapes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _database.RootGroup.GetEntries(true).Any(entry => RetiredTokens(entry) > 0 || entry.History.Any(revision => RetiredTokens(revision) > 0))
            || FindHomeItems().Count > 0;
    }

    /// <summary>Renames the kind keypaste 1.0.0 kept for a project's item, in every entry and revision, in custom data alone.</summary>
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

        if (KindNameUpgrade.RewriteSmartGroups(ReadRootData(SmartGroups.CustomDataKey)) is { } rewritten)
        {
            WriteRootData(SmartGroups.CustomDataKey, rewritten);
            renamed++;
        }

        return renamed;
    }

    /// <summary>Rewrites every retired field-type token, in every entry and revision, as the type that replaced it, in custom data alone.</summary>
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
    /// or else a guess, safe-first and marked guessed, in custom data alone.
    /// </summary>
    /// <returns>How many fields were typed.</returns>
    internal int GuessUntypedFields()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var typed = 0;

        foreach (PwEntry entry in LiveEntries())
        {
            List<EntryField> fields = FieldsOf(entry);

            if (fields.TrueForAll(field => field.Type is not null))
            {
                continue;
            }

            ItemKind kind = KindOf(entry);
            List<LayoutField> layout = [];

            foreach (EntryField field in fields)
            {
                if (field.Type is not null)
                {
                    layout.Add(LayoutOf(field));
                    continue;
                }

                ProtectedString held = entry.Strings.Get(field.Name)!;
                layout.Add(FieldTypes.OfKindField(kind, field.Name) is { } fixedType
                    ? new LayoutField(field.Name, fixedType, false)
                    : new LayoutField(field.Name, FieldTypeGuesser.Guess(field.Name, held.ReadString(), held.IsProtected), true));
                typed++;
            }

            StoreLayout(entry, layout);
        }

        return typed;
    }

    /// <summary>
    /// Gives each variable that leaves an item in a project's own folder (<see cref="Splittable"/>), most often a home item
    /// (<see cref="Upgrades.HomeItems"/>), an item of its own, as a new variable is written: in the home item's
    /// folder, titled with its name or the first free <c> (n)</c> after it, its value in a field of the same name, typed (the type it kept, or a
    /// guess marked guessed) and tagged as the home item is. A variable whose value holds a placeholder stays, with every variable it names,
    /// since a placeholder fills in from its own item. A home item left holding nothing else goes to the Trash whole, or, with the Trash off,
    /// is deleted; one holding more keeps that, its moved variables removed in a revision.
    /// </summary>
    /// <param name="retired">How many home items went to the Trash or were deleted.</param>
    /// <returns>Each variable moved, from its home item to its own.</returns>
    internal IReadOnlyList<SplitVariable> SplitHomeItems(out int retired)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        retired = 0;
        List<SplitVariable> moved = [];

        foreach (var (group, home, project) in FindHomeItems())
        {
            var groupPath = EnvConvention.GroupPath(project);
            var homeName = new EntryName(groupPath, home.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = home.Uuid.ToHexString() };
            List<EntryField> variables = Splittable(home, (FormatVersion ?? 0) < VaultFormat.Current);

            List<string> tags = TagsOf(home);

            foreach (EntryField variable in variables)
            {
                ProtectedString held = home.Strings.Get(variable.Name)!;
                (FieldType type, bool guessed) = variable.Type is { } kept
                    ? (kept, variable.IsTypeGuessed)
                    : (FieldTypeGuesser.Guess(variable.Name, held.ReadString(), held.IsProtected), true);

                PwEntry own = NewEntry();
                SetField(own, PwDefs.TitleField, FreeTitle(group, variable.Name));
                SetField(own, PwDefs.UserNameField, string.Empty);
                SetField(own, PwDefs.PasswordField, string.Empty);
                SetField(own, PwDefs.UrlField, string.Empty);
                SetField(own, PwDefs.NotesField, string.Empty);
                own.Strings.Set(variable.Name, held.WithProtection(FieldTypes.Of(type).Group != FieldMenuGroup.CanBeShown));
                StoreLayout(own, [new LayoutField(variable.Name, type, guessed)]);

                foreach (string tag in tags)
                {
                    _ = AddTagTo(own, tag);
                }

                group.AddEntry(own, true);
                moved.Add(new SplitVariable(homeName, variable.Name, new EntryName(groupPath, own.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = own.Uuid.ToHexString() }));
            }

            if (HoldsMore(home, variables))
            {
                KeepRevision(home);

                foreach (EntryField variable in variables)
                {
                    home.Strings.Remove(variable.Name);
                }

                PruneLayout(home);
                MarkEdited(home);
                continue;
            }

            retired++;

            if (!RecyclesItems)
            {
                Forget(group, home);
                continue;
            }

            group.Entries.Remove(home);
            home.PreviousParentGroup = group.Uuid;
            MoveInto(EnsureBin(), home);
        }

        return moved;
    }

    /// <summary>
    /// Points every whole-value <c>kp:///</c> reference to a moved variable at its own item, in every live item's custom fields, each changed
    /// item keeping a revision.
    /// </summary>
    /// <param name="moved">The variables moved.</param>
    /// <returns>How many references were rewritten.</returns>
    internal int FollowSplitReferences(IReadOnlyList<SplitVariable> moved)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (moved.Count == 0)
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
                    && moved.FirstOrDefault(variable => variable.Moves(target)) is { } variable)
                {
                    changes.Add((field.Name, new ProtectedString(held.IsProtected, FieldReferences.To(variable.Own, variable.Field))));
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

            MarkEdited(entry);
            rewritten += changes.Count;
        }

        return rewritten;
    }

    /// <summary>Replaces what one import record says, as <see cref="Projects.ImportRecords"/> writes it.</summary>
    /// <returns>Whether the vault held the record.</returns>
    internal bool RewriteImport(string id, string json)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ImportWith(id) is not { } found)
        {
            return false;
        }

        found.Entry.CustomData.Set(_importRecord, json);
        return true;
    }

    /// <summary>
    /// Every item in a project's own folder, tagged into it, holding a variable that can leave it (<see cref="Splittable"/>), with its group
    /// and its project, in traversal order.
    /// </summary>
    private List<(PwGroup Group, PwEntry Entry, string Project)> FindHomeItems()
    {
        var earlier = (FormatVersion ?? 0) < VaultFormat.Current;
        List<(PwGroup, PwEntry, string)> found = [];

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

        return found;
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
            ? FieldsOf(home).FindAll(field => HomeItems.IsVariable(field.Name))
            : earlier
                ? FieldsOf(home).FindAll(field => HomeItems.IsVariable(field.Name) && !EnvConvention.IsVariableField(field.Name, title))
                : [];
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

    /// <summary>The variable's title in its group, or the first of <c>&lt;name&gt; (2)</c>, <c>(3)</c> and so on that no item there has.</summary>
    private static string FreeTitle(PwGroup group, string name)
    {
        HashSet<string> taken = [.. group.Entries.Select(entry => entry.Strings.ReadSafe(PwDefs.TitleField))];
        var title = name;

        for (var n = 2; taken.Contains(title); n++)
        {
            title = string.Create(CultureInfo.InvariantCulture, $"{name} ({n})");
        }

        return title;
    }

    /// <summary>Whether a home item holds anything besides its variables: a standard field other than its title, another custom field or an attachment.</summary>
    private static bool HoldsMore(PwEntry entry, List<EntryField> variables) =>
        entry.Binaries.UCount > 0
        || entry.Strings.Any(field => field.Key != PwDefs.TitleField && !field.Value.IsEmpty && !variables.Exists(variable => variable.Name == field.Key));

    /// <summary>Every live item outside keypaste's own records and the Trash.</summary>
    private IEnumerable<PwEntry> LiveEntries()
    {
        return _database.RootGroup.GetEntries(true).Where(entry =>
            entry.ParentGroup is { } group && !IsInBin(group) && !ReservedGroups.IsReserved(PathOf(group) ?? string.Empty));
    }
}
