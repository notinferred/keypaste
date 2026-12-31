using System.Text.Json;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The <c>passwordrules</c> syntax and the recipe that meets a site's rules, tested on the rules sites really publish:
/// every entry of the bundled <c>password-rules.json</c>, read from the vendored file.
/// </summary>
/// <remarks>
/// The oracle is <see cref="Admits"/>, which checks a password against the parsed rules directly: length, allowed
/// characters, one of each required set and the run limit. It shares nothing with how the recipe is built, so a mapping
/// that drops a rule fails here even where the recipe validates.
/// </remarks>
[Trait("Level", "Unit")]
public sealed class PasswordRulesTests
{
    [Fact]
    public void Rules_parse_into_lengths_required_sets_and_the_allowed_characters()
    {
        Assert.True(PasswordRules.TryParse("minlength: 10; maxlength: 20; required: lower; required: digit; allowed: [-_]; max-repeating: 2; max-sequential: 3;", out var rules, out var error), error);

        Assert.Equal(10, rules.MinimumLength);
        Assert.Equal(20, rules.MaximumLength);
        Assert.Equal((2, 3), (rules.MaximumRepeating, rules.MaximumSequential));
        Assert.Equal(["abcdefghijklmnopqrstuvwxyz", "0123456789"], rules.Required);
        Assert.Equal("-0123456789_abcdefghijklmnopqrstuvwxyz", rules.Allowed);
    }

    /// <summary>In <c>[…]</c> Apple's parser counts a <c>-</c> only first and a <c>]</c> only doubled at the end, and so does this one.</summary>
    [Theory]
    [InlineData("required: [-!@];", "!-@")]
    [InlineData("required: [!-@];", "!@")]
    [InlineData("required: [!@]];", "!@]")]
    [InlineData("required: [:;\"'?,./.]];", "\"',./:;?]")]
    [InlineData("required: [!£$];", "!$")]
    public void A_custom_class_reads_as_Apple_s_parser_reads_it(string text, string expected)
    {
        Assert.True(PasswordRules.TryParse(text, out var rules, out var error), error);
        Assert.Equal(expected, Assert.Single(rules.Required));
    }

    [Fact]
    public void With_nothing_required_or_allowed_any_printable_ASCII_is_allowed_and_unknown_rules_are_ignored()
    {
        Assert.True(PasswordRules.TryParse("minlength: 8; future-rule: 3; required: future-class;", out var rules, out var error), error);

        Assert.Empty(rules.Required);
        Assert.Equal(95, rules.Allowed.Length);
    }

    [Fact]
    public void Repeated_lengths_keep_the_strictest()
    {
        Assert.True(PasswordRules.TryParse("minlength: 8; minlength: 12; maxlength: 30; maxlength: 16; max-repeating: 3; max-repeating: 2", out var rules, out var error), error);

        Assert.Equal((12, 16, 2), (rules.MinimumLength, rules.MaximumLength, rules.MaximumRepeating));
    }

    /// <summary>Apple's parser reads the older <c>max-consecutive</c> as both <c>max-repeating</c> and <c>max-sequential</c>, the strictest of each kept.</summary>
    [Fact]
    public void Max_consecutive_limits_both_repeats_and_sequences()
    {
        Assert.True(PasswordRules.TryParse("max-consecutive: 3; max-sequential: 2", out var rules, out var error), error);

        Assert.Equal((3, 2), (rules.MaximumRepeating, rules.MaximumSequential));
    }

    /// <summary>Apple's parser drops a rule whose number is zero or past 2^53 rather than refusing the rules, and so does this one.</summary>
    [Theory]
    [InlineData("minlength: 10; maxlength: 0;")]
    [InlineData("minlength: 10; maxlength: 99999999999999999999;")]
    public void A_zero_or_huge_number_drops_its_rule(string text)
    {
        Assert.True(PasswordRules.TryParse(text, out var rules, out var error), error);

        Assert.Null(rules.MaximumLength);
        Assert.True(rules.TryRecipe(null, out var recipe, out error), error);
        Assert.Equal(PasswordRecipe.DefaultLength, recipe.Length);
    }

    /// <summary>A number past an int but within 2^53 Apple's parser keeps, so a maximum that large is no limit.</summary>
    [Fact]
    public void A_maximum_past_an_int_is_no_limit()
    {
        Assert.True(PasswordRules.TryParse("maxlength: 3000000000;", out var rules, out var error), error);
        Assert.True(rules.TryRecipe(null, out var recipe, out error), error);
        Assert.Equal(PasswordRecipe.DefaultLength, recipe.Length);
    }

