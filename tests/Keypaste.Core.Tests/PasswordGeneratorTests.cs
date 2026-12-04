using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The password generator.
/// </summary>
/// <remarks>
/// <para>
/// A generator is easy to test vacuously: assert the length, assert two calls differ, ship. Neither
/// notices the bug that matters, which is a draw that is not uniform — a seeded generator, an
/// off-by-one on the alphabet slice, or somebody replacing <c>GetItems</c> with an index and a
/// <c>%</c>. So <see cref="Every_character_of_a_short_alphabet_comes_up_about_as_often"/> exists,
/// and it is deliberately a wide band rather than a chi-square: it is here to catch a broken draw,
/// not to fail once a fortnight on a fair one.
/// </para>
/// <para>
/// The other claim worth stating is the negative one:
/// <see cref="Nothing_outside_the_requested_alphabet_appears"/> is what stops a recipe quietly
/// producing a character that breaks a shell, which is the whole reason
/// <see cref="PasswordGenerator.Symbols"/> is a shorter list than ASCII punctuation.
/// </para>
/// </remarks>
[Trait("Level", "Unit")]
public sealed class PasswordGeneratorTests
{
    [Theory]
    [InlineData(PasswordGenerator.MinimumLength)]
    [InlineData(PasswordGenerator.DefaultLength)]
    [InlineData(PasswordGenerator.MaximumLength)]
    public void The_password_is_exactly_as_long_as_asked(int length)
    {
        var generated = Generate(PasswordRecipe.Default with { Length = length });

        Assert.Equal(length, generated.Length);
    }

    [Theory]
    [InlineData(PasswordAlphabet.Lowercase)]
    [InlineData(PasswordAlphabet.Digits)]
    [InlineData(PasswordAlphabet.Symbols)]
    [InlineData(PasswordAlphabet.Lowercase | PasswordAlphabet.Digits)]
    [InlineData(PasswordAlphabet.Default)]
    public void Nothing_outside_the_requested_alphabet_appears(PasswordAlphabet alphabet)
    {
        var recipe = PasswordRecipe.Default with { Alphabet = alphabet };
        var allowed = Allowed(alphabet, excludeLookalikes: false);

        for (var i = 0; i < 50; i++)
        {
            foreach (var c in Generate(recipe))
            {
                Assert.True(allowed.Contains(c, StringComparison.Ordinal), $"'{c}' is not in {alphabet}");
            }
        }
    }

