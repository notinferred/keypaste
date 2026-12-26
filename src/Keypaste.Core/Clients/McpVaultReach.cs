using Keypaste.Core.Settings;

namespace Keypaste.Core.Clients;

/// <summary>Which vaults a tool's registration of the bridge reaches, as its arguments say.</summary>
/// <param name="AllVaults">Whether it names <c>--all-vaults</c>: every vault of the local account, read at each start.</param>
/// <param name="VaultPaths">
/// The vaults it names with <c>--vault</c>, in order; with neither flag, the vault chosen with <c>keypaste use</c> when one
/// was given, which the bridge then follows.
/// </param>
public sealed record McpVaultReach(bool AllVaults, IReadOnlyList<string> VaultPaths)
{
    /// <summary>The bridge's flag naming one vault it reaches.</summary>
    public const string VaultOption = "--vault";

    /// <summary>The bridge's flag that reaches every vault of the local account, as <c>app.toml</c> lists them when it starts.</summary>
    public const string AllVaultsOption = "--all-vaults";

    /// <summary>Every vault of the local account.</summary>
    public static McpVaultReach Everything { get; } = new(AllVaults: true, VaultPaths: []);

    /// <summary>Whether it reaches a vault.</summary>
    /// <param name="vault">The vault's path.</param>
    public bool Includes(string? vault) => AllVaults || VaultPaths.Any(path => ChosenVault.Same(path, vault));

    /// <summary>Reads the reach from a registration's arguments.</summary>
    /// <param name="arguments">The arguments the tool starts <c>keypaste</c> with, <c>mcp</c> first.</param>
    /// <param name="chosenVault">The vault chosen with <c>keypaste use</c>, which a registration naming none follows; or null.</param>
    public static McpVaultReach Of(IReadOnlyList<string> arguments, string? chosenVault)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        List<string> named = [];
        var all = false;

        for (var i = 0; i < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], AllVaultsOption, StringComparison.Ordinal))
            {
                all = true;
            }
            else if (arguments[i].StartsWith(VaultOption + "=", StringComparison.Ordinal))
            {
                named.Add(arguments[i][(VaultOption.Length + 1)..]);
            }
            else if (string.Equals(arguments[i], VaultOption, StringComparison.Ordinal) && i + 1 < arguments.Count)
            {
                named.Add(arguments[++i]);
            }
        }

        // The bridge refuses both together, so such a registration reaches nothing; its --vault flags are what it shows.
        if (all && named.Count == 0)
        {
            return Everything;
        }

        return new McpVaultReach(AllVaults: false, named.Count > 0 || chosenVault is not { Length: > 0 } ? named : [chosenVault]);
    }
}
