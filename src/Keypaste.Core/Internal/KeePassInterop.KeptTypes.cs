extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Whether a value whose name and shape are well known is shown by itself, and one that becomes so stops being hidden: <see cref="FieldTypeGuesser.ShowsKnownValues"/>, which a copy of an open vault takes from it.</summary>
    internal bool ShowsKnownValues { get; set; } = FieldTypeGuesser.ShowsKnownValues;

    /// <summary>What this computer knows the vault's fields by, told of each rename and of each type decided anew; null decides by the vault alone.</summary>
    internal TypeLedger? Ledger { get; set; }

    /// <summary>
    /// The type of a field whose stored layout gives it none: the one a version in history last kept for it, or for the field another program
    /// renamed to it, since keypaste 1.0.2 drops a type it does not know; and with neither, a guess.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="name">The field.</param>
    /// <param name="protectedByDefault">Whether the field is protected only because 1.0.2 protected every variable, so its flag says nothing.</param>
    /// <remarks>A type shown in the clear is taken only for the very value keypaste typed, unprotected; a hidden one whatever the value is now.</remarks>
    private LayoutField DecidedOf(PwEntry entry, string name, bool protectedByDefault)
    {
        ProtectedString held = entry.Strings.Get(name)!;

        if (LastKept(entry, name) is { } kept && Standing(entry, name, kept) is { } standing)
        {
            return standing;
        }

        var mayBeHidden = false;

        foreach (var (stored, sameValue, isMarkedHidden) in RenamedTo(entry, name))
        {
            if (sameValue)
            {
                Ledger?.Renamed(entry.Uuid.ToHexString(), [(stored.Name, name)]);

                if (Standing(entry, name, stored) is { } followed)
                {
                    if (isMarkedHidden && followed.Type == FieldType.Note)
                    {
                        WriteHiddenNotes(entry, HiddenNotesOf(entry).With(new HiddenNotes([name], null)));
                    }

                    return followed;
                }
            }

            mayBeHidden |= !IsShown(stored);
        }

        FieldType type = FieldTypeGuesser.Guess(name, Uncached(held), held.IsProtected && !(protectedByDefault && ShowsKnownValues), ShowsKnownValues);

        if (FieldTypes.Of(type).Group != FieldMenuGroup.CanBeShown)
        {
            return new LayoutField(name, type, true);
        }

        // A hidden field went as this one came, so this may be it under another name with another value.
        if (mayBeHidden)
        {
            return new LayoutField(name, FieldType.Secret, true);
        }

        if (held.IsProtected)
        {
            entry.Strings.Set(name, held.WithProtection(false));
        }

        return new LayoutField(name, type, true);
    }

    /// <summary>
    /// The fields stored as shown in the clear, without the word saying whether that was a guess, whose latest version with that word says it
    /// was: keypaste 1.0.2 wrote them since, which keeps a shown type for any value, so their values are decided again.
    /// </summary>
    private static HashSet<string> GuessesLeftUnmarked(PwEntry entry) =>
    [
        .. (ReadStored(entry) ?? [])
            .Where(field => field.Guessed is null && IsHeld(entry, field.Name) && IsShown(field) && LastKept(entry, field.Name) is { Guessed: true })
            .Select(field => field.Name),
    ];

    /// <summary>The type a version in history last kept for a field: the newest hidden one or one that says whether it was guessed, else the newest of any.</summary>
    private static StoredField? LastKept(PwEntry entry, string name)
    {
        StoredField? unmarked = null;

        foreach (uint position in HistoryNewestFirst(entry))
        {
            if (ReadStored(entry.History.GetAt(position))?.Find(field => string.Equals(field.Name, name, StringComparison.Ordinal)) is { Type: not null } stored)
            {
                if (stored.Guessed is not null || !IsShown(stored))
                {
                    return stored;
                }

                unmarked ??= stored;
            }
        }

        return unmarked;
    }

    /// <summary>
    /// The typed fields that went when this one came in another program, hidden ones first, each with whether it held the value this one holds
    /// and whether the person hid it as a note: those the entry's layout still names, and those of its versions back to the latest without this field.
    /// </summary>
    private static List<(StoredField Stored, bool SameValue, bool IsMarkedHidden)> RenamedTo(PwEntry entry, string name)
    {
        Dictionary<string, StoredField> gone = new(StringComparer.Ordinal);
        PwEntry? before = null;

        foreach (PwEntry version in HistoryNewestFirst(entry).Select(position => entry.History.GetAt(position)).Prepend(entry))
        {
            foreach (StoredField stored in (ReadStored(version) ?? []).Where(field => field.Type is not null && !entry.Strings.Exists(field.Name)))
            {
                if (!gone.TryGetValue(stored.Name, out var later) || IsShown(later))
                {
                    gone[stored.Name] = stored;
                }
            }

            if (!version.Strings.Exists(name))
            {
                before = version;
                break;
            }
        }

        ProtectedString held = entry.Strings.Get(name)!;
        HiddenNotes marked = before is null ? HiddenNotesOf(entry) : HiddenNotesOf(entry).With(HiddenNotesOf(before));

        return
        [
            .. gone.Values
                .OrderBy(IsShown)
                .Select(stored => (stored, before?.Strings.Get(stored.Name) is { IsEmpty: false } value && value.Equals(held, false), marked.Hides(stored.Name))),
        ];
    }

    /// <summary>A kept type as this entry's field may take it now, or null when a shown one no longer holds for its value.</summary>
    private static LayoutField? Standing(PwEntry entry, string name, StoredField stored)
    {
        var (type, unknown) = FieldTypes.Read(stored.Type!);
        ProtectedString held = entry.Strings.Get(name)!;
        var stands = type == FieldType.Reference ? FieldReferences.IsReference(Uncached(held))
            : !FieldTypes.Of(type).IsFingerprinted || (!held.IsProtected && string.Equals(stored.Fingerprint, FingerprintOf(entry, name), StringComparison.Ordinal));

        return stands ? new LayoutField(name, type, unknown || stored.Guessed == true) : null;
    }

    private static bool IsShown(StoredField stored) =>
        stored.Type is { } token && FieldTypes.Read(token) is (var type, false) && FieldTypes.Of(type).Group == FieldMenuGroup.CanBeShown;

    /// <summary>
    /// The type and protection of a field whose type was a guess, once keypaste writes it another value or name: a new value is decided anew,
    /// and a new name alone only ever hides. A field somebody hid becomes a Secret that is no guess, so no later value shows it. Null when the
    /// field keeps all of it.
    /// </summary>
    /// <param name="entry">The entry before the write.</param>
    /// <param name="field">The field as it is.</param>
    /// <param name="name">The name it is given.</param>
    /// <param name="value">The value it is given, or null to keep its own.</param>
    /// <param name="protect">The protection the write asks for, or null for none.</param>
    private (FieldType Type, bool Protect, bool Guessed)? Redecide(PwEntry entry, EntryField field, string name, string? value, bool? protect)
    {
        if (field.Type is not { } was || !field.IsTypeGuessed)
        {
            return null;
        }

        ProtectedString held = entry.Strings.Get(field.Name)!;
        var before = Uncached(held);
        var written = value is not null && !string.Equals(value, before, StringComparison.Ordinal);

        if (!written && string.Equals(field.Name, name, StringComparison.Ordinal))
        {
            return null;
        }

        var wasShown = IsShownType(was);

        FieldType ofBefore = FieldTypes.KeepingLines(FieldTypeGuesser.Guess(field.Name, before, isProtected: false, showsKnownValues: true), before);

        // A looser type named in the terminal is marked as a guess until the app confirms it, and is one keypaste would not have guessed.
        if (wasShown && ofBefore != was)
        {
            return null;
        }

        // keypaste protects no value it would show, so one that is protected was hidden by somebody, in another program or under an earlier type.
        if (held.IsProtected && IsShownType(ofBefore) && (wasShown || (was == FieldType.Secret && written && ShowsKnownValues)))
        {
            return (FieldType.Secret, true, false);
        }

        FieldType type = FieldTypes.KeepingLines(FieldTypeGuesser.Guess(name, value ?? before, protect == true, ShowsKnownValues), value ?? before);

        if (type == was || (!wasShown && (!written || (!ShowsKnownValues && IsShownType(type)))))
        {
            return null;
        }

        return (type, !IsShownType(type) && (protect ?? (held.IsProtected || wasShown)), true);
    }

    private static bool IsShownType(FieldType type) => FieldTypes.Of(type).Group == FieldMenuGroup.CanBeShown;

    /// <summary>The edit with the type and protection each guessed field it changes is decided to have (<see cref="Redecide"/>), unless it names a type.</summary>
    private ItemEdit WithRedecided(PwEntry entry, List<EntryField> before, ItemEdit edit)
    {
        List<FieldEdit> fields = [.. edit.Fields.Select(change =>
            change is { From: { } from, To: { } to, Type: null }
            && before.Find(field => string.Equals(field.Name, from, StringComparison.Ordinal)) is { } field
            && Redecide(entry, field, to, change.Value, change.Protect) is { } decided
                ? change with { Type = decided.Type, TypeGuessed = decided.Guessed, Protect = decided.Protect }
                : change)];

        return fields.SequenceEqual(edit.Fields) ? edit : edit with { Fields = fields };
    }

    /// <summary>Tells what this computer knows the fields by of an edit's renames, then of the types it decided for the values it wrote.</summary>
    private void Follow(PwEntry entry, ItemEdit asked, ItemEdit edit)
    {
        if (Ledger is not { } ledger)
        {
            return;
        }

        var item = entry.Uuid.ToHexString();
        List<(string From, string To)> renames = [.. edit.Fields
            .Where(change => change is { From: not null, To: not null } && !string.Equals(change.From, change.To, StringComparison.Ordinal))
            .Select(change => (change.From!, change.To!))];

        if (renames.Count > 0)
        {
            ledger.Renamed(item, renames);
        }

        foreach (var (change, given) in edit.Fields.Zip(asked.Fields))
        {
            if (change is { To: { } to, Value: not null, Type: { } type } && (given.Type is null || (change.TypeGuessed && ShowsKnownValues)))
            {
                ledger.Redecided(item, to, type);
            }
        }
    }
}