    [Theory]
    [InlineData("minlength: ten;", "'minlength' needs a whole number")]
    [InlineData("required: [abc", "never closed")]
    [InlineData("12;", "expected a rule")]
    public void A_typo_is_an_error_naming_it(string text, string reason)
    {
        Assert.False(PasswordRules.TryParse(text, out _, out var error));
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("minlength: 4; maxlength: 4;", "at most 4 characters")]
    [InlineData("minlength: 300;", "no password keypaste generates meets")]
    [InlineData("allowed: upper, lower; required: [ABC];", "require one of 'ABC'")]
    public void Rules_no_generated_password_can_meet_are_refused_with_the_reason(string text, string reason)
    {
        Assert.True(PasswordRules.TryParse(text, out var rules, out var error), error);
        Assert.False(rules.TryRecipe(null, out _, out error));
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_length_asked_for_must_be_one_the_rules_allow()
    {
        Assert.True(PasswordRules.TryParse("minlength: 10; maxlength: 16;", out var rules, out _));

        Assert.True(rules.TryRecipe(null, out var fitted, out _));
        Assert.Equal(16, fitted.Length);
        Assert.True(rules.TryRecipe(12, out var asked, out _));
        Assert.Equal(12, asked.Length);
        Assert.False(rules.TryRecipe(20, out _, out var error));
        Assert.Contains("10 to 16", error, StringComparison.Ordinal);
    }

    /// <summary>Where a site allows every symbol, the recipe keeps to keypaste's own, which break no shell; where it allows others only, it uses those.</summary>
    [Fact]
    public void Symbols_prefer_keypaste_s_own_and_fall_back_to_the_site_s()
    {
        Assert.True(PasswordRules.TryParse("required: special;", out var everything, out _));
        Assert.True(everything.TryRecipe(null, out var safe, out _));
        Assert.Null(safe.SymbolSet);

        Assert.True(PasswordRules.TryParse("required: lower; required: [$&];", out var hostile, out _));
        Assert.True(hostile.TryRecipe(null, out var theirs, out _));
        Assert.Equal("$&", theirs.SymbolSet);
    }

    /// <summary>
    /// Every site in the bundled file either gets passwords that meet its rules, by the oracle, or a refusal saying why;
    /// and refusals are the few sites that allow fewer than eight characters or ask what no class guarantees.
    /// </summary>
    [Fact]
    public void Every_bundled_site_s_rules_are_met_or_refused_with_a_reason()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(VendoredRules()));
        List<string> refused = [];
        var sites = 0;

        foreach (var site in document.RootElement.EnumerateObject())
        {
            sites++;
            var text = site.Value.GetProperty("password-rules").GetString()!;

            Assert.True(PasswordRules.TryParse(text, out var rules, out var error), $"{site.Name}: {error}");

            if (!rules.TryRecipe(null, out var recipe, out error))
            {
                Assert.NotEmpty(error);
                refused.Add($"{site.Name}: {error}");
                continue;
            }

            for (var i = 0; i < 5; i++)
            {
                var password = new char[recipe.Length];
                PasswordGenerator.Fill(recipe, password);
                Assert.True(Admits(rules, password, out var broken), $"{site.Name} ({text}) refuses {new string(password)}: {broken}");
            }
        }

        Assert.True(sites > 400, $"the bundled file has only {sites} sites");
        Assert.True(refused.Count <= 10, $"{refused.Count} sites refused:\n{string.Join('\n', refused)}");
    }

    /// <summary>Real entries, by name, so a regression names the site.</summary>
    [Theory]
    [InlineData("accor.com")]
    [InlineData("ebrap.org")]
    [InlineData("amnh.org")]
    [InlineData("savemart.com")]
    public void A_real_site_s_rules_shape_every_password(string site)
    {
        Assert.True(SitePasswordRules.TryFind(site, out _, out var text));
        Assert.True(PasswordRules.TryParse(text, out var rules, out var error), error);
        Assert.True(rules.TryRecipe(null, out var recipe, out error), error);

        for (var i = 0; i < 200; i++)
        {
            var password = new char[recipe.Length];
            PasswordGenerator.Fill(recipe, password);
            Assert.True(Admits(rules, password, out var broken), $"{text} refuses {new string(password)}: {broken}");
        }
    }

    internal static string VendoredRules()
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "keypaste.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar))
                ?? throw new InvalidOperationException("this test must run from inside a checkout");
        }

        return Path.Combine(directory, "third_party", "apple-password-rules", "password-rules.json");
    }

    private static bool Admits(PasswordRules rules, ReadOnlySpan<char> password, out string broken)
    {
        broken = string.Empty;

        if (password.Length < (rules.MinimumLength ?? 0) || password.Length > (rules.MaximumLength ?? int.MaxValue))
        {
            broken = "its length";
        }

        foreach (var c in password)
        {
            if (!rules.Allowed.Contains(c, StringComparison.Ordinal))
            {
                broken = $"'{c}' is not allowed";
            }
        }

        foreach (var required in rules.Required)
        {
            if (password.IndexOfAny(required) < 0)
            {
                broken = $"none of '{required}'";
            }
        }

        for (int i = 0, run = 0; i < password.Length; i++)
        {
            run = i > 0 && password[i] == password[i - 1] ? run + 1 : 1;

            if (run > (rules.MaximumRepeating ?? int.MaxValue))
            {
                broken = $"{run} of one character in a row";
            }
        }

        // A sequence is "abc", "321" or "+,-": each character one code after, or before, the one before it.
        for (int i = 0, run = 0, step = 0; i < password.Length; i++)
        {
            var difference = i > 0 ? password[i] - password[i - 1] : 0;
            run = difference is 1 or -1 && difference == step ? run + 1 : difference is 1 or -1 ? 2 : 1;
            step = difference;

            if (run > (rules.MaximumSequential ?? int.MaxValue))
            {
                broken = $"a sequence of {run}";
            }
        }

        return broken.Length == 0;
    }

    /// <summary>The share of draws holding every kind is what counting the draws that miss some kinds gives, at every length the generator offers.</summary>
    [Fact]
    public void The_share_of_draws_with_every_kind_is_exact_at_every_length()
    {
        var kinds = PasswordRecipe.Classes.Select(kind => PasswordRecipe.Default.Characters(kind).Length).ToArray();
        double all = kinds.Sum();

        for (var length = PasswordRecipe.MinimumLength; length <= PasswordRecipe.MaximumLength; length++)
        {
            var share = 0.0;

            for (var missed = 0; missed < 1 << kinds.Length; missed++)
            {
                var left = all - kinds.Where((_, kind) => (missed & (1 << kind)) != 0).Sum();
                share += (int.PopCount(missed) % 2 == 0 ? 1 : -1) * Math.Pow(left / all, length);
            }

            Assert.Equal(share, (PasswordRecipe.Default with { Length = length }).Acceptance, 1e-9);
        }
    }
}
