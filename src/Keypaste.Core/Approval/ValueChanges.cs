namespace Keypaste.Core.Approval;

/// <summary>Whose value a field holds, where the vault records that; never the value.</summary>
internal static class ValueChanges
{
    /// <summary>The words an agent's saved value is recorded with, which Details and the log show.</summary>
    /// <param name="agent">The agent's name, sanitized.</param>
    /// <returns>The words.</returns>
    internal static string OriginOf(string agent) => $"supplied by {agent}; a model has seen it";

    /// <summary>The origin a field records while it still holds an agent's value, such as <c>supplied by claude-code; a model has seen it</c>; empty otherwise.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <param name="field">The field.</param>
    /// <returns>The words.</returns>
    internal static string SuppliedOrigin(Vault vault, EntryName name, string field)
    {
        try
        {
            return vault.SuppliedBy(name, field) is { } supplied ? OriginOf(EntryNameSanitizer.Sanitize(supplied.Agent.Length > 0 ? supplied.Agent : supplied.Client).Text) : string.Empty;
        }
        catch (VaultException)
        {
            // Two items under one path: neither origin can be told apart by name, so none is claimed.
            return string.Empty;
        }
    }
}
