namespace Keypaste.Core;

/// <summary>
/// The key derivation a process creates vaults with, calls a vault weaker than, and strengthens a vault to: one
/// standard for all three. Every shipped entry point uses <see cref="Production"/>; only a test makes another.
/// </summary>
public sealed class KeyDerivationPolicy
{
    /// <param name="standard">What vaults are created with, compared against and strengthened to.</param>
    internal KeyDerivationPolicy(VaultKeyDerivation standard)
    {
        ArgumentNullException.ThrowIfNull(standard);

        Standard = standard;
    }

    /// <summary><see cref="KdbxFormat"/>'s Argon2d, which every vault keypaste ships creates.</summary>
    public static KeyDerivationPolicy Production { get; } = new(new VaultKeyDerivation(
        KeyDerivationFunction.Argon2d, KdbxFormat.Argon2Iterations, KdbxFormat.Argon2Memory, KdbxFormat.Argon2Parallelism));

    /// <summary>What vaults are created with, compared against and strengthened to.</summary>
    public VaultKeyDerivation Standard { get; }

    /// <summary>
    /// Whether <paramref name="derivation"/> is weaker than <see cref="Standard"/>: AES-KDF at any rounds, or Argon2 with
    /// fewer passes, less memory or fewer lanes. Argon2id is not weaker than Argon2d at the same cost.
    /// </summary>
    /// <param name="derivation">A vault's key derivation, as its header states it.</param>
    public bool IsWeak(VaultKeyDerivation derivation)
    {
        ArgumentNullException.ThrowIfNull(derivation);

        return derivation.Function == KeyDerivationFunction.AesKdf
            || (derivation.IsArgon2
                && (derivation.Iterations < Standard.Iterations || derivation.Memory < Standard.Memory || derivation.Parallelism < Standard.Parallelism));
    }

    /// <summary>What strengthening makes of <paramref name="derivation"/>: <see cref="Standard"/>, as Argon2id where it is Argon2id, keeping any Argon2 cost it already exceeds.</summary>
    /// <param name="derivation">A vault's key derivation, as its header states it.</param>
    public VaultKeyDerivation Strengthened(VaultKeyDerivation derivation)
    {
        ArgumentNullException.ThrowIfNull(derivation);

        return derivation.IsArgon2
            ? new(
                derivation.Function,
                Math.Max(derivation.Iterations, Standard.Iterations),
                Math.Max(derivation.Memory, Standard.Memory),
                Math.Max(derivation.Parallelism, Standard.Parallelism))
            : Standard;
    }
}
