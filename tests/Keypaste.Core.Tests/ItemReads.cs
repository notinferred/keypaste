namespace Keypaste.Core.Tests;

/// <summary>One fact of every item by its UUID, as <see cref="Vault.ReadItems"/> reads them.</summary>
internal static class ItemReads
{
    extension(Vault vault)
    {
        internal IReadOnlyList<VariableItem> ReadVariableItems() => [.. vault.ReadItems().Select(item => item.Variable).OfType<VariableItem>()];

        internal IReadOnlyDictionary<string, PersonUse> ReadUses() =>
            vault.ReadItems().Where(item => item.Used is not null).ToDictionary(item => item.Name.Uuid!, item => item.Used!, StringComparer.Ordinal);

        internal IReadOnlyDictionary<string, DateTimeOffset> ReadModifiedTimes() =>
            vault.ReadItems().ToDictionary(item => item.Name.Uuid!, item => item.Modified, StringComparer.Ordinal);

        internal IReadOnlyDictionary<string, CertificateFacts> ReadCertificateItems() =>
            vault.ReadItems().Where(item => item.Certificate is not null).ToDictionary(item => item.Name.Uuid!, item => item.Certificate!, StringComparer.Ordinal);
    }
}
