namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>A finding about the vault itself, its page acting on the check that found it: its key file, or how it protects its password.</summary>
/// <param name="Owner">The vault's check.</param>
/// <param name="IsKeyFile">Whether it is about the key file, rather than the password's protection.</param>
internal sealed record VaultFinding(RecommendationsViewModel Owner, bool IsKeyFile);
