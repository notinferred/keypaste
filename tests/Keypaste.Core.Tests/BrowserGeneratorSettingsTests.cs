using Xunit;

namespace Keypaste.Core.Tests;

[Trait("Level", "Unit")]
public sealed class BrowserGeneratorSettingsTests
{
    private const string _all = "password length=20 upper lower digits symbols";

    [Fact]
    public void Every_choice_is_read()
    {
        Assert.True(BrowserGeneratorSettings.TryParse(_all + " no-lookalikes", out var password));
        Assert.Equal(PasswordRecipe.Default with { Length = 20, ExcludeLookalikes = true }, password.Characters);
        Assert.Null(password.Words);

        Assert.True(BrowserGeneratorSettings.TryParse("passphrase words=7 separator=_ capitals number", out var words));
        Assert.Equal(new PassphraseRecipe { WordCount = 7, Separator = '_', Capitalize = true, AddNumber = true }, words.Words);
    }

    [Theory]
    [InlineData("")]
    [InlineData("password")]
    [InlineData("password upper")]
    [InlineData("password length=20 length=30")]
    [InlineData("password length=20 upper upper")]
    [InlineData("password length=20 words=6")]
    [InlineData("password length=-5")]
    [InlineData("password length=9999")]
    [InlineData("password length=20  upper")]
    [InlineData("passphrase words=6 separator=-")]
    [InlineData("passphrase words=6 separator=. separator=_")]
    [InlineData("passphrase words=6 upper")]
    [InlineData("secret length=20")]
    [InlineData("password length=20 upper lower digits symbols no-lookalikes and a sentence the page itself wrote, sent along")]
    public void Anything_else_is_refused(string text) => Assert.False(BrowserGeneratorSettings.TryParse(text, out _));

    [Theory]
    [InlineData("", _all, 20, true, "")]
    [InlineData("minlength: 8; maxlength: 16; allowed: upper, lower, digit;", _all, 16, false, "min=8 max=16 upper lower digits")]
    [InlineData("minlength: 24;", "password length=12 lower", 24, false, "min=24 upper lower digits symbols")]
    public void A_choice_is_held_to_what_the_site_takes(string rules, string settings, int length, bool symbols, string limits)
    {
        var recipe = Recipe(rules, settings, out var said).Characters;

        Assert.Equal(length, recipe.Length);
        Assert.Equal(symbols, (recipe.Alphabet & PasswordAlphabet.Symbols) != 0);
        Assert.Equal(limits, said);
    }

    [Fact]
    public void A_kind_the_site_requires_comes_back_when_turned_off()
    {
        var recipe = Recipe("required: digit; required: upper; allowed: lower;", "password length=20 lower", out _).Characters;

        Assert.Equal(PasswordAlphabet.Lowercase | PasswordAlphabet.Uppercase | PasswordAlphabet.Digits, recipe.Alphabet);
    }

    [Theory]
    [InlineData("password length=20")]
    [InlineData("password length=20 symbols")]
    public void Kinds_the_site_takes_none_of_make_nothing(string settings) =>
        Assert.False(TryRecipe("allowed: lower, digit;", settings, out _, out _));

    [Theory]
    [InlineData("maxlength: 40;", "passphrase words=6", false)]
    [InlineData("maxlength: 64;", "passphrase words=6", true)]
    [InlineData("allowed: lower, digit;", "passphrase words=6", false)]
    [InlineData("required: digit;", "passphrase words=6", false)]
    [InlineData("required: lower; required: digit; required: upper; allowed: ascii-printable;", "passphrase words=6 capitals number", true)]
    [InlineData("required: lower; required: digit; allowed: ascii-printable;", "passphrase words=6", false)]
    [InlineData("max-consecutive: 2;", "passphrase words=6", false)]
    [InlineData("", "passphrase words=2", false)]
    public void A_passphrase_is_made_only_where_every_one_fits(string rules, string settings, bool made) =>
        Assert.Equal(made, TryRecipe(rules, settings, out _, out _));

    [Theory]
    [InlineData("minlength: 300;")]
    [InlineData("minlength: 30; maxlength: 10;")]
    public void Lengths_no_password_can_have_are_refused_with_a_reason(string rules)
    {
        Assert.True(BrowserGeneratorSettings.TryParse(_all, out var settings));

        Assert.False(PagePasswordRules.TryRecipe("unknown-site.example", rules, null, null, string.Empty, settings, out _, out _, out _, out var error));
        Assert.Contains("as long as they ask", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_passphrase_a_site_is_said_to_take_meets_its_rules()
    {
        var recipe = Recipe("maxlength: 66; required: upper; required: digit; allowed: lower, [-_];", "passphrase words=6 separator=_ capitals number", out _);

        for (var i = 0; i < 500; i++)
        {
            using var value = new SecretBuffer();
            PasswordGenerator.Append(recipe, value);
            Assert.InRange(value.Length, 1, 66);
            Assert.True(value.Value.ToArray().Any(char.IsAsciiDigit) && value.Value.ToArray().Any(char.IsAsciiLetterUpper));
        }
    }

    private static SecretRecipe Recipe(string rules, string settings, out string limits)
    {
        Assert.True(TryRecipe(rules, settings, out var recipe, out limits));
        return recipe;
    }

    private static bool TryRecipe(string rules, string text, out SecretRecipe recipe, out string limits)
    {
        Assert.True(BrowserGeneratorSettings.TryParse(text, out var settings));
        return PagePasswordRules.TryRecipe("unknown-site.example", rules, null, null, string.Empty, settings, out recipe, out limits, out _, out _);
    }
}
