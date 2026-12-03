namespace Keypaste.Core.Tests;

/// <summary>
/// The token Argon2 cost tests create vaults with and compare them against, one pass over 1 MiB, so thousands of
/// derivations do not saturate the runner; a test about the production cost asks for <see cref="KeyDerivationPolicy.Production"/>.
/// </summary>
internal static class CheapKeyDerivation
{
    internal const ulong Iterations = 1;

    internal const ulong Memory = 1024 * 1024;

    internal static KeyDerivationPolicy Policy { get; } = new(
        new VaultKeyDerivation(KeyDerivationFunction.Argon2d, Iterations, Memory, KdbxFormat.Argon2Parallelism));
}
