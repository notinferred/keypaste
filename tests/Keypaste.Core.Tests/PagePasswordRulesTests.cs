using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A browser's generated password: the page's own rules first, then the bundled library's for its site, then its pattern when
/// simple, then keypaste's default, each held to the field's lengths.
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
        var page = Read("allowed: digit;", host: "apple.com", maxLength: 12).Start!.Value.Characters;
        var library = Read(string.Empty, host: "idmsa.apple.com");

        Assert.Equal((12, PasswordAlphabet.Digits), (page.Length, page.Alphabet));
        Assert.NotNull(library.Start);
    }

    [Fact]
    public void A_field_too_short_for_keypaste_s_shortest_password_gets_none()
    {
        Assert.False(PagePasswordRules.TryRead("shop.example", string.Empty, null, PasswordGenerator.MinimumLength - 1, string.Empty, out _, out var error));
        Assert.Contains("at most", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_stated_leaves_the_person_s_own_settings()
    {
        var limits = Read(" ", pattern: "(unreadable|pattern)");

        Assert.Null(limits.Start);
        Assert.Null(limits.WhyNot(Password(64)));
        Assert.Null(limits.WhyNot(Words(12)));
    }

    [Theory]
    [InlineData("maxlength: 16;", 20, PasswordAlphabet.Uppercase | PasswordAlphabet.Lowercase | PasswordAlphabet.Digits | PasswordAlphabet.Symbols, "this site takes at most 16 characters")]
    [InlineData("minlength: 24;", 20, PasswordAlphabet.Uppercase | PasswordAlphabet.Lowercase | PasswordAlphabet.Digits | PasswordAlphabet.Symbols, "this site takes at least 24 characters")]
    [InlineData("allowed: lower, digit;", 20, PasswordAlphabet.Lowercase | PasswordAlphabet.Symbols, "this site takes no symbols")]
    [InlineData("required: digit; allowed: lower;", 20, PasswordAlphabet.Lowercase, "this site needs digits")]
    [InlineData("minlength: 8; maxlength: 16; allowed: lower, digit;", 16, PasswordAlphabet.Lowercase, null)]
    public void A_password_the_site_refuses_says_why(string rules, int length, PasswordAlphabet alphabet, string? why) =>
        Assert.Equal(why, Read(rules).WhyNot(SecretRecipe.For(PasswordRecipe.Default with { Length = length, Alphabet = alphabet })));

    [Theory]
    [InlineData("allowed: upper, lower, digit, [-_];", null, "this site doesn't take !")]
    [InlineData("allowed: upper, lower, digit, [-_];", "-_", null)]
    [InlineData("required: [-_]; allowed: ascii-printable;", null, "this site needs symbols")]
    public void Characters_the_site_refuses_are_said_though_it_takes_others_of_their_kind(string rules, string? symbols, string? why) =>
        Assert.Equal(why, Read(rules).WhyNot(SecretRecipe.For(PasswordRecipe.Default with { SymbolSet = symbols })));

    [Theory]
    [InlineData("allowed: lower, digit;")]
    [InlineData("minlength: 8; maxlength: 12; required: upper; allowed: lower, [-_];")]
    [InlineData("minlength: 40;")]
    public void Where_the_generator_starts_is_never_refused(string rules)
    {
        var limits = Read(rules);

        Assert.Null(limits.WhyNot(limits.Start!.Value));
    }

    [Theory]
    [InlineData("maxlength: 40;", false, false)]
    [InlineData("maxlength: 64;", false, true)]
    [InlineData("allowed: lower, digit;", false, false)]
    [InlineData("required: digit;", false, false)]
    [InlineData("required: lower; required: digit; required: upper; allowed: ascii-printable;", true, true)]
    [InlineData("required: lower; required: digit; allowed: ascii-printable;", false, false)]
    [InlineData("max-consecutive: 2;", false, false)]
    public void A_passphrase_is_made_only_where_every_one_fits(string rules, bool capitalsAndNumber, bool made) =>
        Assert.Equal(made, Read(rules).WhyNot(Words(6, capitalsAndNumber)) is null);

    [Fact]
    public void Every_passphrase_a_site_is_said_to_take_meets_its_rules()
    {
        var recipe = SecretRecipe.For(new PassphraseRecipe { WordCount = 6, Separator = '_', Capitalize = true, AddNumber = true });
        Assert.Null(Read("maxlength: 66; required: upper; required: digit; allowed: lower, [-_];").WhyNot(recipe));

        for (var i = 0; i < 500; i++)
        {
            using var value = new SecretBuffer();
            PasswordGenerator.Append(recipe, value);
            Assert.InRange(value.Length, 1, 66);
            Assert.True(value.Value.ToArray().Any(char.IsAsciiDigit) && value.Value.ToArray().Any(char.IsAsciiLetterUpper));
        }
    }

    /// <summary>These rules make about half of what the generator gives hold <c>%word%</c>, which keypaste refuses to save.</summary>
    [Fact]
    public void A_made_password_is_never_one_keypaste_refuses_to_save()
    {
        var recipe = Read("minlength: 40; maxlength: 40; required: lower; required: [%];").Start!.Value;

        for (var i = 0; i < 20; i++)
        {
            using var value = new SecretBuffer();
            PasswordGenerator.Make(recipe, value);
            Assert.Equal(40, value.Length);
            Assert.False(KeePassPlaceholders.StandsForAnotherValue(new string(value.Value)));
        }
    }

    private static SecretRecipe Password(int length) => SecretRecipe.For(PasswordRecipe.Default with { Length = length });

    private static SecretRecipe Words(int count, bool capitalsAndNumber = false) =>
        SecretRecipe.For(new PassphraseRecipe { WordCount = count, Separator = PasswordGenerator.DefaultSeparator, Capitalize = capitalsAndNumber, AddNumber = capitalsAndNumber });

    private static PagePasswordLimits Read(string rules, string host = "unknown-site.example", int? maxLength = null, string pattern = "")
    {
        Assert.True(PagePasswordRules.TryRead(host, rules, null, maxLength, pattern, out var limits, out var error), error);
        return limits;
    }
}
