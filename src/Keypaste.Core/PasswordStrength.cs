using Keypaste.Core.Internal;
using Keypaste.Core.Recommendations;

namespace Keypaste.Core;

/// <summary>How strong a value itself is, by the estimate Recommendations rates every password with, so the generator and Recommendations never disagree.</summary>
/// <remarks>
/// <para>
/// A recipe's <see cref="SecretRecipe.Bits"/> is what a fair draw carries; this is KeePass's estimate of one value, which
/// counts patterns, repeats and the common-password list, so a value the generator happened to draw as <c>password123</c>
/// rates weak here though its recipe is strong. A meter shows this; a line about the recipe shows the recipe's bits.
/// </para>
/// <para>KeePassLib's estimator and SecLists' list, both already shipped; no package of its own.</para>
/// </remarks>
public static class PasswordStrength
{
    /// <summary>The fewest bits a value is rated not weak, as Recommendations rates it.</summary>
    public const uint StrongBits = PasswordHealthCheck.StrongBits;

    /// <summary>KeePass's estimate of a value's bits.</summary>
    /// <param name="value">The value, which is not kept.</param>
    /// <returns>The estimate, or null when the value is empty or longer than 256 characters, past which the estimator is not run.</returns>
    public static uint? EstimateBits(ReadOnlySpan<char> value) => KeePassInterop.EstimateBits(value);
}
