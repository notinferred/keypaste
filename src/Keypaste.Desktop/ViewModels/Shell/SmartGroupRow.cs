using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>One of a vault's smart groups: a saved rule listing what meets it.</summary>
/// <param name="Vault">The vault keeping it, whose items it lists.</param>
/// <param name="Group">The rule.</param>
/// <param name="Items">How many items meet it.</param>
/// <param name="ShowsVault">Whether the row names its vault, as it does while several are open.</param>
internal sealed record SmartGroupRow(VaultSection Vault, SmartGroup Group, int Items, bool ShowsVault)
{
    /// <summary>Its count as the sidebar shows it: none while nothing meets it.</summary>
    internal string Count => UseText.Count(Items, hideZero: true);

    internal string Title => EntryNameSanitizer.Sanitize(Group.Name).Text;

    /// <summary>Its vault's title, muted after its name while several vaults are open; otherwise empty.</summary>
    internal string VaultName => ShowsVault ? Vault.Title : string.Empty;

    internal string Icon => Group.Conditions is [{ Rule: SmartRule.TagIs }] ? "tag" : "folder-search";

    internal static string AutomationId => "SmartGroup";

    internal bool ShowsVaultName => VaultName.Length > 0;

    public override string ToString() => string.Join(", ", new[] { Title, VaultName, Count }.Where(part => part.Length > 0));
}
