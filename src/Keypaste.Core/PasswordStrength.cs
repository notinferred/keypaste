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
    /// <summary>The fewest bits a value is rated good rather than weak, the line below which Recommendations flags a password.</summary>
    public const uint GoodBits = PasswordHealthCheck.StrongBits;

    /// <summary>The fewest bits a value is rated strong.</summary>
    public const uint StrongBits = 100;

    /// <summary>How strong a value is, from its estimate.</summary>
    /// <param name="bits">The estimate from <see cref="EstimateBits(ReadOnlySpan{char})"/>.</param>
    /// <returns>Weak below <see cref="GoodBits"/>, strong from <see cref="StrongBits"/>, good between.</returns>
    public static PasswordStrengthLevel LevelOf(uint bits) => bits switch
    {
        >= StrongBits => PasswordStrengthLevel.Strong,
        >= GoodBits => PasswordStrengthLevel.Good,
        _ => PasswordStrengthLevel.Weak,
    };

    /// <summary>KeePass's estimate of a value's bits.</summary>
    /// <param name="value">The value, which is not kept.</param>
    /// <returns>The estimate, or null when the value is empty or longer than 256 characters, past which the estimator is not run.</returns>
    public static uint? EstimateBits(ReadOnlySpan<char> value) => KeePassInterop.EstimateBits(value);

    /// <summary>The estimate of a value just drawn from a recipe: a passphrase's is what its words carry, since KeePass's estimator doesn't know they come from a list.</summary>
    /// <param name="value">The value, which is not kept.</param>
    /// <param name="recipe">The recipe it was drawn from.</param>
    /// <returns>The estimate, or null when there is none.</returns>
    internal static uint? EstimateBits(ReadOnlySpan<char> value, SecretRecipe recipe)
    {
        var bits = EstimateBits(value);
        return recipe.Kind == SecretRecipeKind.Words ? Math.Min(bits ?? uint.MaxValue, (uint)recipe.Bits) : bits;
    }
}

/// <summary>How strong a value is rated, one rule for every screen and the command line.</summary>
public enum PasswordStrengthLevel
{
    /// <summary>Below <see cref="PasswordStrength.GoodBits"/>: Recommendations flags it.</summary>
    Weak = 0,

    /// <summary>From <see cref="PasswordStrength.GoodBits"/> to below <see cref="PasswordStrength.StrongBits"/>.</summary>
    Good = 1,

    /// <summary>From <see cref="PasswordStrength.StrongBits"/>.</summary>
    Strong = 2,
}
