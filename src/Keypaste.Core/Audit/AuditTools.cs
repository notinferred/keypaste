
namespace Keypaste.Core.Audit;

/// <summary>The tool name each kind of agent request is recorded under.</summary>
public static class AuditTools
{
    /// <summary>A listing of entry names.</summary>
    public const string List = "list_entry_names";

    /// <summary>A request for one field of one entry.</summary>
    public const string Credential = "request_credential";

    /// <summary>A command run with released values in its environment: an agent's, or through keypaste 1.0 <c>keypaste run --session</c>'s.</summary>
    public const string Run = "run";

    /// <summary>A scoped token's bundle made by 1.0.0's <c>keypaste token bundle</c>, naming the sets it holds; read in old lines, written no more.</summary>
    public const string TokenBundle = "token bundle";

    /// <summary>A change to an agent's settings, from whichever surface asked for it.</summary>
    public const string AccessChange = "access_change";

    /// <summary>A terminal's edit to the vault's items, which the vault's holder asked about and saved.</summary>
    public const string Edit = "terminal_edit";

    /// <summary>A person's change of an item's kind in the app that moved fields between categories of agents' rules.</summary>
    public const string KindChange = "kind_change";

    /// <summary>A terminal's question whether an item it named exists, which 1.0.1 and 1.0.2 answered unasked; read in old lines, written no more.</summary>
    public const string ItemExists = "item_exists";

    /// <summary>Another program's save merged with the vault's holder's copy and saved by that holder.</summary>
    public const string Merge = "vault_merge";

    /// <summary>A browser's pairing granted, denied, refused or removed, and a pairing check refused.</summary>
    public const string Browser = "browser";

    /// <summary>An agent's request that the person save a value it never receives.</summary>
    public const string Save = "request_save";

    /// <summary>A request for a value by what it is for, from an agent, or before 1.1.0 a run or the shell hook, which the person may type; never the value.</summary>
    public const string Value = "request_value";

    /// <summary>The person's pick of the item that answers for a variable two items in a stage hold with different values; never a value.</summary>
    public const string Pick = "pick_variable_item";

    /// <summary>A project folder's <c>.env</c> that keypaste keeps up to date: written, removed, turned on or off, or taken into the vault; names, never a value.</summary>
    public const string EnvFile = "env_file";

    /// <summary>An agent's request that the person allow a change to an item, such as moving it to Trash.</summary>
    public const string ItemChange = "request_item_change";

    /// <summary>An agent's search of the items it may be shown.</summary>
    public const string Find = "find_access";

    /// <summary>An agent's linked set: one line per field released, or one for the set refused.</summary>
    public const string Set = "request_linked_set";

    /// <summary>One agent's or one browser pairing's lookups of one UTC day, folded by the vault's owner.</summary>
    public const string Summary = "log_summary";

    /// <summary>Whole days the vault's owner removed from the log.</summary>
    public const string Removed = "log_removed";

    /// <summary>The first line of a log the vault's owner compacted, sealing what it kept.</summary>
    public const string Compaction = "log_compaction";

    /// <summary>An agent's or a terminal's request to a locked vault that waited for its unlock and was refused.</summary>
    public const string WaitForUnlock = "wait_for_unlock";
}
