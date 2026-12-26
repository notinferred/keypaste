using Keypaste.Core.Upgrades;

namespace Keypaste.Desktop.Session;

/// <summary>What an unlock's one-time upgrade did.</summary>
/// <param name="Vault">What it did to the vault, or null when the vault needed none.</param>
/// <param name="RulesReset">This computer's agent rules for the vault that it reset, which gave agents something without asking.</param>
/// <param name="KeepsBlocks">Whether those rules had Blocks, which stay.</param>
internal readonly record struct UnlockUpgrade(VaultUpgradeReport? Vault, int RulesReset, bool KeepsBlocks = false);
