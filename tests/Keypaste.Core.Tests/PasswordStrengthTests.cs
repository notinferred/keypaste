using Keypaste.Core.Recommendations;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The strength of a value itself, by the estimate Recommendations rates with, so a meter and a weak-password finding agree.</summary>
[Trait("Level", "Unit")]
public sealed class PasswordStrengthTests
{
    [Fact]
    public void A_generated_password_rates_strong_and_a_common_one_weak()
    {
        using var generated = new SecretBuffer();
        PasswordGenerator.Append(PasswordRecipe.Default, generated);

        Assert.True(PasswordStrength.EstimateBits(generated.Value) >= PasswordStrength.GoodBits);
        Assert.True(PasswordStrength.EstimateBits("password123") < PasswordStrength.GoodBits);
        Assert.Equal(PasswordHealthCheck.StrongBits, PasswordStrength.GoodBits);
    }

    /// <summary>The estimate is of the value, not the recipe: a value that happens to repeat rates lower than its recipe's bits.</summary>
    [Fact]
    public void The_estimate_is_of_the_value_not_its_recipe()
    {
        Assert.True(PasswordStrength.EstimateBits("aaaaaaaaaaaaaaaaaaaa") < PasswordStrength.EstimateBits("q7#Lm2!vR9@xT4$kW8&p"));
    }

    [Theory]
    [InlineData(0u, PasswordStrengthLevel.Weak)]
    [InlineData(63u, PasswordStrengthLevel.Weak)]
    [InlineData(64u, PasswordStrengthLevel.Good)]
    [InlineData(99u, PasswordStrengthLevel.Good)]
    [InlineData(100u, PasswordStrengthLevel.Strong)]
    public void A_value_is_weak_where_Recommendations_flags_it_good_from_there_and_strong_from_100_bits(uint bits, PasswordStrengthLevel level)
    {
        Assert.Equal(level, PasswordStrength.LevelOf(bits));
        Assert.Equal(PasswordHealthCheck.StrongBits, PasswordStrength.GoodBits);
    }

    [Fact]
    public void An_empty_value_or_one_past_the_estimator_s_length_has_no_estimate()
    {
        Assert.Null(PasswordStrength.EstimateBits(string.Empty));
        Assert.Null(PasswordStrength.EstimateBits(new string('x', 257)));
        Assert.NotNull(PasswordStrength.EstimateBits(new string('x', 256)));
    }
}
