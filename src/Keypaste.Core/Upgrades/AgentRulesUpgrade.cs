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
    /// <summary>
    /// The format version this build writes, in <c>[[rules]]</c> as <see cref="FormatKey"/>; a file without one is the earlier form. It goes up
    /// whenever what a sentence covers changes, so a later build reading this number knows what each yes in the file was given for.
    /// </summary>
    internal const int CurrentFormat = 2;

    /// <summary>The key of <c>[[rules]]</c> holding the file's format version.</summary>
    internal const string FormatKey = "format";

    /// <summary>The section keypaste 1.0.0 kept a login a browser filled on a site in, its keys after it; read only for the seal over it.</summary>
    internal const string FillTable = "fill";

    /// <summary>The browser pairing a <c>[[fill]]</c> named.</summary>
    internal const string FillPairingKey = "pairing";

    /// <summary>When that pairing was made.</summary>
    internal const string FillPairedKey = "paired";

    /// <summary>The page's origin, as the first such files kept it.</summary>
    internal const string FillOriginKey = "origin";

    /// <summary>The site, as later such files kept it.</summary>
    internal const string FillSiteKey = "site";

    /// <summary>The comment keypaste 1.0.0 wrote beside each agent's run, a number, which a seal it wrote covers.</summary>
    internal const string NumberedRunComment = "1 lets it ask to run commands, each run asked";

    /// <summary>An agent's run as keypaste 1.0.0 wrote it: 1 for its own On, 0 for following Every agent, whose run it left off.</summary>
    internal static int NumberedRun(bool? run) => run == true ? 1 : 0;

    /// <summary>An agent's run read from the number keypaste 1.0.0 wrote: its own On for 1, following Every agent for 0.</summary>
    internal static bool? RunOfNumber(int number) => number == 1 ? true : null;

    /// <summary>Whether a remembered answer an earlier build wrote survives the upgrade: only an Always block, which never released anything.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>True for a block.</returns>
    internal static bool Survives(RememberedAnswer answer) => answer.Rule == AccessRule.Block;

    /// <summary>The username setting, which only <c>[[rules]]</c> held.</summary>
    internal const string UsernameKey = "username";

    // The category keys, in the order those builds wrote them and EarlierCategory lists them.
    private static readonly string[] _categoryKeys = ["password", "custom", "variable", "card", "identity", "totp", "notes", "attachment"];

    /// <summary>The category a key names.</summary>
    /// <param name="key">A key <see cref="IsRetiredAgentKey"/> takes.</param>
    /// <returns>The category.</returns>
    internal static EarlierCategory CategoryOf(string key) => (EarlierCategory)Array.IndexOf(_categoryKeys, key);

    /// <summary>Whether a key is one an earlier build wrote in <c>[[rules]]</c>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>True for <c>username</c> or a category's key.</returns>
    internal static bool IsRetiredRulesKey(string key) => string.Equals(key, UsernameKey, StringComparison.Ordinal) || IsRetiredAgentKey(key);

    /// <summary>Whether a key is one an earlier build wrote in an <c>[[agent]]</c>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>True for a category's key.</returns>
    internal static bool IsRetiredAgentKey(string key) => _categoryKeys.Contains(key, StringComparer.Ordinal);
}
