using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A browser's generated password: the page's own rules first, then the bundled library's for its site, then its pattern when
/// simple, then keypaste's default, each held to the field's lengths (THREATS.md T-70).
/// </summary>
[Trait("Level", "Unit")]
public sealed class PagePasswordRulesTests
{
    [Theory]
    [InlineData("[a-z0-9]{8,10}", "allowed: lower, digit; minlength: 8; maxlength: 10;")]
    [InlineData("^[A-Za-z0-9!@#]{12,}$", "allowed: upper, lower, digit, [!@#]; minlength: 12;")]
    [InlineData("(?=.*\\d)(?=.*[a-z])(?=.*[A-Z]).{8,}", "required: digit; required: lower; required: upper; allowed: ascii-printable; minlength: 8;")]
    [InlineData("\\d{6}", "allowed: digit; minlength: 6; maxlength: 6;")]
    [InlineData("[a-f0-9]+", "allowed: digit, [abcdef]; minlength: 1;")]
    [InlineData("[\\-_a-z]{8,64}", "allowed: lower, [-_]; minlength: 8; maxlength: 64;")]
    public void A_simple_pattern_reads_as_rules(string pattern, string rules)
    {
        Assert.True(PagePasswordRules.TryConvertPattern(pattern, out var converted));
        Assert.Equal(rules, converted);
        Assert.True(PasswordRules.TryParse(converted, out _, out var error), error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[^a-z]{8}")]
    [InlineData("(abc|def)")]
    [InlineData("[a-z]{8")]
    [InlineData("[a-z]{9,8}")]
    [InlineData("[a-z]{8}x")]
    [InlineData("[é]{8}")]
    public void Any_other_pattern_is_left_to_the_default(string pattern) =>
        Assert.False(PagePasswordRules.TryConvertPattern(pattern, out _));

    [Fact]
    public void The_page_s_rules_come_before_the_library_s_for_its_site_and_the_field_s_lengths_narrow_either()
    {
        Assert.True(PagePasswordRules.TryRecipe("apple.com", "allowed: digit;", null, 12, string.Empty, out var page, out var pageSource, out _));
        Assert.True(PagePasswordRules.TryRecipe("idmsa.apple.com", string.Empty, null, null, string.Empty, out _, out var librarySource, out _));

        Assert.Equal((12, PasswordAlphabet.Digits), (page.Length, page.Alphabet));
        Assert.Equal("the page's rules", pageSource);
        Assert.Equal("apple.com's rules in keypaste's library", librarySource);
    }

    [Fact]
    public void A_field_too_short_for_keypaste_s_shortest_password_gets_none()
    {
        Assert.False(PagePasswordRules.TryRecipe("shop.example", string.Empty, null, PasswordGenerator.MinimumLength - 1, string.Empty, out _, out _, out var error));
        Assert.Contains("at most", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_stated_is_keypaste_s_default()
    {
        Assert.True(PagePasswordRules.TryRecipe("shop.example", " ", null, null, "(unreadable|pattern)", out var recipe, out var source, out _));
        Assert.Equal(PasswordRecipe.Default, recipe);
        Assert.Equal("keypaste's default", source);
    }
}
