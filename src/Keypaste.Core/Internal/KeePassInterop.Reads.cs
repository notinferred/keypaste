extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Utility;


namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>How many times every item was read for one answer, how many of those read passwords and notes, and how many times a project's items alone were read. A test seam.</summary>
    internal (int Items, int Secrets, int Projects) WholeReads { get; private set; }

    /// <summary>How many times every item was looked through for those holding some keys. A test seam.</summary>
    internal int KeyReads { get; private set; }

    private void CountWholeRead(bool secrets = false) => WholeReads = WholeReads with { Items = WholeReads.Items + 1, Secrets = WholeReads.Secrets + (secrets ? 1 : 0) };

    /// <summary>Returns every entry in the vault, depth-first from the root group.</summary>
    /// <remarks>
    /// The recycle bin is not walked. See <see cref="Bin"/> for why that one exclusion is here
    /// rather than at each of the callers that must not see a deleted entry.
    /// </remarks>
    internal IReadOnlyList<VaultEntry> ReadEntries()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CountWholeRead(secrets: true);

        List<VaultEntry> entries = [];
        Collect(_database.RootGroup, string.Empty, entries, Bin(), Read);
        return entries;
    }

    /// <summary>The name of every entry <see cref="ReadEntries"/> returns, each with its UUID, in its order; no field but the title is read.</summary>
    internal IReadOnlyList<EntryName> ReadNames()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CountWholeRead();

        List<EntryName> names = [];
        Collect(_database.RootGroup, string.Empty, names, Bin(), NameIn);
        return names;
    }

    /// <summary>Each entry <see cref="ReadEntries"/> returns whose <see cref="VaultEntry.Path"/> is <paramref name="entryPath"/>, in its order; no other entry's value is read.</summary>
    internal IReadOnlyList<VaultEntry> ReadEntriesAt(string entryPath) => At(entryPath, Read);

    /// <summary>The name of each entry <see cref="ReadEntriesAt"/> returns; no value is read.</summary>
    internal IReadOnlyList<EntryName> ReadNamesAt(string entryPath) => At(entryPath, NameIn);

    private List<T> At<T>(string entryPath, Func<PwEntry, string, T> read)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<T> entries = [];
        CollectAt(_database.RootGroup, string.Empty, entryPath, entries, Bin(), read);
        return entries;
    }

    private static EntryName NameIn(PwEntry entry, string groupPath) => new(groupPath, ReadField(entry, PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() };

    /// <summary>
    /// Each live entry directly in one of keypaste's own groups, found as <see cref="InNamedGroups"/> finds it, in its order,
    /// and the name of each of them whose UUID the vault also holds a tombstone for; no other entry's value is read.
    /// </summary>
    internal IReadOnlyList<VaultEntry> ReadEntriesIn(string groupPath, out IReadOnlySet<EntryName> tombstoned)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        HashSet<PwUuid> deleted = [.. _database.DeletedObjects.Select(tombstone => tombstone.Uuid)];
        List<VaultEntry> entries = [];
        HashSet<EntryName> names = [];

        foreach (var (group, entry) in InNamedGroups(groupPath))
        {
            var read = Read(entry, PathOf(group)!);
            entries.Add(read);

            if (deleted.Contains(entry.Uuid))
            {
                names.Add(EntryName.Of(read));
            }
        }

        tombstoned = names;
        return entries;
    }

    /// <summary>Every entry whose title, group path, username, URL and own tags meet the text, as <see cref="SearchMatcher"/> matches them; every entry for blank text.</summary>
    /// <remarks>
    /// The same traversal as <see cref="Collect"/>, so a result can never name a path a listing
    /// would not report, and the recycle bin is skipped for the reason <see cref="Bin"/> gives.
    /// Only the four fields and the tags are read unless <c>shownAt</c> asks for more, and then only what <see cref="ShownNamesOf"/>
    /// gives: <see cref="PwDefs.PasswordField"/> and a field that starts hidden are never touched here, which is what makes
    /// <see cref="MatchedFields"/>'s claim about them structural rather than a filter.
    /// </remarks>
    internal IReadOnlyList<EntryMatch> Search(SearchText query) => Search(query, [], default, TimeZoneInfo.Utc);

    /// <summary>
    /// Every entry <see cref="Search(SearchText)"/> finds that also meets each of a search's other terms, as a smart group's conditions
    /// read it by <see cref="SmartItemOf"/>, which reads no value either. With <paramref name="shownAt"/>, the changes the vault has seen, a word no name holds is also looked for in what else the entry's page
    /// shows unmasked, as the app's search does; without, names alone are compared, as the terminal's does.
    /// </summary>
    internal IReadOnlyList<EntryMatch> Search(SearchText query, IReadOnlyList<SmartCondition> filters, DateTimeOffset now, TimeZoneInfo zone, long? shownAt = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<EntryMatch> matches = [];
        CollectMatches(_database.RootGroup, string.Empty, query, filters, now, zone, shownAt, matches, Bin(), new(StringComparer.Ordinal));
        return matches;
    }

    /// <summary>Every live entry outside keypaste's own groups as a smart group's conditions read it, by the traversal <see cref="Collect"/> uses; no value is read but, with <paramref name="shownAt"/>, what its page shows unmasked.</summary>
    internal IReadOnlyList<SmartItem> ReadSmartItems(long? shownAt = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CountWholeRead();

        List<SmartItem> items = [];
        CollectSmartItems(_database.RootGroup, string.Empty, shownAt, items, Bin(), new(StringComparer.Ordinal));
        return items;
    }

    /// <summary>Returns the one entry with this name, or null when the vault holds none.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal VaultEntry? FindEntry(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? Read(found.Entry, PathOf(found.Group)!) : null;
    }

    /// <summary>The kind and expiry <see cref="FindEntry"/> gives, without reading a value, or null when the vault holds no such entry.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal (ItemKind Kind, DateTimeOffset? Expires)? ReadKindAndExpiry(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? (KindOf(found.Entry), ExpiryOf(found.Entry)) : null;
    }

    /// <summary>Returns every group path in the vault, excluding the root group.</summary>
    /// <remarks>
    /// Separate from <see cref="ReadEntries"/> because a group holding no entries is invisible in
    /// an entry listing, and <c>keepassxc-cli ls -R -f</c> shows it. A listing that silently drops
    /// empty groups would disagree with KeePassXC about the shape of the same file.
    /// </remarks>
    internal IReadOnlyList<string> ReadGroupPaths()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<string> paths = [];
        CollectGroups(_database.RootGroup, string.Empty, paths, Bin());
        return paths;
    }

    /// <summary>How many entries each group <see cref="ReadGroupPaths"/> gives holds itself, by its path.</summary>
    internal IReadOnlyDictionary<string, int> CountGroups()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Dictionary<string, int> counts = new(StringComparer.Ordinal);
        PwGroup? bin = Bin();
        Count(_database.RootGroup, string.Empty);
        return counts;

        void Count(PwGroup group, string groupPath)
        {
            foreach (PwGroup child in group.Groups.Where(child => !ReferenceEquals(child, bin)))
            {
                var path = ChildPath(groupPath, child.Name);
                counts[path] = counts.GetValueOrDefault(path) + (int)child.Entries.UCount;
                Count(child, path);
            }
        }
    }

    /// <summary>Each distinct username a live entry outside keypaste's own groups holds, with how many hold it, by the traversal <see cref="Collect"/> uses; no other field is read.</summary>
    internal IReadOnlyDictionary<string, int> ReadUsernameUses()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Dictionary<string, int> uses = new(StringComparer.Ordinal);
        CollectUsernames(_database.RootGroup, string.Empty, uses, Bin());
        return uses;
    }

    /// <summary>The websites live entries outside keypaste's own groups have an icon asked for; no field but the web address is read.</summary>
    internal IReadOnlySet<string> ReadIconSites()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        HashSet<string> sites = new(StringComparer.Ordinal);
        CollectIconSites(_database.RootGroup, string.Empty, sites, Bin());
        return sites;
    }

    /// <summary>Every live entry outside keypaste's own groups as a list shows it, by the traversal <see cref="Collect"/> uses; no password or note is read, and no custom field's value is given.</summary>
    /// <remarks>Of an item that may be a certificate's, the values of its typed fields are read to tell whether each type still holds. With <paramref name="seesTypes"/> those of every item are, and an untyped field's, hidden or not, to guess its type.</remarks>
    /// <param name="seesTypes">Whether each field's type is seen as it goes, so this computer records it (<see cref="TypeLedger"/>).</param>
    /// <param name="goesOn">Asked before each item, and may let another reader in; once it says no, what was read is of no use and the rest is left out.</param>
    internal IReadOnlyList<ListedItem> ReadItems(bool seesTypes, Func<bool> goesOn)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CountWholeRead();

        PwGroup? bin = Bin();
        List<ListedItem> items = [];
        Dictionary<string, IReadOnlySet<string>> marks = new(StringComparer.Ordinal);
        Collect(_database.RootGroup, string.Empty);

        var variables = VariableItem.ToldApart([.. items.Select(item => item.Variable).OfType<VariableItem>()]);
        var next = 0;
        return variables.Count == 0 ? items : items.ConvertAll(item => item.Variable is null ? item : item with { Variable = variables[next++] });

        void Collect(PwGroup group, string groupPath)
        {
            if (ReservedGroups.IsReserved(groupPath))
            {
                return;
            }

            foreach (PwEntry entry in group.Entries)
            {
                if (!goesOn())
                {
                    return;
                }

                items.Add(new ListedItem(
                    new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() },
                    KindOf(entry),
                    TagsOf(entry),
                    new DateTimeOffset(DateTime.SpecifyKind(entry.LastModificationTime, DateTimeKind.Utc)))
                {
                    Username = ReadField(entry, PwDefs.UserNameField),
                    Url = ReadField(entry, PwDefs.UrlField),
                    Used = UseOf(entry),
                    Certificate = CertificateOf(entry)?.Facts,
                    Variable = VariableItemOf(entry, groupPath),
                });

                if (seesTypes)
                {
                    _ = TypesOf(entry, groupPath, marks);
                }
            }

            foreach (PwGroup child in group.Groups)
            {
                if (!ReferenceEquals(child, bin))
                {
                    Collect(child, ChildPath(groupPath, child.Name));
                }
            }
        }
    }

    /// <summary>The certificate the one entry with this name is the item of, or null.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal CertificateItem? ReadCertificateItem(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? CertificateOf(found.Entry) : null;
    }

    /// <summary>
    /// The certificate that expires first among the entry's Certificate fields, for an entry that is nothing else: one of no kind, or a note
    /// with nothing written in it, and no password, one-time code or filled Secret field; the certificate's private key may stand beside it.
    /// Values are read only of an item that keeps a Certificate or a Reference type, and only what the certificate says of itself is kept.
    /// </summary>
    private static CertificateItem? CertificateOf(PwEntry entry)
    {
        if (entry.Strings.All(field => PwDefs.IsStandardField(field.Key)) || Holds(entry, PwDefs.PasswordField))
        {
            return null;
        }

        ItemKind kind = KindOf(entry);

        if (kind != ItemKind.None && (kind != ItemKind.SecureNote || Holds(entry, PwDefs.NotesField)))
        {
            return null;
        }

        // A field that was a reference may hold a certificate now; with neither stored, no value need be read to tell.
        if (ReadStored(entry)?.Exists(field => field.Type is { } token && FieldTypes.Read(token) is (FieldType.Certificate or FieldType.Reference, _)) != true)
        {
            return null;
        }

        List<EntryField> fields = FieldsOf(entry);

        return fields.Exists(field => IsOwnSecret(entry, field, kind)) ? null : fields
            .Where(field => field.Type == FieldType.Certificate)
            .Select(field => FieldFacts.TryReadCertificate(Uncached(entry.Strings.GetSafe(field.Name)), out CertificateFacts? facts) ? new CertificateItem(field.Name, facts) : null)
            .OfType<CertificateItem>()
            .MinBy(certificate => certificate.Facts.Expires);
    }

    // A password, a code or a passkey, which signs in on its own, unlike a private key, which is the certificate's other half.
    private static bool IsOwnSecret(PwEntry entry, EntryField field, ItemKind kind) => Holds(entry, field.Name)
        && (CredentialFields.IsSeedField(field.Name) || FieldDisplay.ShownAs(field, kind) is FieldType.Secret or FieldType.OneTimeCode or FieldType.Passkey);

    /// <summary>The names of each live entry's fields that hold something, by its UUID as hex, as a listing names them; no value is read.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> ReadFieldNames()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        PwGroup? bin = Bin();
        Dictionary<string, IReadOnlyList<string>> names = new(StringComparer.Ordinal);
        Dictionary<string, IReadOnlySet<string>> marks = new(StringComparer.Ordinal);

        foreach (PwEntry entry in _database.RootGroup.GetEntries(true).Where(entry => !IsRecycled(entry, bin)))
        {
            names[entry.Uuid.ToHexString()] = Listed(entry, new EntryName(PathOf(entry.ParentGroup) ?? string.Empty, string.Empty), marks).Fields;
        }

        return names;
    }

    /// <summary>Every live entry as a listing names it, by the traversal <see cref="Collect"/> uses; no value is read.</summary>
    internal IReadOnlyList<ListedEntry> ReadListing()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CountWholeRead();

        List<ListedEntry> listed = [];
        CollectListing(_database.RootGroup, string.Empty, listed, Bin(), new(StringComparer.Ordinal));
        return listed;
    }

    /// <summary>
    /// Every live entry outside keypaste's own groups as a search names it, by the traversal <see cref="Collect"/> uses; only its URL and,
    /// where <paramref name="shows"/> says so, its username, its host field and each field's references are read.
    /// </summary>
    internal IReadOnlyList<IndexedEntry> ReadIndex(Func<EntryName, string, bool> shows)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<IndexedEntry> indexed = [];
        CollectIndex(_database.RootGroup, string.Empty, indexed, Bin(), shows, new(StringComparer.Ordinal));
        return indexed;
    }

    /// <summary>A live entry outside the recycle bin and keypaste's own groups by its UUID, as its fields, its own placeholders' fields and what its Email fields may give, or null when there is none.</summary>
    internal (VaultEntry Entry, PlaceholderFields Fields, IReadOnlyList<string> Emails)? ReadLiveByUuid(string uuidHex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (uuidHex.Length != 32 || !uuidHex.All(char.IsAsciiHexDigit)
            || _database.RootGroup.FindEntry(new PwUuid(Convert.FromHexString(uuidHex)), true) is not { } entry
            || PathOf(entry.ParentGroup) is not { } groupPath
            || ReservedGroups.IsReserved(groupPath)
            || IsInBin(entry.ParentGroup))
        {
            return null;
        }

        // Only browser fill reads an item this way, at the person's own pick, so a placeholder may fill in a reference's source.
        return (Read(entry, groupPath), PlaceholderFieldsOf(entry, groupPath, follow: true), ReleasableEmailsOf(entry));
    }

    /// <summary>Every live entry with its own tags, and the variable fields of each one a project tag names, by the traversal <see cref="Collect"/> uses.</summary>
    /// <param name="fileContents">Whether a File variable's content is read too, which only a release does; otherwise its name and size.</param>
    /// <param name="projects">The projects whose items are read, or null to read every item.</param>
    /// <param name="keys">The variables whose items are read, or null to read every item of those projects.</param>
    /// <param name="goesOn">Asked before each item, as <see cref="ReadItems"/> asks it, or null to read them in one hold.</param>
    internal IReadOnlyList<EnvEntry> ReadEnvEntries(bool fileContents = false, IReadOnlyCollection<string>? projects = null, IReadOnlyCollection<string>? keys = null, Func<bool>? goesOn = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (projects is null)
        {
            CountWholeRead();
        }
        else if (keys is null)
        {
            WholeReads = WholeReads with { Projects = WholeReads.Projects + 1 };
        }
        else
        {
            KeyReads++;
        }

        List<EnvEntry> found = [];
        CollectEnvEntries(_database.RootGroup, string.Empty, found, Bin(), fileContents, projects, keys, new(StringComparer.Ordinal), goesOn ?? (() => true));
        return found;
    }

    /// <summary>Every live item outside keypaste's own groups by title, UUID and tags, with the names of the custom fields it holds and those its layout names when a project tag names it; no value.</summary>
    internal IReadOnlyList<EnvEntry> ReadEnvNames()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return [.. ItemEntries().Where(entry => !IsInBin(entry.ParentGroup)).Select(NamesOnly)];

        static EnvEntry NamesOnly(PwEntry entry)
        {
            List<string> tags = TagsOf(entry);
            EnvEntry named = new(new EntryName(string.Empty, ReadField(entry, PwDefs.TitleField)), tags, new Dictionary<string, HeldValue>(StringComparer.Ordinal)) { Uuid = entry.Uuid.ToHexString() };

            return tags.Exists(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member)
                ? named with { FieldNames = FieldNamesOf(entry), LaidOutFields = LaidOutFieldsOf(entry) }
                : named;
        }
    }

    /// <summary>The names of an entry's custom fields, in ordinal order.</summary>
    private static List<string> FieldNamesOf(PwEntry entry) =>
        [.. entry.Strings.Select(field => field.Key).Where(key => !PwDefs.IsStandardField(key)).Order(StringComparer.Ordinal)];

    /// <summary>The names an entry's stored field layout holds, held or not.</summary>
    private static List<string> LaidOutFieldsOf(PwEntry entry) => [.. (ReadStored(entry) ?? []).Select(field => field.Name)];

    private static void Collect<T>(PwGroup group, string groupPath, List<T> entries, PwGroup? bin, Func<PwEntry, string, T> read)
    {
        foreach (PwEntry entry in group.Entries)
        {
            entries.Add(read(entry, groupPath));
        }

        foreach (PwGroup child in group.Groups)
        {
            if (ReferenceEquals(child, bin))
            {
                continue;
            }

            Collect(child, ChildPath(groupPath, child.Name), entries, bin, read);
        }
    }

    private static void CollectAt<T>(PwGroup group, string groupPath, string entryPath, List<T> entries, PwGroup? bin, Func<PwEntry, string, T> read)
    {
        foreach (PwEntry entry in group.Entries)
        {
            string title = ReadField(entry, PwDefs.TitleField);

            // Joined as VaultEntry.Path joins it, so this finds exactly what comparing every read entry's path found.
            if (string.Equals(groupPath.Length == 0 ? title : groupPath + "/" + title, entryPath, StringComparison.Ordinal))
            {
                entries.Add(read(entry, groupPath));
            }
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectAt(child, ChildPath(groupPath, child.Name), entryPath, entries, bin, read);
            }
        }
    }

    private static void CollectUsernames(PwGroup group, string groupPath, Dictionary<string, int> uses, PwGroup? bin)
    {
        if (ReservedGroups.IsReserved(groupPath))
        {
            return;
        }

        foreach (PwEntry entry in group.Entries)
        {
            if (ReadField(entry, PwDefs.UserNameField).Trim() is { Length: > 0 } username)
            {
                uses[username] = uses.GetValueOrDefault(username) + 1;
            }
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectUsernames(child, ChildPath(groupPath, child.Name), uses, bin);
            }
        }
    }

    private static void CollectIconSites(PwGroup group, string groupPath, HashSet<string> sites, PwGroup? bin)
    {
        if (ReservedGroups.IsReserved(groupPath))
        {
            return;
        }

        foreach (PwEntry entry in group.Entries)
        {
            if (ReadField(entry, PwDefs.UrlField) is { Length: > 0 } address && Web.IconSite.Of(address) is { } asked)
            {
                sites.Add(asked.Site);
            }
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectIconSites(child, ChildPath(groupPath, child.Name), sites, bin);
            }
        }
    }

    /// <summary>Whether a person copied from the entry since its last change: an access in a later second than its modification.</summary>
    /// <remarks>
    /// Not the usage count alone: KeePass 2 and keypaste 1.0.0 counted every edit as a use and set the access time to the edit's, and
    /// importers set it to the last change, so only an access after the last change is a copy. The count then breaks ties.
    /// </remarks>
    private static bool IsUsed(PwEntry entry) =>
        entry.UsageCount > 0 && Second(entry.LastAccessTime) > Second(entry.LastModificationTime);

    private static PersonUse? UseOf(PwEntry entry) =>
        IsUsed(entry) ? new PersonUse(new DateTimeOffset(DateTime.SpecifyKind(entry.LastAccessTime, DateTimeKind.Utc)), entry.UsageCount) : null;

    private void CollectListing(PwGroup group, string groupPath, List<ListedEntry> listed, PwGroup? bin, Dictionary<string, IReadOnlySet<string>> marks)
    {
        foreach (PwEntry entry in group.Entries)
        {
            listed.Add(Listed(entry, new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)) { Handle = EntryHandle.OfUuid(entry.Uuid.ToHexString()) }, marks));
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectListing(child, ChildPath(groupPath, child.Name), listed, bin, marks);
            }
        }
    }

    private void CollectIndex(PwGroup group, string groupPath, List<IndexedEntry> indexed, PwGroup? bin, Func<EntryName, string, bool> shows, Dictionary<string, IReadOnlySet<string>> marks)
    {
        if (ReservedGroups.IsReserved(groupPath))
        {
            return;
        }

        foreach (PwEntry entry in group.Entries)
        {
            var name = new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() };
            var username = shows(name, "username") ? ReadField(entry, PwDefs.UserNameField) : string.Empty;
            var origin = OriginOf(ReadField(entry, PwDefs.UrlField))
                ?? (entry.Strings.Get(IndexedEntry.HostField) is { } host && shows(name, IndexedEntry.HostField) ? OriginOf(Uncached(host)) : null);

            indexed.Add(new IndexedEntry(Listed(entry, name, marks), KindOf(entry), origin, username.Length > 0 ? username : null)
            {
                References = ReferencesOf(entry, field => shows(name, field)),
            });
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectIndex(child, ChildPath(groupPath, child.Name), indexed, bin, shows, marks);
            }
        }
    }

    /// <summary>The items each live item's fields reference, by the item's own UUID, those a KeePass app could find by a reference's text included; items referencing none are left out.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> ReadReferences()
    {
        Dictionary<string, IReadOnlyList<string>> held = new(StringComparer.OrdinalIgnoreCase);
        List<PwEntry> live = [];
        Collect(_database.RootGroup, Bin());

        foreach (var entry in live)
        {
            if (ReferencesOf(entry).Union(ItemReferencesOf(entry), StringComparer.OrdinalIgnoreCase).Union(TextReferencesOf(entry, live), StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } references)
            {
                held[entry.Uuid.ToHexString()] = references;
            }
        }

        return held;

        void Collect(PwGroup group, PwGroup? bin)
        {
            live.AddRange(group.Entries);

            foreach (PwGroup child in group.Groups)
            {
                if (!ReferenceEquals(child, bin))
                {
                    Collect(child, bin);
                }
            }
        }
    }

    /// <summary>The items an entry's <c>kp:///</c> fields name, by UUID; only a value that is such a reference is kept as text.</summary>
    private static List<string> ItemReferencesOf(PwEntry entry)
    {
        List<string> uuids = [];

        foreach (var field in entry.Strings)
        {
            char[] chars = field.Value.ReadChars();

            try
            {
                if (chars.AsSpan().StartsWith($"{KpReferences.Scheme}/", StringComparison.Ordinal)
                    && FieldReferences.TryTarget(new string(chars), out var target))
                {
                    uuids.Add(target.Item);
                }
            }
            finally
            {
                Array.Clear(chars);
            }
        }

        return uuids;
    }

    /// <summary>The other items a KeePass app could find by the text of an entry's references, each value read and cleared in place, never kept.</summary>
    private static List<string> TextReferencesOf(PwEntry entry, List<PwEntry> live)
    {
        List<string> uuids = [];

        foreach (var field in entry.Strings)
        {
            char[] chars = field.Value.ReadChars();

            try
            {
                foreach (var (searched, text) in FieldReferences.TextSearches(chars))
                {
                    uuids.AddRange(live.Where(other => !ReferenceEquals(other, entry) && MayFind(other, searched, chars.AsSpan(text))).Select(other => other.Uuid.ToHexString()));
                }
            }
            finally
            {
                Array.Clear(chars);
            }
        }

        return uuids;
    }

    private static bool MayFind(PwEntry entry, char searched, ReadOnlySpan<char> text)
    {
        foreach (var field in entry.Strings)
        {
            var isSearched = searched switch
            {
                'T' or 't' => field.Key == PwDefs.TitleField,
                'U' or 'u' => field.Key == PwDefs.UserNameField,
                'P' or 'p' => field.Key == PwDefs.PasswordField,
                'A' or 'a' => field.Key == PwDefs.UrlField,
                'N' or 'n' => field.Key == PwDefs.NotesField,
                _ => !PwDefs.IsStandardField(field.Key),
            };

            if (!isSearched)
            {
                continue;
            }

            char[] held = field.Value.ReadChars();

            try
            {
                if (FieldReferences.MayFind(held, text))
                {
                    return true;
                }
            }
            finally
            {
                Array.Clear(held);
            }
        }

        return false;
    }

    /// <summary>The other items an entry's fields reference by UUID, each value read and cleared in place, never kept.</summary>
    private static List<string> ReferencesOf(PwEntry entry, Func<string, bool>? isRead = null)
    {
        HashSet<string> uuids = new(StringComparer.Ordinal);

        foreach (var field in entry.Strings)
        {
            if (isRead is not null && (Requested(field.Key) is not { } name || !isRead(name)))
            {
                continue;
            }

            char[] chars = field.Value.ReadChars();

            try
            {
                FieldReferences.Collect(chars, uuids);
            }
            finally
            {
                Array.Clear(chars);
            }
        }

        uuids.Remove(entry.Uuid.ToHexString());
        return [.. uuids.Order(StringComparer.Ordinal)];
    }

    /// <summary>The field types this computer knows fields by, which <see cref="TypesOf(PwEntry, string, Dictionary{string, IReadOnlySet{string}})"/> decides by; null decides by the stored type alone.</summary>
    internal Func<string?, string, FieldType, FieldType>? Effective { get; set; }

    /// <summary>The type that decides each of an entry's custom fields, read without reading a typed field's value: never looser than what this computer recorded.</summary>
    /// <remarks>keypaste's own records, in its reserved groups, are never released, so they are decided as stored and never seen.</remarks>
    private Dictionary<string, FieldType> TypesOf(PwEntry entry, string groupPath, Dictionary<string, IReadOnlySet<string>>? marks = null) => TypesOf(entry, groupPath, ShownFieldsOf(entry, entry, ProjectValuesOf(entry, marks)));

    private Dictionary<string, FieldType> TypesOf(PwEntry entry, string groupPath, List<EntryField> shown)
    {
        var kind = KindOf(entry);
        var item = entry.Uuid.ToHexString();
        return shown.ToDictionary(
            field => field.Name,
            field => Effective is { } effective && !ReservedGroups.IsReserved(groupPath)
                ? effective(item, field.Name, FieldTypes.OfCustom(field.Name, kind, TypeOrShape(entry, field), field.IsProtected))
                : FieldTypes.OfCustom(field.Name, kind, TypeOrShape(entry, field), field.IsProtected),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// A field's stored type, or, for one another program added since keypaste last typed the vault's fields, the type its value alone proves
    /// when that is one never released as stored, such as a one-time code's address: a command reads a vault without typing its fields first.
    /// </summary>
    private static FieldType? TypeOrShape(PwEntry entry, EntryField field) =>
        field.Type ?? (Held(entry.Strings.Get(field.Name)!) is var held
            && held.Meets(value => FieldTypeGuesser.MayProveUnstored(field.Name, value))
            && FieldTypeGuesser.Guess(field.Name, held.Text(), isProtected: true) is (FieldType.OneTimeCode or FieldType.PrivateKey) and var proved ? proved : null);

    /// <summary>One custom field's type as <see cref="TypeOrShape"/> reads it, or null for no such entry, no such field or none.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal FieldType? ReadTypeOrShape(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && FieldsOf(found.Entry).Find(held => string.Equals(held.Name, field, StringComparison.Ordinal)) is { } held
            ? TypeOrShape(found.Entry, held)
            : null;
    }

    /// <summary>Every live field's type, seen once so this computer records it (<see cref="TypeLedger"/>).</summary>
    internal void SeeEveryType()
    {
        CountWholeRead();
        SeeTypes(_database.RootGroup, string.Empty, Bin(), new(StringComparer.Ordinal));
    }

    // keypaste's own records are never released, so their fields are not seen, and seeing a record keypaste just wrote never asks for a save.
    private void SeeTypes(PwGroup group, string groupPath, PwGroup? bin, Dictionary<string, IReadOnlySet<string>> marks)
    {
        if (ReservedGroups.IsReserved(groupPath) || ReferenceEquals(group, bin))
        {
            return;
        }

        foreach (PwEntry entry in group.Entries)
        {
            _ = TypesOf(entry, groupPath, marks);
        }

        foreach (PwGroup child in group.Groups)
        {
            SeeTypes(child, ChildPath(groupPath, child.Name), bin, marks);
        }
    }

    private ListedEntry Listed(PwEntry entry, EntryName name, Dictionary<string, IReadOnlySet<string>> marks)
    {
        var types = TypesOf(entry, name.GroupPath, marks);

        IEnumerable<string> Custom(bool isEmpty) => entry.Strings.Where(field => field.Value.IsEmpty == isEmpty).Select(field => field.Key)
            .Where(key => !PwDefs.IsStandardField(key) && CredentialFields.IsAgentCustom(key) && (!types.TryGetValue(key, out var type) || type is not (FieldType.File or FieldType.Reference)))
            .Order(StringComparer.Ordinal);

        // Emptiness is read from the length KeePassLib keeps, so no value is decrypted; a private key and a passkey are named as any other field, for who may see them to be decided by their type.
        List<string> fields =
        [
            .. _standardFields.Where(field => entry.Strings.Get(field.Value) is { IsEmpty: false }).Select(field => field.Key),
            .. MayHoldTotp(entry) ? [CredentialFields.Totp] : Array.Empty<string>(),
            .. Custom(isEmpty: false),
        ];

        return new ListedEntry(name, fields, [.. TagsOf(entry).Where(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member)])
        {
            Types = types,
            WithoutValue = [.. Custom(isEmpty: true)],
            Expires = ExpiryOf(entry),
            Item = entry.Uuid.ToHexString(),
        };
    }

    private void CollectEnvEntries(PwGroup group, string groupPath, List<EnvEntry> found, PwGroup? bin, bool fileContents, IReadOnlyCollection<string>? projects, IReadOnlyCollection<string>? keys, Dictionary<string, IReadOnlySet<string>> marks, Func<bool> goesOn)
    {
        foreach (PwEntry entry in group.Entries)
        {
            if (!goesOn())
            {
                return;
            }

            if (keys?.Any(key => entry.Strings.Exists(key) || entry.Binaries.Get(key) is not null) == false)
            {
                continue;
            }

            if (projects is not null && !ProjectsOf(entry).Exists(projects.Contains))
            {
                continue;
            }

            List<string> tags = TagsOf(entry);
            List<EntryField> shown = ShownFieldsOf(entry, entry, ProjectValuesOf(entry, marks));
            List<string> variables = [];
            List<string> plain = [];
            IReadOnlySet<string> hidden = new HashSet<string>(StringComparer.Ordinal);
            List<string> names = [];
            List<string> laidOut = [];
            List<EnvAttachment> files = [];

            List<ProjectTag> members = [.. tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member)];

            if (members.Count > 0)
            {
                // A lower-case variable counts on the item titled with it; which project's it is is EnvResolution's to say.
                string title = entry.Strings.ReadSafe(PwDefs.TitleField);
                variables.AddRange(VariableFieldsOf(entry, title).Select(field => field.Key).Order(StringComparer.Ordinal));
                names.AddRange(FieldNamesOf(entry));
                (plain, hidden) = PlainFieldsOf(entry, shown);
                laidOut.AddRange(LaidOutFieldsOf(entry));
                files.AddRange(VariableFilesOf(entry, title)
                    .OrderBy(file => file.Key, StringComparer.Ordinal)
                    .Select(file => Attached(file.Key, file.Value, fileContents)));
            }

            found.Add(new EnvEntry(new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)), tags, HeldBy(entry))
            {
                Uuid = entry.Uuid.ToHexString(),
                Kind = KindOf(entry),
                Expires = ExpiryOf(entry),
                Variables = variables,
                GroupNames = NamesOf(group),
                FieldNames = names,
                PlainFields = plain,
                HiddenPlainFields = hidden,
                Address = members.Count > 0 ? AddressOf(entry) : null,
                LaidOutFields = laidOut,
                FieldTypes = TypesOf(entry, groupPath, shown),
                References = members.Count > 0 ? FollowedOf(entry) : new Dictionary<string, FollowedReference>(StringComparer.Ordinal),
                Files = files,
                NotSecret = members.Count == 0 ? new HashSet<string>(StringComparer.Ordinal) : shown.Where(field => !field.IsProtected).Select(field => field.Name).ToHashSet(StringComparer.Ordinal),
            });
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectEnvEntries(child, ChildPath(groupPath, child.Name), found, bin, fileContents, projects, keys, marks, goesOn);
            }
        }
    }

    /// <summary>An attachment as project resolution reads it, its content held only when it is one keypaste serves.</summary>
    private static EnvAttachment Attached(string name, ProtectedBinary content, bool read) =>
        new(name, content.Length, !read || content.Length is 0 or > EntryAttachment.MaximumSize ? HeldValue.Empty : new HeldValue(() => Base64Of(content), isEmpty: false));

    private static char[] Base64Of(ProtectedBinary content)
    {
        var bytes = content.ReadData();

        try
        {
            var base64 = new char[(bytes.Length + 2) / 3 * 4];
            Convert.ToBase64CharArray(bytes, 0, bytes.Length, base64, 0);
            return base64;
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    private void CollectMatches(
        PwGroup group,
        string groupPath,
        SearchText query,
        IReadOnlyList<SmartCondition> filters,
        DateTimeOffset now,
        TimeZoneInfo zone,
        long? shownAt,
        List<EntryMatch> matches,
        PwGroup? bin,
        Dictionary<string, IReadOnlySet<string>> marks)
    {
        // keypaste's own records are never compared by what they hold.
        if (shownAt is not null && ReservedGroups.IsReserved(groupPath))
        {
            return;
        }

        foreach (PwEntry entry in group.Entries)
        {
            var name = new EntryName(groupPath, ReadField(entry, PwDefs.TitleField));
            var uuid = entry.Uuid.ToHexString();

            if (filters.Count > 0 && SmartItemOf(entry, name with { Uuid = uuid }, marks) is var item && !filters.All(filter => SmartGroups.Meets(filter, item, now, zone)))
            {
                continue;
            }

            if (query.IsBlank)
            {
                matches.Add(new EntryMatch(name, MatchedFields.None) { Uuid = uuid });
                continue;
            }

            var url = ReadField(entry, PwDefs.UrlField);
            var names = SearchMatcher.PeopleNames(name, ReadField(entry, PwDefs.UserNameField), url, TagsOf(entry));

            var hit = shownAt is { } changes ? SearchMatcher.Match(query, names, () => ShownNamesOf(entry, changes, marks)) : SearchMatcher.Match(query, names);

            if (EntryMatch.Of(name, uuid, hit, url) is { } match)
            {
                matches.Add(match);
            }
        }

        foreach (PwGroup child in group.Groups)
        {
            if (ReferenceEquals(child, bin))
            {
                continue;
            }

            CollectMatches(child, ChildPath(groupPath, child.Name), query, filters, now, zone, shownAt, matches, bin, marks);
        }
    }

    private void CollectSmartItems(PwGroup group, string groupPath, long? shownAt, List<SmartItem> items, PwGroup? bin, Dictionary<string, IReadOnlySet<string>> marks)
    {
        if (ReservedGroups.IsReserved(groupPath))
        {
            return;
        }

        foreach (PwEntry entry in group.Entries)
        {
            var item = SmartItemOf(entry, new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() }, marks);
            items.Add(shownAt is { } changes ? item with { Shown = ShownNamesOf(entry, changes, marks) } : item);
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectSmartItems(child, ChildPath(groupPath, child.Name), shownAt, items, bin, marks);
            }
        }
    }

    /// <summary>An entry as a smart group's conditions read it: its names, kind, field names, dates and whether it holds an attachment; no value is read.</summary>
    private SmartItem SmartItemOf(PwEntry entry, EntryName name, Dictionary<string, IReadOnlySet<string>> marks) =>
        new(
            name,
            SmartGroups.KindName(KindOf(entry)),
            TagsOf(entry),
            ReadField(entry, PwDefs.UrlField),
            Listed(entry, name, marks).Fields,
            entry.Expires ? new DateTimeOffset(TimeUtil.ToUtc(entry.ExpiryTime, true)) : null)
        {
            Username = ReadField(entry, PwDefs.UserNameField),
            Modified = new DateTimeOffset(DateTime.SpecifyKind(entry.LastModificationTime, DateTimeKind.Utc)),
            HasAttachment = entry.Binaries.UCount > 0,
        };

    private static void CollectGroups(PwGroup group, string groupPath, List<string> paths, PwGroup? bin)
    {
        foreach (PwGroup child in group.Groups)
        {
            if (ReferenceEquals(child, bin))
            {
                continue;
            }

            string childPath = ChildPath(groupPath, child.Name);
            paths.Add(childPath);
            CollectGroups(child, childPath, paths, bin);
        }
    }

    private static VaultEntry Read(PwEntry entry, string groupPath)
    {
        return new VaultEntry
        {
            Title = ReadField(entry, PwDefs.TitleField),
            Username = ReadField(entry, PwDefs.UserNameField),
            Password = ReadField(entry, PwDefs.PasswordField),
            Url = ReadField(entry, PwDefs.UrlField),
            Notes = ReadField(entry, PwDefs.NotesField),
            GroupPath = groupPath,
            Expires = ExpiryOf(entry),
            Uuid = entry.Uuid.ToHexString(),
            Kind = KindOf(entry),
        };
    }

    private static DateTimeOffset? ExpiryOf(PwEntry entry) =>
        entry.Expires ? new DateTimeOffset(TimeUtil.ToUtc(entry.ExpiryTime, true)) : null;
}
