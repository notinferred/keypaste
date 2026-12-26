namespace Keypaste.Core.Settings;

/// <summary>What the person chose for Windows Hello or Touch ID for one vault on this computer.</summary>
/// <param name="Key">The vault, as <see cref="Home.VaultIdentity.Key"/> names it on this computer.</param>
/// <param name="On">Whether it opens the vault after a lock, and is asked for after the vault's password.</param>
public sealed record QuickUnlockChoice(string Key, bool On);
