extern alias KeePass;

using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An import record's custom data: what an earlier keypaste's conversion did and when, by name and never a value.
    private const string _importRecord = "keypaste.import";

    /// <summary>Every kept import record's id and what it says, without reading the original file.</summary>
    internal IReadOnlyList<(string Id, string? Json)> ReadImports()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return [.. InNamedGroups(ReservedGroups.Imports).Select(found => (found.Entry.Uuid.ToHexString(), found.Entry.CustomData.Get(_importRecord)))];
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
