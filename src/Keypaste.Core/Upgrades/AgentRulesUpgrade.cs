namespace Keypaste.Core.Upgrades;

/// <summary>
/// The keys builds before rules by type wrote in <c>agents.toml</c>: the username setting and one rule per category, in
/// <c>[[rules]]</c> and each <c>[[agent]]</c>. They are not read as rules; they are kept only so the seal over the file as that
/// build wrote it still holds, until the owner writes the file again in the current form, which leaves them out.
/// </summary>
internal static class AgentRulesUpgrade
{
    /// <summary>The username setting, which only <c>[[rules]]</c> held.</summary>
    internal const string UsernameKey = "username";

    // The category keys in the order those builds wrote them.
    private static readonly string[] _categoryKeys = ["password", "custom", "variable", "card", "identity", "totp", "notes", "attachment"];

    /// <summary>Whether a key is one an earlier build wrote in <c>[[rules]]</c>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>True for <c>username</c> or a category's key.</returns>
    internal static bool IsRetiredRulesKey(string key) => string.Equals(key, UsernameKey, StringComparison.Ordinal) || IsRetiredAgentKey(key);

    /// <summary>Whether a key is one an earlier build wrote in an <c>[[agent]]</c>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>True for a category's key.</returns>
    internal static bool IsRetiredAgentKey(string key) => _categoryKeys.Contains(key, StringComparer.Ordinal);
}
