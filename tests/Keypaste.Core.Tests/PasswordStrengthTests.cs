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

        Assert.True(PasswordStrength.EstimateBits(generated.Value) >= PasswordStrength.StrongBits);
        Assert.True(PasswordStrength.EstimateBits("password123") < PasswordStrength.StrongBits);
        Assert.Equal(PasswordHealthCheck.StrongBits, PasswordStrength.StrongBits);
    }

    /// <summary>The estimate is of the value, not the recipe: a value that happens to repeat rates lower than its recipe's bits.</summary>
    [Fact]
    public void The_estimate_is_of_the_value_not_its_recipe()
    {
        Assert.True(PasswordStrength.EstimateBits("aaaaaaaaaaaaaaaaaaaa") < PasswordStrength.EstimateBits("q7#Lm2!vR9@xT4$kW8&p"));
    }

    [Fact]
    public void An_empty_value_or_one_past_the_estimator_s_length_has_no_estimate()
    {
        Assert.Null(PasswordStrength.EstimateBits(string.Empty));
        Assert.Null(PasswordStrength.EstimateBits(new string('x', 257)));
        Assert.NotNull(PasswordStrength.EstimateBits(new string('x', 256)));
    }
}
