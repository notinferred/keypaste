namespace Keypaste.Core;

/// <summary>The groups keypaste keeps its own records in: never named to an agent, never listed as a secret.</summary>
/// <remarks>Ordinary KDBX groups, so KeePassXC shows and preserves them; keypaste hides them from its own lists.</remarks>
public static class ReservedGroups
{
    /// <summary>The root of every reserved group.</summary>
    public const string Root = ".keypaste";

    /// <summary>
    /// Scoped tokens: one entry per token, holding a verifier and never the token. 1.0.1 removed tokens and writes none, but keeps the
    /// group reserved and its records as they are, since a computer still on 1.0.0 may verify them (SECURITY law 14).
    /// </summary>
    public const string Tokens = Root + "/tokens";

    /// <summary>Share links: one entry per link, holding its revoke token and never its key.</summary>
    public const string Shares = Root + "/shares";

    /// <summary>Agents' access: one entry per agent, titled with its name and holding its ACAF record.</summary>
    public const string Agents = Root + "/agents";

    /// <summary>Browsers' pairings: one entry per pairing, titled with its name and holding a hash of the extension's key, never the key.</summary>
    public const string Browsers = Root + "/browsers";

    /// <summary>The keys keypaste keeps for this vault, such as the one that seals each computer's agent rules.</summary>
    public const string Keys = Root + "/keys";

    /// <summary>The audit log's anchors: one entry per keypaste home, holding the position and hash of its log's latest line at the vault's last save (T-5).</summary>
    public const string Audit = Root + "/audit";

    /// <summary>The generator history: one entry per generated value, its password protected, so a value made and not yet saved anywhere is never lost (THREATS T-71).</summary>
    /// <remarks>
    /// An entry per value rather than one entry holding them all: a merge of two copies keeps both copies' values, each by
    /// its own UUID, and a deletion is a tombstone a merge carries, where one shared entry would keep only the newer copy's.
    /// </remarks>
    public const string Generated = Root + "/generated";

    /// <summary>
    /// What an earlier keypaste kept of each <c>.env</c> it converted to references: one entry per conversion, the original's bytes in its
    /// protected password. Nothing writes here now, and each entry is deleted 7 days after its conversion.
    /// </summary>
    public const string Imports = Root + "/imports";

    /// <summary>
    /// Projects' IDs: one entry per project, holding the project's ID and name and the IDs of its stages and variables, each variable
    /// naming the item and field that hold it (<see cref="Keypaste.Core.Projects.ProjectRecords"/>).
    /// </summary>
    /// <remarks>An entry per project, since KeePassXC's merge keeps both sides' entries where it keeps only one side's database custom data.</remarks>
    public const string Projects = Root + "/projects";

    /// <summary>
    /// What keypaste read, took and was answered of each <c>.env</c> item it split into an item per variable, and each value of one that waits
    /// for the person (<see cref="Keypaste.Core.Upgrades.EnvDifference"/>).
    /// </summary>
    /// <remarks>Each entry is written once and never changed, so a merge of two copies, KeePassXC's included, keeps both copies' entries.</remarks>
    public const string EnvItems = Root + "/env-items";

    /// <summary>The title of the record in <see cref="Keys"/> holding the key that seals each computer's agent rules; that computer's records beside it add a dash and more.</summary>
    internal const string AgentRulesKey = "agent-rules";

    /// <summary>The title of the record in <see cref="Keys"/> holding the key that seals browsers' pairings; each computer's count beside it adds a dash and more.</summary>
    internal const string BrowserPairingsKey = "browser-pairings";

    /// <summary>The title of the record in <see cref="Keys"/> holding the key that signs the audit log's checkpoints.</summary>
    internal const string AuditCheckpointsKey = "audit-checkpoints";

    /// <summary>The title of the record in <see cref="Keys"/> holding the key of each computer's file of saved website icons.</summary>
    internal const string SiteIconsKey = "site-icons";

    /// <summary>The field of a record in <see cref="Audit"/> holding where one computer's audit log stood.</summary>
    internal const string AuditAnchorField = "anchor";

    /// <summary>Whether a group path is reserved or inside a reserved group.</summary>
    /// <param name="groupPath">A group path as <see cref="VaultEntry.GroupPath"/> spells it.</param>
    /// <returns><see langword="true"/> for <see cref="Root"/> and everything under it, in any case.</returns>
    /// <remarks>Case-insensitive so a <c>.Keypaste</c> group made elsewhere is hidden and never a way to plant records.</remarks>
    public static bool IsReserved(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        return string.Equals(groupPath, Root, StringComparison.OrdinalIgnoreCase)
            || groupPath.StartsWith(Root + "/", StringComparison.OrdinalIgnoreCase);
    }
}
