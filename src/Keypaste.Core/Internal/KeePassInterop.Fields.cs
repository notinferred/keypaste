extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Utility;
using Keypaste.Core.Recommendations;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // The standard fields an agent may ask for, under the names it uses, in CredentialFields.All order.
    private static readonly KeyValuePair<string, string>[] _standardFields =
    [
        new("password", PwDefs.PasswordField),
        new("username", PwDefs.UserNameField),
        new("url", PwDefs.UrlField),
        new("notes", PwDefs.NotesField),
    ];

    /// <summary>The custom fields of the one entry with this name, by name, flag and stored type in its order, or null when there is no such entry.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<EntryField>? ReadFields(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? ShownFieldsOf(found.Entry, found.Entry) : null;
    }

    /// <summary>KeePass keeps the empty flag even on protected strings. Omitted standard fields read as empty.</summary>
    internal bool IsFieldEmpty(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && (found.Entry.Strings.Get(field)?.IsEmpty ?? PwDefs.IsStandardField(field));
    }

    /// <summary>One custom field's value, or null when there is no such entry or no such field.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal string? ReadCustomField(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && !PwDefs.IsStandardField(field)
            && found.Entry.Strings.Get(field) is { } value
            ? Uncached(value)
            : null;
    }

    /// <summary>The values of the one entry's custom fields whose names <paramref name="include"/> accepts, or null when there is no such entry.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal Dictionary<string, string>? ReadCustomFields(EntryName name, Func<string, bool> include)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found
            ? found.Entry.Strings
                .Where(field => !PwDefs.IsStandardField(field.Key) && include(field.Key))
                .ToDictionary(field => field.Key, field => Uncached(field.Value), StringComparer.Ordinal)
            : null;
    }

    /// <summary>The names of the one entry's other fields, standard or custom, whose value holds a <c>{S:…}</c> naming <paramref name="field"/>, in ordinal order; null when there is no such entry.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<string>? FieldsNaming(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        return
        [
            .. found.Entry.Strings
                .Where(other => !string.Equals(other.Key, field, StringComparison.Ordinal)
                    && KeePassPlaceholders.Names(Uncached(other.Value), field))
                .Select(other => other.Key)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// For each custom field <paramref name="include"/> accepts whose value holds a KeePass placeholder, on the one entry
    /// with this name or on one of its revisions, what it fills in or the first placeholder that refuses it, judged by
    /// name as a terminal edit's new value is; in ordinal order of name, or null when there is no such entry or revision.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="revision">A position in <see cref="ReadHistory"/>'s order to judge that revision's fields, or null for the entry's own.</param>
    /// <param name="include">Which custom fields are judged.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal IReadOnlyList<KeyValuePair<string, PlantedPlaceholders>>? ReadPlantedPlaceholders(EntryName name, int? revision, Func<string, bool> include)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        PwEntry entry = found.Entry;

        if (revision is { } index)
        {
            uint[] order = HistoryNewestFirst(found.Entry);

            if (index < 0 || index >= order.Length)
            {
                return null;
            }

            entry = found.Entry.History.GetAt(order[index]);
        }

        List<EntryField> held = [.. ShownFieldsOf(entry, found.Entry).Select(field => new EntryField(field.Name, field.IsProtected, IsReadOnly: false) { FillsThoughHidden = field.FillsThoughHidden })];
        List<KeyValuePair<string, PlantedPlaceholders>> planted = [];

        foreach (var field in entry.Strings
            .Where(field => !PwDefs.IsStandardField(field.Key) && include(field.Key))
            .OrderBy(field => field.Key, StringComparer.Ordinal))
        {
            byte[] utf8 = field.Value.ReadUtf8();

            try
            {
                if (!utf8.AsSpan().Contains((byte)'{'))
                {
                    continue;
                }

                var judged = KeePassPlaceholders.Planted(Encoding.UTF8.GetString(utf8), held, field.Key);

                if (judged.Refused is not null || judged.Fills.Count > 0)
                {
                    planted.Add(KeyValuePair.Create(field.Key, judged));
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(utf8);
            }
        }

        return planted;
    }

    /// <summary>Whether a field a TOTP is read from holds anything on the one entry with this name, judged by the length KeePassLib keeps so no value is decrypted.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool MayHoldTotp(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && MayHoldTotp(found.Entry);
    }

    private static bool MayHoldTotp(PwEntry entry) => Totp.TotpSpec.MayHold(field => entry.Strings.Get(field) is { IsEmpty: false });

    /// <summary>
    /// The Auto-Type settings of the one entry with this name and of each group above it, as KeePass 2 and KeePassXC
    /// keep them, with whether its username and password hold anything, judged by length so no value is read; or null
    /// when there is no such entry.
    /// </summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal AutoType.AutoTypeSettings? ReadAutoType(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        PwEntry entry = found.Entry;
        List<AutoType.GroupAutoType> groups = [];

        for (PwGroup? group = found.Group; group is not null; group = group.ParentGroup)
        {
            groups.Add(new AutoType.GroupAutoType(group.EnableAutoType, group.DefaultAutoTypeSequence));
        }

        return new AutoType.AutoTypeSettings(
            entry.AutoType.Enabled,
            entry.AutoType.ObfuscationOptions != KeePass::KeePassLib.Collections.AutoTypeObfuscationOptions.None,
            entry.AutoType.DefaultSequence,
            [.. entry.AutoType.Associations.Select(association => new AutoType.AutoTypeAssociation(association.WindowName, association.Sequence))],
            groups,
            entry.Strings.Get(PwDefs.UserNameField) is { IsEmpty: false },
            entry.Strings.Get(PwDefs.PasswordField) is { IsEmpty: false },
            entry.Expires ? new DateTimeOffset(TimeUtil.ToUtc(entry.ExpiryTime, true)) : null);
    }

    /// <summary>Whether the one entry with this name has a field of this name, standard or custom, matched exactly.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool HasField(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && (PwDefs.IsStandardField(field) || found.Entry.Strings.Exists(field));
    }

    /// <summary>
    /// One field's stored value on the one entry with this name, standard or custom, matched exactly, and left protected in
    /// the open database; a standard field the entry does not hold is empty. Null when there is no such entry or custom field.
    /// </summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal string? ReadStoredField(EntryName name, string field) => ReadHeldField(name, field)?.Text();

    /// <summary>One field's value as <see cref="ReadStoredField"/> finds it, made text only where it is used.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal HeldValue? ReadHeldField(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        return found.Entry.Strings.Get(field) is { } value ? Held(value)
            : PwDefs.IsStandardField(field) ? HeldValue.Empty
            : null;
    }

    /// <summary>One field's stored value as <see cref="ReadStoredField"/> reads it, named as a request names it.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal string? ReadRequestedField(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? ValueOf(found.Entry, field)?.Text() : null;
    }

    private static HeldValue Held(ProtectedString value) => new(value.ReadChars, value.IsEmpty);

    /// <summary>Each of an entry's values by its KeePass name, as the entry holds them now: another value put in its place later doesn't change them.</summary>
    private static Dictionary<string, HeldValue> HeldBy(PwEntry entry) => entry.Strings.ToDictionary(field => field.Key, field => Held(field.Value), StringComparer.Ordinal);

    /// <summary>A copy of the value that leaves it protected in the open database, where <see cref="ProtectedString.ReadString"/> would keep the plaintext for as long as the database stays open.</summary>
    private static string Uncached(ProtectedString value) => Held(value).Text();

    /// <summary>What a placeholder in a value of the one entry with this name may fill in from, or null when there is no such entry.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="follow">
    /// Whether a field whose whole value is a reference fills in its source's value: only where the person themselves takes the value, since
    /// an agent's request or a run is decided by the item it names and would otherwise reach another item unchecked.
    /// </param>
    /// <param name="draftField">The field being edited, if any. A reference may not lead back to its saved value.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal PlaceholderFields? ReadPlaceholderFields(EntryName name, bool follow = false, string? draftField = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found ? PlaceholderFieldsOf(found.Entry, PathOf(found.Group)!, follow, draftField) : null;
    }

    /// <summary>
    /// What a placeholder in a value of the revision at this position in <see cref="ReadHistory"/>'s order
    /// may fill in from, or null when there is no such entry or revision.
    /// </summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal PlaceholderFields? ReadPlaceholderFields(EntryName name, int revision)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return null;
        }

        uint[] order = HistoryNewestFirst(found.Entry);

        return revision >= 0 && revision < order.Length
            ? PlaceholderFieldsOf(found.Entry.History.GetAt(order[revision]), PathOf(found.Group)!, item: found.Entry)
            : null;
    }

    /// <summary>
    /// Whether the revision at this position in <see cref="ReadHistory"/>'s order holds exactly this password; false
    /// when there is no such entry or revision. The revision's copy is zeroed before this returns.
    /// </summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool RevisionHoldsPassword(EntryName name, int revision, string password)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return false;
        }

        uint[] order = HistoryNewestFirst(found.Entry);

        if (revision < 0 || revision >= order.Length)
        {
            return false;
        }

        char[] held = found.Entry.History.GetAt(order[revision]).Strings.GetSafe(PwDefs.PasswordField).ReadChars();

        try
        {
            return held.AsSpan().SequenceEqual(password.AsSpan());
        }
        finally
        {
            Array.Clear(held);
        }
    }

    /// <summary>Applies every write to one entry as one edit with one history revision.</summary>
    /// <returns>0 when there is no such entry, otherwise 1.</returns>
    /// <remarks>The caller has checked the names; a write that keeps a value names a field that exists.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name, or a write keeps the value of a field the entry does not have. Nothing is changed.</exception>
    internal int SetFields(EntryName name, IReadOnlyList<FieldWrite> writes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return 0;
        }

        PwEntry entry = found.Entry;

        if (writes.FirstOrDefault(write => write.Value is null && !entry.Strings.Exists(write.Name)) is { } missing)
        {
            throw new VaultException($"'{name.Title}' has no field '{missing.Name}'.");
        }

        ApplyWrites(entry, writes, ownRevision: true);
        MarkEdited(entry);
        return 1;
    }

    /// <summary>Stores each write's value, protection and type on an entry, once every value is known to fit the file.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="writes">The writes.</param>
    /// <param name="ownRevision">Whether the entry as it was is kept in its history first.</param>
    /// <exception cref="VaultException">The file can't hold a value. Nothing is changed.</exception>
    private void ApplyWrites(PwEntry entry, IReadOnlyList<FieldWrite> writes, bool ownRevision)
    {
        List<EntryField> before = FieldsOf(entry);
        Dictionary<string, (FieldType Type, bool Protect, bool Guessed)> decided = new(StringComparer.Ordinal);
        List<(string Name, ProtectedString Value)> written = [];

        foreach (FieldWrite write in writes)
        {
            if (before.Find(field => string.Equals(field.Name, write.Name, StringComparison.Ordinal)) is { } field && Redecide(entry, field, write.Name, write.Value, write.Protect) is { } anew)
            {
                decided[write.Name] = anew;
            }

            ProtectedString? existing = entry.Strings.Get(write.Name);
            bool protect = decided.TryGetValue(write.Name, out var given) ? given.Protect : write.Protect ?? existing?.IsProtected ?? FieldWrite.ProtectsNew(write.Type);
            written.Add((write.Name, new ProtectedString(protect, write.Value ?? Uncached(existing!))));
            RefuseUnstorable(write.Name, written[^1].Value);
        }

        if (ownRevision)
        {
            KeepRevision(entry);
        }

        foreach (var (field, anew) in decided)
        {
            Ledger?.Redecided(entry.Uuid.ToHexString(), field, anew.Type);
        }

        foreach (var (field, value) in written)
        {
            entry.Strings.Set(field, value);
        }

        // A field the person typed keeps its type whatever keypaste writes, a guess is decided anew, and a new field keeps the type its write gives.
        List<LayoutField> added = [.. writes.Where(write => write.Type is not null && !before.Exists(field => string.Equals(field.Name, write.Name, StringComparison.Ordinal))).Select(LayoutOf)];

        if (added.Count > 0 || before.Exists(field => field.Type is not null))
        {
            StoreLayout(entry, [.. before.Select(field => decided.TryGetValue(field.Name, out var anew) ? new LayoutField(field.Name, anew.Type, anew.Guessed) : LayoutOf(field)), .. added]);
        }
    }

    /// <summary>
    /// Sets or removes the one entry's TOTP as KeePassXC 2.8's <c>Entry::setTotp</c> does, as one edit with one history
    /// revision: its <c>otp</c>, <c>TOTP Seed</c> and <c>TOTP Settings</c> go, and a URI given is kept as a protected <c>otp</c>.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="uri">The <c>otpauth://totp/</c> URI the caller has checked, or null to remove the TOTP.</param>
    /// <returns>0 when there is no such entry, or nothing to remove; otherwise 1.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int SetTotp(EntryName name, string? uri)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return 0;
        }

        PwEntry entry = found.Entry;
        string[] held = [.. CredentialFields.SeedFieldNames.Where(entry.Strings.Exists)];

        if (uri is null && held.Length == 0)
        {
            return 0;
        }

        KeepRevision(entry);

        foreach (string field in held)
        {
            entry.Strings.Remove(field);
        }

        if (uri is not null)
        {
            entry.Strings.Set(CredentialFields.OtpField, new ProtectedString(true, uri));
        }

        MarkEdited(entry);
        return 1;
    }

    /// <summary>Removes one custom field as an edit with one history revision.</summary>
    /// <returns>0 when there is no such entry or field, otherwise 1.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int RemoveField(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || !found.Entry.Strings.Exists(field))
        {
            return 0;
        }

        KeepRevision(found.Entry);
        found.Entry.Strings.Remove(field);
        MarkEdited(found.Entry);
        return 1;
    }

    /// <summary>Applies one edit of an item, its title, standard fields, custom fields and tags, as one revision.</summary>
    /// <returns>What happened; every refusal comes before the change, so nothing is changed then.</returns>
    /// <remarks>The caller has checked each field's names and each added tag.</remarks>
    /// <exception cref="VaultException">A field the edit names is no longer on the item, a new or renamed field takes another's name in any case, or more than one entry answers to that name.</exception>
    internal ItemEditResult EditItem(EntryName name, ItemEdit edit)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return new ItemEditResult(ItemEditOutcome.NothingMatched);
        }

        PwEntry entry = found.Entry;
        string title = ReadField(entry, PwDefs.TitleField);
        bool renames = edit.Title is { } newTitle && !string.Equals(newTitle, title, StringComparison.Ordinal);
        EntryName after = renames ? new EntryName(PathOf(found.Group)!, edit.Title!) { Uuid = name.Uuid } : name;

        if (renames && RelocationRefusal(name, after) is { } refusal)
        {
            return new ItemEditResult(ItemEditOutcome.TitleRefused, TitleRefusal: refusal);
        }

        if (edit.Fields.FirstOrDefault(field => field.From is { } from && !entry.Strings.Exists(from)) is { From: { } gone })
        {
            throw new VaultException($"{EntryNameSanitizer.Sanitize(gone).Text} is no longer on this item. Cancel, then edit the item again.");
        }

        RefuseTakenFieldNames(entry, title, edit.Fields);

        List<EntryField> before = FieldsOf(entry);
        ItemEdit asked = edit;
        edit = WithRedecided(entry, before, edit);
        List<LayoutField> layout = LayoutAfter(entry, before, edit);
        HiddenNotes hidden = HiddenNotesAfter(entry, edit);
        FormerNames former = FormerNamesOf(entry);
        var records = RecordsBefore(entry, edit);

        if (!renames && !ChangesAnything(entry, edit) && SameLayout(before, layout))
        {
            return new ItemEditResult(ItemEditOutcome.Unchanged, name);
        }

        foreach (var (field, value) in StandardValues(edit))
        {
            RefuseUnstorable(field, new ProtectedString(false, value));
        }

        // Every value a field keeps is read before any name leaves, so two fields can trade names.
        List<(string Name, ProtectedString Value)> written = [];

        foreach (FieldEdit field in edit.Fields.Where(field => field.To is not null))
        {
            ProtectedString? existing = field.From is null ? null : entry.Strings.Get(field.From);
            bool protect = field.Protect ?? existing?.IsProtected ?? true;
            written.Add((field.To!, field.Value is null && existing is not null ? existing.WithProtection(protect) : new ProtectedString(protect, field.Value ?? string.Empty)));
            RefuseUnstorable(field.To!, written[^1].Value);
        }

        var identified = Identify(entry);
        KeepRevision(entry);

        if (renames)
        {
            KeepProtection(entry, PwDefs.TitleField, edit.Title!);
        }

        foreach (var (field, value) in StandardValues(edit))
        {
            KeepProtection(entry, field, value);
        }

        foreach (FieldEdit field in edit.Fields.Where(field => field.From is not null))
        {
            entry.Strings.Remove(field.From!);
        }

        foreach (var (key, value) in written)
        {
            entry.Strings.Set(key, value);
        }

        StoreLayout(entry, layout, records);
        KeepFormerNames(entry, former, RenamesOf(edit));
        Follow(entry, asked, edit);
        WriteHiddenNotes(entry, hidden);

        foreach (string tag in edit.AddedTags)
        {
            AddTagTo(entry, tag);
        }

        foreach (string tag in edit.RemovedTags)
        {
            RemoveTagFrom(entry, tag);
        }

        FollowTags(entry, identified);

        if (edit.AddressFollowsFields is { } follows)
        {
            MarkAddress(entry, follows);
        }

        if (edit.Expires is { } expires)
        {
            entry.Expires = expires.At is not null;
            entry.ExpiryTime = expires.At?.UtcDateTime ?? entry.ExpiryTime;
        }

        MarkEdited(entry);
        return new ItemEditResult(ItemEditOutcome.Edited, after);
    }

    // Case counts as taken, because a project refuses two variables that differ only in case.
    private static void RefuseTakenFieldNames(PwEntry entry, string title, IReadOnlyList<FieldEdit> fields)
    {
        HashSet<string> leaving = new(fields.Where(field => field.From is not null && !string.Equals(field.From, field.To, StringComparison.Ordinal)).Select(field => field.From!), StringComparer.Ordinal);
        List<string> taken = [.. entry.Strings.Select(pair => pair.Key).Where(key => !leaving.Contains(key))];

        foreach (FieldEdit field in fields.Where(field => field.To is not null && !string.Equals(field.From, field.To, StringComparison.Ordinal)))
        {
            if (taken.Any(other => string.Equals(other, field.To, StringComparison.OrdinalIgnoreCase)))
            {
                throw new VaultException($"'{title}' already has a field called {EntryNameSanitizer.Sanitize(field.To!).Text}. Choose another name.");
            }

            taken.Add(field.To!);
        }
    }

    private static bool ChangesAnything(PwEntry entry, ItemEdit edit) =>
        StandardValues(edit).Any(pair => !string.Equals(ReadField(entry, pair.Field), pair.Value, StringComparison.Ordinal))
        || edit.Fields.Any(field => ChangesField(entry, field))
        || edit.AddedTags.Any(tag => !HasTag(entry, tag))
        || edit.RemovedTags.Any(tag => HasTag(entry, tag))
        || (edit.AddressFollowsFields is { } follows && !string.Equals(entry.CustomData.Get(_address), AddressMark(entry, follows), StringComparison.Ordinal))
        || (edit.Expires is { } expires && ChangesExpiry(entry, expires));

    // What leads a Database item's connection, with the fingerprint of the DATABASE_URL it was said of, so it says nothing of any other text.
    private const string _address = "keypaste.address";
    private const string _addressFollows = "fields ";
    private const string _addressKept = "kept ";

    private static string? AddressMark(PwEntry entry, bool follows) =>
        entry.Strings.Exists(DatabaseEngines.UrlField) ? (follows ? _addressFollows : _addressKept) + FingerprintOf(entry, DatabaseEngines.UrlField) : null;

    private static bool? AddressFollows(PwEntry entry, string? mark) =>
        mark is null ? null : mark == AddressMark(entry, follows: true) ? true : mark == AddressMark(entry, follows: false) ? false : null;

    private static void MarkAddress(PwEntry entry, bool follows) => SetAddressMark(entry, AddressMark(entry, follows));

    private static void SetAddressMark(PwEntry entry, string? mark)
    {
        if (mark is not null)
        {
            entry.CustomData.Set(_address, mark);
        }
        else
        {
            entry.CustomData.Remove(_address);
        }
    }

    // After a merge or a restore: only what was said of the address the entry holds now stays, whichever version said it.
    private static void KeepAddressMark(PwEntry entry, params PwEntry[] versions) =>
        SetAddressMark(entry, versions.Prepend(entry).Select(version => version.CustomData.Get(_address)).FirstOrDefault(mark => AddressFollows(entry, mark) is not null));

    /// <summary>Whether an item's DATABASE_URL follows its fields, or is kept as its text; null where nothing says, or it changed since.</summary>
    /// <param name="name">The item.</param>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal bool? AddressFollowsFields(EntryName name) => Locate(name) is { } found ? AddressFollows(found.Entry, found.Entry.CustomData.Get(_address)) : null;

    /// <summary>The DATABASE_URL text the fields stand for, with the other options its address needs; null for an entry whose address doesn't follow them.</summary>
    private static DatabaseTemplate? AddressOf(PwEntry entry) =>
        KindOf(entry) == ItemKind.Database && AddressFollows(entry, entry.CustomData.Get(_address)) == true
            ? new DatabaseTemplate(Held(entry.Strings.GetSafe(DatabaseEngines.UrlField)), entry.Strings.Exists(KindFieldNames.Options))
            : null;

    private static bool ChangesExpiry(PwEntry entry, ItemExpiry expires) =>
        expires.At is { } at ? !entry.Expires || entry.ExpiryTime != at.UtcDateTime : entry.Expires;

    private static bool ChangesField(PwEntry entry, FieldEdit field)
    {
        if (field.From is null || field.To is null || !string.Equals(field.From, field.To, StringComparison.Ordinal))
        {
            return true;
        }

        ProtectedString existing = entry.Strings.Get(field.From);

        return (field.Value is not null && !Held(existing).Is(field.Value))
            || (field.Protect is { } protect && protect != existing.IsProtected)
            || (field.ShowsNote && HiddenNotesOf(entry).Names.Contains(field.From));
    }

    private static IEnumerable<(string Field, string Value)> StandardValues(ItemEdit edit)
    {
        (string Field, string? Value)[] values =
        [
            (PwDefs.UserNameField, edit.Username),
            (PwDefs.PasswordField, edit.Password),
            (PwDefs.UrlField, edit.Url),
            (PwDefs.NotesField, edit.Notes),
        ];

        return values.Where(pair => pair.Value is not null).Select(pair => (pair.Field, pair.Value!));
    }

    // A changed standard field keeps the protection flag the file holds for it; a password the item never had is protected.
    private static void KeepProtection(PwEntry entry, string field, string value) =>
        entry.Strings.Set(field, new ProtectedString(entry.Strings.Get(field)?.IsProtected ?? string.Equals(field, PwDefs.PasswordField, StringComparison.Ordinal), value));

    /// <summary>Every live entry with notes, by the traversal <see cref="Collect"/> uses.</summary>
    internal IReadOnlyList<EntryNotes> ReadNotes(Func<bool> goesOn)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        List<EntryNotes> found = [];
        CollectNotes(_database.RootGroup, string.Empty, found, Bin(), goesOn);
        return found;
    }

    /// <summary>The one entry's identifier and notes, or null when there is no such entry.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal EntryNotes? ReadNotes(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found
            ? new EntryNotes(name, found.Entry.Uuid.ToHexString(), ReadField(found.Entry, PwDefs.NotesField))
            : null;
    }

    /// <summary>Writes protected fields, replaces the notes and adds a tag, when given, as one edit with one history revision.</summary>
    /// <returns>0 when there is no such entry, otherwise 1.</returns>
    /// <remarks>The caller has checked the names, the notes and the tag; the notes keep their protection flag.</remarks>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int MoveToFields(EntryName name, IReadOnlyList<FieldWrite> writes, string notes, string? tag)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return 0;
        }

        PwEntry entry = found.Entry;
        var before = Identify(entry);
        KeepRevision(entry);

        foreach (FieldWrite write in writes)
        {
            entry.Strings.Set(write.Name, new ProtectedString(true, write.Value!));
        }

        entry.Strings.Set(PwDefs.NotesField, new ProtectedString(entry.Strings.Get(PwDefs.NotesField)?.IsProtected ?? false, notes));

        if (tag is not null)
        {
            AddTagTo(entry, tag);
        }

        FollowTags(entry, before);
        MarkEdited(entry);
        return 1;
    }

    private static void SetField(PwEntry entry, string field, string value)
    {
        // Only the password is marked protected, matching KeePass's own default. The flag
        // controls in-memory protection and the KDBX inner-stream encryption of that field;
        // marking Title or URL protected would make the file open oddly in other KeePass
        // clients for no security gain.
        bool protect = string.Equals(field, PwDefs.PasswordField, StringComparison.Ordinal);
        entry.Strings.Set(field, new ProtectedString(protect, value));
    }

    private static void CollectNotes(PwGroup group, string groupPath, List<EntryNotes> found, PwGroup? bin, Func<bool> goesOn)
    {
        foreach (PwEntry entry in group.Entries)
        {
            if (!goesOn())
            {
                return;
            }

            if (ReadField(entry, PwDefs.NotesField) is { Length: > 0 } notes)
            {
                found.Add(new EntryNotes(new EntryName(groupPath, ReadField(entry, PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() }, entry.Uuid.ToHexString(), notes));
            }
        }

        foreach (PwGroup child in group.Groups)
        {
            if (!ReferenceEquals(child, bin))
            {
                CollectNotes(child, ChildPath(groupPath, child.Name), found, bin, goesOn);
            }
        }
    }

    private static string ReadField(PwEntry entry, string field)
    {
        return entry.Strings.ReadSafe(field);
    }

    // A field keypaste never releases is named, never read; a reference fills in its source's value only when asked to follow, so a chain never recurses.
    private PlaceholderFields PlaceholderFieldsOf(PwEntry entry, string groupPath, bool follow = false, string? draftField = null, PwEntry? item = null)
    {
        List<string> names = [.. entry.Strings.Select(field => field.Key).Where(key => !PwDefs.IsStandardField(key))];
        var (plain, hidden) = PlainFieldsOf(entry, ShownFieldsOf(entry, item ?? entry));

        return PlaceholderFields.Reading(
            KindOf(entry),
            HeldBy(entry),
            names,
            names,
            TypesOf(entry, groupPath),
            plain,
            follow ? FollowedOf(entry, draftField) : null,
            hidden,
            AddressOf(entry));
    }

    /// <summary>The fields a placeholder of the same item may fill in though no request may name them, and those of them that are hidden.</summary>
    /// <param name="entry">The item or one of its revisions.</param>
    /// <param name="shown">Its fields as they show, from <see cref="ShownFieldsOf(PwEntry, PwEntry)"/>.</param>
    private static (List<string> Fields, IReadOnlySet<string> Hidden) PlainFieldsOf(PwEntry entry, List<EntryField> shown)
    {
        var kind = KindOf(entry);
        List<EntryField> plain = [.. shown.Where(field => KnownPlainFields.FillsIn(field.Name, field.IsProtected, field.FillsThoughHidden, kind))];

        return (plain.ConvertAll(field => field.Name), plain.Where(field => field.IsProtected).Select(field => field.Name).ToHashSet(StringComparer.Ordinal));
    }
}
