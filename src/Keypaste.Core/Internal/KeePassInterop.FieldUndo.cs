extern alias KeePass;

using System.Runtime.InteropServices;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;
using KeePass::KeePassLib.Utility;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // One key for the process, since a merge puts another open copy in this one's place while an undo is still offered.
    private static readonly byte[] _fieldStateKey = RandomNumberGenerator.GetBytes(32);

    /// <summary>One field of the one entry with this name as it is now, or null when there is no such entry.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal FieldState? ReadFieldState(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { Entry: var entry }
            ? new FieldState(field, Second(entry.LastModificationTime), DigestOfField(entry, field), FieldsOf(entry), HiddenNotesOf(entry).Names.Contains(field), entry.CustomData.Get(ItemKinds.CustomDataKey))
            {
                Variables = ProjectRecords.VariablesOf(ReadProjectRecords(), entry.Uuid.ToHexString(), field),
                Known = Ledger?.KnownOf(entry.Uuid.ToHexString(), field),
            }
            : null;
    }

    /// <summary>
    /// Puts one field back as a change found it, from the revision that change kept: its value, its protection, the type that goes with the
    /// value (<see cref="TakesThePlaceOf"/>) and, when the change took it away, its place in the order and its hiding. Everything else in the entry stays as it is now. One edit with one history revision.
    /// </summary>
    /// <param name="name">The entry.</param>
    /// <param name="found">The field as the change found it.</param>
    /// <param name="left">The field as the change left it.</param>
    /// <returns>0 when there is no such entry, the field's value, protection or type is no longer as the change left it, or no revision holds it as found; otherwise 1.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal int PutBackField(EntryName name, FieldState found, FieldState left)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { Entry: var entry }
            || !HoldsAs(entry, left)
            || CustomField(FieldsOf(entry), left.Field)?.Type != CustomField(left.Fields, left.Field)?.Type
            || HistoryNewestFirst(entry).Select(entry.History.GetAt).FirstOrDefault(revision => Second(revision.LastModificationTime) == found.Second && HoldsAs(revision, found)) is not { } kept)
        {
            return 0;
        }

        // Read before this edit's own revision can push that one out of the history.
        ProtectedString? value = kept.Strings.Get(found.Field);
        List<EntryField> before = FieldsOf(entry);
        HiddenNotes hidden = HiddenNotesOf(entry);

        // A save gives an item without a kind the one it infers, which after a deletion can be another than the item had.
        bool kindIsTheSaves = found.KeptKind is null && string.Equals(entry.CustomData.Get(ItemKinds.CustomDataKey), ItemKinds.Name(InferredKindOf(entry)), StringComparison.Ordinal);

        KeepRevision(entry);

        if (value is null)
        {
            entry.Strings.Remove(found.Field);
        }
        else
        {
            List<StoredField> now = ReadStored(entry) ?? [];
            StoredField? then = RecordOf(ReadStored(kept), found.Field);
            bool isAnotherValue = entry.Strings.Get(found.Field) is { } held && !held.Equals(value, false);
            bool typeStays = !isAnotherValue && (RecordOf(now, found.Field) is not { Type: not null } given || TakesThePlaceOf(given, then, isForThisValue: true, kept));
            entry.Strings.Set(found.Field, value);
            StoreLayout(entry, WithFieldBack(before, found, typeStays), name => name == found.Field && !typeStays ? then : RecordOf(now, name) ?? (name == found.Field ? then : null));

            if (!typeStays && found.Known is { } known && CustomField(found.Fields, found.Field) is { } field)
            {
                var type = FieldTypes.OfCustom(field.Name, KindOf(kept, found.KeptKind), TypeOrShape(kept, field), field.IsProtected);
                Ledger?.PutBack(entry.Uuid.ToHexString(), found.Field, known, type);
            }
        }

        if (found.IsHidden)
        {
            hidden.Names.Add(found.Field);
            WriteHiddenNotes(entry, hidden);
        }

        if (kindIsTheSaves)
        {
            entry.CustomData.Remove(ItemKinds.CustomDataKey);
        }

        MarkEdited(entry);
        return 1;
    }

    /// <summary>The layout of the fields held now with this one in it: where it is, or, once gone, after the nearest field that came before it and is still there; with the type it had then unless the one it has stays.</summary>
    private static List<LayoutField> WithFieldBack(List<EntryField> now, FieldState found, bool typeStays)
    {
        List<LayoutField> layout = [.. now.Select(LayoutOf)];
        List<EntryField> then = [.. found.Fields];
        int place = then.FindIndex(field => string.Equals(field.Name, found.Field, StringComparison.Ordinal));

        int at = layout.FindIndex(field => string.Equals(field.Name, found.Field, StringComparison.Ordinal));

        if (place >= 0 && at >= 0 && !typeStays)
        {
            layout[at] = LayoutOf(then[place]);
        }
        else if (place >= 0 && at < 0)
        {
            int after = then.Take(place).Select(field => layout.FindIndex(held => string.Equals(held.Name, field.Name, StringComparison.Ordinal))).LastOrDefault(index => index >= 0, -1);
            layout.Insert(after + 1, LayoutOf(then[place]));
        }

        return layout;
    }

    /// <summary>Whether the entry holds the field with that value and that protection.</summary>
    /// <remarks>
    /// A standard field's protection is the vault's own setting, which a save writes over it. The type isn't asked of a revision,
    /// since a program that keeps no custom data in the history leaves it none.
    /// </remarks>
    private static bool HoldsAs(PwEntry entry, FieldState state) =>
        CryptographicOperations.FixedTimeEquals(DigestOfField(entry, state.Field), state.Digest)
        && CustomField(FieldsOf(entry), state.Field)?.IsProtected == CustomField(state.Fields, state.Field)?.IsProtected;

    private static EntryField? CustomField(IEnumerable<EntryField> fields, string name) => fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));

    /// <summary>A keyed digest of one field's value, a line end written any way counting the same, since a saved file keeps one form. The copy read is cleared.</summary>
    /// <remarks>An empty standard field is one the entry lacks, as KeePass reads it; an empty custom field is still a field.</remarks>
    private static byte[] DigestOfField(PwEntry entry, string field)
    {
        ProtectedString? value = entry.Strings.Get(field);

        if (value is null || (value.IsEmpty && PwDefs.IsStandardField(field)))
        {
            return HMACSHA256.HashData(_fieldStateKey, "gone"u8);
        }

        char[] text = value.ReadChars();

        try
        {
            using IncrementalHash digest = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _fieldStateKey);
            digest.AppendData("held"u8);
            digest.AppendData(MemoryMarshal.AsBytes(text.AsSpan(0, OneLineEnd(text))));
            return digest.GetHashAndReset();
        }
        finally
        {
            MemUtil.ZeroArray(text);
        }

        // In the copy's own room, so no further copy is made.
        static int OneLineEnd(char[] text)
        {
            int length = 0;

            for (int at = 0; at < text.Length; at++)
            {
                if (text[at] != '\r')
                {
                    text[length++] = text[at];
                }
                else if (at + 1 == text.Length || text[at + 1] != '\n')
                {
                    text[length++] = '\n';
                }
            }

            return length;
        }
    }
}
