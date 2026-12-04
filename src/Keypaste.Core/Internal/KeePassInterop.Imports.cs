extern alias KeePass;

using System.Buffers.Text;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An import record's custom data: what the conversion did, by name and never a value, as ImportRecords writes it.
    private const string _importRecord = "keypaste.import";

    /// <summary>Keeps one conversion's record as its own entry in <see cref="ReservedGroups.Imports"/>, the original file's bytes in its protected password as Base64.</summary>
    /// <param name="original">The file's bytes, which the caller zeroes.</param>
    /// <param name="title">The entry's title, as another KeePass app lists it.</param>
    /// <param name="json">What the conversion did, by name only.</param>
    /// <returns>The new entry's UUID, as hex.</returns>
    internal string KeepImport(ReadOnlySpan<byte> original, string title, string json)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        byte[] encoded = new byte[Base64.GetMaxEncodedToUtf8Length(original.Length)];

        try
        {
            // The maximum is the exact length, padding included, so the whole buffer is the encoding and no copy is left unzeroed.
            Base64.EncodeToUtf8(original, encoded, out _, out _);

            PwEntry kept = new(true, true);
            SetField(kept, PwDefs.TitleField, title);
            SetField(kept, PwDefs.UserNameField, string.Empty);
            kept.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, encoded));
            SetField(kept, PwDefs.UrlField, string.Empty);
            SetField(kept, PwDefs.NotesField, string.Empty);
            kept.CustomData.Set(_importRecord, json);
            EnsureGroup(ReservedGroups.Imports).AddEntry(kept, true);
            return kept.Uuid.ToHexString();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encoded);
        }
    }

    /// <summary>Every kept import record's id and what it says, without reading the original file.</summary>
    internal IReadOnlyList<(string Id, string? Json)> ReadImports()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return [.. InNamedGroups(ReservedGroups.Imports).Select(found => (found.Entry.Uuid.ToHexString(), found.Entry.CustomData.Get(_importRecord)))];
    }

    /// <summary>The original file's bytes one record keeps, which the caller zeroes, or null when there is no such record or it is not Base64.</summary>
    internal byte[]? ReadImportOriginal(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ImportWith(id) is not { } found)
        {
            return null;
        }

        byte[] encoded = found.Entry.Strings.GetSafe(PwDefs.PasswordField).ReadUtf8();
        byte[] decoded = new byte[Base64.GetMaxDecodedFromUtf8Length(encoded.Length)];

        try
        {
            if (Base64.DecodeFromUtf8(encoded, decoded, out _, out var written) != System.Buffers.OperationStatus.Done)
            {
                CryptographicOperations.ZeroMemory(decoded);
                return null;
            }

            byte[] original = decoded[..written];
            CryptographicOperations.ZeroMemory(decoded);
            return original;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encoded);
        }
    }

    /// <summary>Deletes one import record for good, tombstoned so a merge does not bring it back.</summary>
    /// <returns>Whether the vault held it.</returns>
    internal bool ForgetImport(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ImportWith(id) is not { } found)
        {
            return false;
        }

        Forget(found.Group, found.Entry);
        return true;
    }

    private (PwGroup Group, PwEntry Entry)? ImportWith(string id)
    {
        foreach (var found in InNamedGroups(ReservedGroups.Imports))
        {
            if (string.Equals(found.Entry.Uuid.ToHexString(), id, StringComparison.OrdinalIgnoreCase))
            {
                return found;
            }
        }

        return null;
    }
}