    [Theory]
    [InlineData(PasswordAlphabet.Lowercase | PasswordAlphabet.Digits)]
    [InlineData(PasswordAlphabet.Uppercase | PasswordAlphabet.Symbols)]
    [InlineData(PasswordAlphabet.Default)]
    public void Every_requested_kind_of_character_is_present(PasswordAlphabet alphabet)
    {
        var recipe = PasswordRecipe.Default with { Alphabet = alphabet };

        // 500 rather than a handful: the discard-and-retry is what makes this true, and a
        // single-draw implementation passes a small sample most of the time.
        for (var i = 0; i < 500; i++)
        {
            var generated = Generate(recipe);

            foreach (var single in new[]
            {
                PasswordAlphabet.Lowercase,
                PasswordAlphabet.Uppercase,
                PasswordAlphabet.Digits,
                PasswordAlphabet.Symbols,
            })
            {
                if ((alphabet & single) == 0)
                {
                    continue;
                }

                Assert.Contains(generated, c => Allowed(single, excludeLookalikes: false).Contains(c, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void Excluding_lookalikes_removes_those_five_characters_and_no_others()
    {
        var recipe = PasswordRecipe.Default with { ExcludeLookalikes = true, Length = 64 };
        var seen = new HashSet<char>();

        for (var i = 0; i < 200; i++)
        {
            foreach (var c in Generate(recipe))
            {
                seen.Add(c);
            }
        }

        foreach (var lookalike in PasswordGenerator.Lookalikes)
        {
            Assert.DoesNotContain(lookalike, seen);
        }

        // The paired half: everything else is still reachable. Without it, an implementation that
        // excluded the whole of uppercase would pass the assertion above.
        var expected = Allowed(PasswordAlphabet.Default, excludeLookalikes: true);
        foreach (var c in expected)
        {
            Assert.Contains(c, seen);
        }
    }

    /// <summary>
    /// A draw over four characters lands roughly evenly, which a biased one does not.
    /// </summary>
    [Fact]
    public void Every_character_of_a_short_alphabet_comes_up_about_as_often()
    {
        // Digits with lookalikes excluded leaves 2..9, eight characters. Narrower than the default
        // alphabet, so a bias shows up in a sample this size rather than hiding in the noise.
        var recipe = new PasswordRecipe
        {
            Length = 200,
            Alphabet = PasswordAlphabet.Digits,
            ExcludeLookalikes = true,
        };

        var counts = new Dictionary<char, int>();
        const int Draws = 100;

        for (var i = 0; i < Draws; i++)
        {
            foreach (var c in Generate(recipe))
            {
                counts[c] = counts.TryGetValue(c, out var seen) ? seen + 1 : 1;
            }
        }

        var total = Draws * recipe.Length;
        var expected = total / 8.0;

        Assert.Equal(8, counts.Count);

        foreach (var (character, count) in counts)
        {
            Assert.True(
                count > expected * 0.8 && count < expected * 1.2,
                $"'{character}' came up {count} times out of {total}, expected about {expected:F0}");
        }
    }

    [Fact]
    public void Two_passwords_are_not_the_same_password()
    {
        Assert.NotEqual(Generate(PasswordRecipe.Default), Generate(PasswordRecipe.Default));
    }

    [Theory]
    [InlineData(PasswordGenerator.MinimumLength - 1)]
    [InlineData(PasswordGenerator.MaximumLength + 1)]
    [InlineData(0)]
    public void A_length_outside_the_bounds_is_refused_by_name(int length)
    {
        var refused = (PasswordRecipe.Default with { Length = length }).TryValidate(out var error);

        Assert.False(refused);
        Assert.Contains(PasswordGenerator.MinimumLength.ToString(System.Globalization.CultureInfo.InvariantCulture), error, StringComparison.Ordinal);
        Assert.Contains(PasswordGenerator.MaximumLength.ToString(System.Globalization.CultureInfo.InvariantCulture), error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_alphabet_is_refused_by_name()
    {
        var recipe = PasswordRecipe.Default with { Alphabet = PasswordAlphabet.None };

        Assert.False(recipe.TryValidate(out var error));
        Assert.NotEmpty(error);
        Assert.Throws<ArgumentException>(() => PasswordGenerator.Append(recipe, new SecretBuffer()));
    }

    [Fact]
    public void The_default_recipe_is_twenty_characters_of_everything()
    {
        Assert.Equal(20, PasswordRecipe.Default.Length);
        Assert.Equal(PasswordAlphabet.Default, PasswordRecipe.Default.Alphabet);
        Assert.False(PasswordRecipe.Default.ExcludeLookalikes);
        Assert.True(PasswordRecipe.Default.TryValidate(out _));
    }

    /// <summary>
    /// The default alphabet is the 85 characters the entropy claim in the remarks is counted from.
    /// </summary>
    /// <remarks>
    /// A documented "about 128 bits" is a claim, and a claim needs something that can
    /// hold it. Widening the symbol set later without revisiting that sentence fails here.
    /// </remarks>
    [Fact]
    public void The_default_alphabet_is_eighty_five_characters()
    {
        Assert.Equal(85, Allowed(PasswordAlphabet.Default, excludeLookalikes: false).Length);
    }

    /// <summary>
    /// The 128-bit claim is arithmetic on the alphabet, not a number typed beside it.
    /// </summary>
    /// <remarks>
    /// Paired with <see cref="The_default_alphabet_is_eighty_five_characters"/>: that one holds the
    /// alphabet to 85 characters, this one holds the figure to the alphabet, so widening the symbol
    /// set moves the number instead of leaving a stale sentence behind.
    /// </remarks>
    [Fact]
    public void The_default_recipe_is_about_a_hundred_and_twenty_eight_bits()
    {
        // Every kind must appear, which about one fair draw in twelve misses, so the figure is a little under 20 × log2(85).
        Assert.Equal((20 * Math.Log2(85)) + Math.Log2(PasswordRecipe.Default.Acceptance), PasswordRecipe.Default.Bits, precision: 9);
        Assert.InRange(PasswordRecipe.Default.Bits, 128.0, 128.2);

        // Narrowing the alphabet lowers it, so the figure is of the recipe and not of the length.
        Assert.True(
            (PasswordRecipe.Default with { Alphabet = PasswordAlphabet.Digits }).Bits
                < PasswordRecipe.Default.Bits);
        Assert.Equal(0, (PasswordRecipe.Default with { Alphabet = PasswordAlphabet.None }).Bits);
    }

    [Fact]
    public void The_shell_hostile_punctuation_is_not_generated()
    {
        foreach (var c in " '\"`\\$&<>|")
        {
            Assert.DoesNotContain(c, PasswordGenerator.Symbols);
        }
    }

    [Fact]
    public void The_generated_password_reaches_the_buffer_and_the_scratch_space_is_zeroed()
    {
        using var buffer = new SecretBuffer();

        PasswordGenerator.Append(PasswordRecipe.Default, buffer);

        Assert.Equal(PasswordGenerator.DefaultLength, buffer.Length);

        buffer.Dispose();
        Assert.True(buffer.IsZeroed);
    }

    [Theory]
    [InlineData(PasswordAlphabet.Uppercase)]
    [InlineData(PasswordAlphabet.Lowercase | PasswordAlphabet.Symbols)]
    [InlineData(PasswordAlphabet.Uppercase | PasswordAlphabet.Lowercase | PasswordAlphabet.Digits)]
    public void Each_kind_is_a_switch_of_its_own(PasswordAlphabet alphabet)
    {
        var recipe = PasswordRecipe.Default with { Alphabet = alphabet };

        for (var i = 0; i < 100; i++)
        {
            Assert.All(Generate(recipe), c => Assert.True((alphabet & PasswordGenerator.ClassOf(c)) != 0, $"'{c}' is outside {alphabet}"));
        }
    }

    [Fact]
    public void A_custom_symbol_set_is_the_only_punctuation_drawn_and_all_of_it_is_reachable()
    {
        var recipe = PasswordRecipe.Default with { Length = 64, SymbolSet = "$&\\\"" };
        var symbols = new HashSet<char>();

        for (var i = 0; i < 200; i++)
        {
            foreach (var c in Generate(recipe).Where(c => PasswordGenerator.ClassOf(c) == PasswordAlphabet.Symbols))
            {
                symbols.Add(c);
            }
        }

        Assert.Equal(new HashSet<char>("$&\\\""), symbols);
    }

    [Fact]
    public void Left_out_characters_never_appear_from_any_kind_and_the_rest_still_do()
    {
        const string LeftOut = "aeiouAEIOU02468!#";
        var recipe = PasswordRecipe.Default with { Length = 64, Excluded = LeftOut };
        var seen = new HashSet<char>();

        for (var i = 0; i < 200; i++)
        {
            seen.UnionWith(Generate(recipe));
        }

        Assert.Empty(seen.Intersect(LeftOut));
        Assert.Equal(Allowed(PasswordAlphabet.Default, excludeLookalikes: false).Except(LeftOut).ToHashSet(), seen);
    }

    /// <summary>Every draw meets the minimums, not most: 500 draws where one fair draw in about five would miss.</summary>
    [Fact]
    public void Minimum_digits_and_symbols_are_met_in_every_password()
    {
        var recipe = PasswordRecipe.Default with { Length = 16, MinimumDigits = 4, MinimumSymbols = 3 };

        for (var i = 0; i < 500; i++)
        {
            var generated = Generate(recipe);

            Assert.True(generated.Count(char.IsAsciiDigit) >= 4, $"{generated.Count(char.IsAsciiDigit)} digits in a password asking for 4");
            Assert.True(
                generated.Count(c => PasswordGenerator.Symbols.Contains(c, StringComparison.Ordinal)) >= 3,
                "fewer than 3 symbols in a password asking for 3");
        }
    }

    /// <summary>Over two characters, a fair draw of twelve repeats one three times about nine draws in ten.</summary>
    [Fact]
    public void A_run_limit_is_never_exceeded()
    {
        var recipe = new PasswordRecipe { Length = 12, Alphabet = PasswordAlphabet.Digits, Excluded = "23456789", MaximumRepeating = 2 };

        for (var i = 0; i < 300; i++)
        {
            var generated = Generate(recipe);

            Assert.DoesNotContain("000", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("111", generated, StringComparison.Ordinal);
        }
    }

    /// <summary>No sequence up or down the character codes runs longer than the limit: over three digits a fair draw breaks a limit of two most of the time.</summary>
    [Fact]
    public void A_sequence_limit_is_never_exceeded()
    {
        var recipe = new PasswordRecipe { Length = 10, Alphabet = PasswordAlphabet.Digits, Excluded = "3456789", MaximumSequential = 2 };

        for (var i = 0; i < 300; i++)
        {
            var generated = Generate(recipe);

            Assert.DoesNotContain("012", generated, StringComparison.Ordinal);
            Assert.DoesNotContain("210", generated, StringComparison.Ordinal);
        }
    }

    /// <summary>Discarding draws narrows what a recipe yields, so its bits are the alphabet's less the base-2 logarithm of one over the share kept.</summary>
    [Fact]
    public void Discarded_draws_are_taken_off_the_bits()
    {
        var plain = PasswordRecipe.Default with { Length = 16 };
        var minimums = plain with { MinimumDigits = 4 };

        Assert.Equal((16 * Math.Log2(85)) + Math.Log2(minimums.Acceptance), minimums.Bits, precision: 9);
        Assert.True(minimums.Bits < plain.Bits - 1, $"{minimums.Bits} is not well below {plain.Bits}");
    }

    /// <summary>A recipe nothing can meet, or that a fair draw would almost never meet, is refused with what to change, and generates nothing.</summary>
    [Theory]
    [InlineData("the minimums need at least 21 characters", 20, PasswordAlphabet.Default, null, null, 18, 0)]
    [InlineData("a minimum of digits needs digits turned on", 20, PasswordAlphabet.Lowercase, null, null, 2, 0)]
    [InlineData("a minimum of symbols needs symbols turned on", 20, PasswordAlphabet.Lowercase, null, null, 0, 2)]
    [InlineData("a symbol set takes printable punctuation only, and 'a' is not", 20, PasswordAlphabet.Default, "!a", null, 0, 0)]
    [InlineData("a symbol set takes printable punctuation only, and a space is not", 20, PasswordAlphabet.Default, "! ", null, 0, 0)]
    [InlineData("the symbol set is empty", 20, PasswordAlphabet.Default, "", null, 0, 0)]
    [InlineData("every one of the digits is left out", 20, PasswordAlphabet.Default, null, "0123456789", 0, 0)]
    [InlineData("rarely meets these minimums", 20, PasswordAlphabet.Default, null, null, 15, 0)]
    [InlineData("cannot be negative", 20, PasswordAlphabet.Default, null, null, -1, 0)]
    public void An_unmeetable_recipe_is_refused_by_reason(string reason, int length, PasswordAlphabet alphabet, string? symbols, string? excluded, int minimumDigits, int minimumSymbols)
    {
        var recipe = new PasswordRecipe
        {
            Length = length,
            Alphabet = alphabet,
            SymbolSet = symbols,
            Excluded = excluded,
            MinimumDigits = minimumDigits,
            MinimumSymbols = minimumSymbols,
        };

        Assert.False(recipe.TryValidate(out var error));
        Assert.Contains(reason, error, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => PasswordGenerator.Append(recipe, new SecretBuffer()));
    }

    /// <summary>The acceptance figure the refusal rests on is the counted share, checked here against a sample.</summary>
    [Fact]
    public void The_acceptance_of_a_minimum_matches_what_a_fair_draw_meets()
    {
        var recipe = PasswordRecipe.Default with { Length = 12, MinimumDigits = 3 };
        var plain = PasswordRecipe.Default with { Length = 12 };
        var met = 0;
        const int Draws = 20_000;

        for (var i = 0; i < Draws; i++)
        {
            var draw = RandomNumberGenerator.GetItems<char>(plain.Characters(), 12);

            if (draw.Count(char.IsAsciiDigit) >= 3
                && draw.Any(char.IsAsciiLetterLower)
                && draw.Any(char.IsAsciiLetterUpper)
                && draw.Any(c => PasswordGenerator.Symbols.Contains(c, StringComparison.Ordinal)))
            {
                met++;
            }
        }

        Assert.InRange((double)met / Draws, recipe.Acceptance - 0.02, recipe.Acceptance + 0.02);
    }

    private static string Generate(PasswordRecipe recipe)
    {
        var destination = new char[recipe.Length];
        PasswordGenerator.Fill(recipe, destination);
        return new string(destination);
    }

    private static string Allowed(PasswordAlphabet alphabet, bool excludeLookalikes)
    {
        var everything = new StringBuilder();

        Append(PasswordAlphabet.Lowercase, "abcdefghijklmnopqrstuvwxyz");
        Append(PasswordAlphabet.Uppercase, "ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        Append(PasswordAlphabet.Digits, "0123456789");
        Append(PasswordAlphabet.Symbols, PasswordGenerator.Symbols);

        return everything.ToString();

        void Append(PasswordAlphabet flag, string characters)
        {
            if ((alphabet & flag) == 0)
            {
                return;
            }

            foreach (var c in characters)
            {
                if (!excludeLookalikes || !PasswordGenerator.Lookalikes.Contains(c, StringComparison.Ordinal))
                {
                    everything.Append(c);
                }
            }
        }
    }
}
