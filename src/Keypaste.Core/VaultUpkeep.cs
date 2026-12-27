using Keypaste.Core.Internal;
using Keypaste.Core.Projects;

namespace Keypaste.Core;

/// <summary>
/// What a feature's upkeep of a vault reads and edits (<see cref="Vault.AddOnOpen"/>, <see cref="Vault.AddBeforeEachWrite"/>): keypaste's own
/// records, in memory under the vault's lock, adding no edit and no save of its own, so the next save writes what it changed.
/// </summary>
internal sealed class VaultUpkeep
{
    private readonly KeePassInterop _interop;

    internal VaultUpkeep(KeePassInterop interop) => _interop = interop;

    /// <summary>Now on the vault's clock.</summary>
    internal DateTimeOffset Now => _interop.Clock.GetUtcNow();

    internal IReadOnlyList<(string Id, string? Json)> ReadImports() => _interop.ReadImports();

    internal bool ForgetImport(string id) => _interop.ForgetImport(id);

    internal IReadOnlyList<StoredProjectRecord> ReadProjectRecords() => _interop.ReadProjectRecords();

    internal IReadOnlyList<EnvEntry> ReadEnvEntries() => _interop.ReadEnvEntries();

    internal IReadOnlyList<ReservedRecord> ReadRecords(string group, string field) => _interop.ReadRecords(group, field);

    internal bool WriteRecord(EntryName name, Func<string, Guid> idOf, string field, string value) => _interop.WriteRecord(name, idOf, field, value);

    /// <summary>Sets a record's field, and gives what puts the record back as it was, to be called under the vault's lock.</summary>
    internal Action ReplaceRecord(EntryName name, Func<string, Guid> idOf, string field, string value)
    {
        var before = _interop.Snapshot(name, idOf);
        _interop.WriteRecord(name, idOf, field, value);
        return () => _interop.Restore(before);
    }

    internal bool WriteProjectRecord(Guid? entry, string title, IReadOnlyDictionary<string, string> fields) =>
        _interop.WriteProjectRecord(entry, title, fields);

    internal bool SettleProjects() => _interop.SettleProjects();
}
