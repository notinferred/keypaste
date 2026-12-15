using Keypaste.Core.Agents;

namespace Keypaste.Core.Upgrades;

/// <summary>
/// How a computer's <c>agents.toml</c> from before rules by type is upgraded, under its seal and apart from the vault's own format: a
/// file without <see cref="FormatKey"/> is read with the username setting, each rule by category, in <c>[[rules]]</c> and each
/// <c>[[agent]]</c>, and every remembered answer but an Always block left out, so every type starts at its default. What is left out is
/// kept only so the seal over the file as that build wrote it still holds, until the owner writes the file again in the current form.
/// </summary>
internal static class AgentRulesUpgrade
{
    /// <summary>The format version this build writes, in <c>[[rules]]</c> as <see cref="FormatKey"/>; a file without one is the earlier form.</summary>
    internal const int CurrentFormat = 1;

    /// <summary>The key of <c>[[rules]]</c> holding the file's format version.</summary>
    internal const string FormatKey = "format";

    /// <summary>Whether a remembered answer an earlier build wrote survives the upgrade: only an Always block, which never released anything.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>True for a block.</returns>
    internal static bool Survives(RememberedAnswer answer) => answer.Rule == AccessRule.Block;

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
