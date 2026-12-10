namespace Keypaste.Core.Projects;

/// <summary>What projects keep up in each vault they live in, attached by whoever opens one for a person.</summary>
public static class ProjectUpkeep
{
    /// <summary>
    /// Has <paramref name="vault"/>, and each copy it opens of its file to reload or merge, forget expired import records and match project
    /// records back as it opens, and forget expired import records again as each save writes; nothing is saved for either.
    /// </summary>
    /// <param name="vault">A vault just opened or created.</param>
    public static void Attach(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        vault.AddOnOpen(ForgetExpiredImports);
        vault.AddOnOpen(MatchRecordsBack);
        vault.AddBeforeEachWrite(ForgetExpiredImports);
    }

    private static void ForgetExpiredImports(VaultUpkeep vault) =>
        ImportRecords.ForgetExpired(vault.ReadImports(), vault.Now, vault.ForgetImport);

    private static void MatchRecordsBack(VaultUpkeep vault) =>
        ProjectRecords.Repair(vault.ReadProjectRecords(), vault.ReadEnvEntries, vault.WriteProjectRecord);
}
