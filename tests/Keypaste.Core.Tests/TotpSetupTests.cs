using Keypaste.Core.Totp;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A one-time code pasted where its setup key belongs is refused in words about the code, never kept as a seed: digits 2 to 7
/// are base32 too, so a code of them would otherwise make a TOTP that matches nothing the site checks.
/// </summary>
[Trait("Level", "Unit")]
public sealed class TotpSetupTests
{
    private const string _looksLikeACode =
        "That looks like a one-time code, which changes every 30 seconds. Paste the setup key or otpauth://totp/ link the site showed when you turned on two-factor sign-in.";

    [Theory]
    [InlineData("234567")]
    [InlineData("222333")]
    [InlineData("123456")]
    [InlineData("2345")]
    [InlineData("23456")]
    [InlineData("2345672")]
    [InlineData("23456723")]
    [InlineData("234 567")]
    [InlineData(" 234-567 ")]
    [InlineData("2345672345")]
    public void A_code_of_4_to_10_digits_is_refused_as_a_one_time_code(string pasted)
    {
        Assert.False(TotpSetup.IsAccepted(pasted, out var refusal));
        Assert.Equal(_looksLikeACode, refusal);
        Assert.Null(TotpSetup.Compose(pasted, "GitHub", out _));
    }

    [Theory]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ")]
    [InlineData("gezd gnbv gy3t qojq")]
    [InlineData("otpauth://totp/GitHub?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ")]
    public void A_setup_key_or_link_is_still_accepted(string setup) =>
        Assert.True(TotpSetup.IsAccepted(setup, out _));

    [Theory]
    [InlineData("234567")]
    [InlineData("23456723")]
    [InlineData("123456")]
    public void A_one_time_code_field_holding_a_code_is_refused_as_one_naming_the_field(string value)
    {
        Assert.Null(TotpSpec.FromField(value, "Backup code", out var refusal));
        Assert.Equal("The Backup code field holds a one-time code, which changes every 30 seconds, rather than the setup key that makes them.", refusal);
    }

    [Theory]
    [InlineData("234567", true)]
    [InlineData("1234567890", true)]
    [InlineData("12 34", true)]
    [InlineData("123", false)]
    [InlineData("12345678901", false)]
    [InlineData("JBSWY3DP", false)]
    [InlineData("", false)]
    public void Only_4_to_10_digits_look_like_a_code(string text, bool looks) =>
        Assert.Equal(looks, TotpSetup.LooksLikeACode(text));
}
