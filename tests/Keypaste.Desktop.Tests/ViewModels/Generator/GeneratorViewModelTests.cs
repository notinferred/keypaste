using Keypaste.Core;
using Keypaste.Desktop.ViewModels.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Generator;

/// <summary>
/// The generator choice both new-secret forms share.
/// </summary>
/// <remarks>
/// The list's provenance, its size and the entropy per word must be readable where
/// somebody chooses a count. On a screen that means two lines beside the control, and it means
/// they move when the count moves — a figure that only updates on reopen is a figure somebody
/// chose against.
/// </remarks>
[Trait("Level", "Unit")]
public sealed class GeneratorViewModelTests
{
    [Fact]
    public void The_default_choice_is_the_twenty_character_password_the_app_already_generated()
    {
        var generator = new GeneratorViewModel();

        Assert.False(generator.UseWords);
        Assert.True(generator.UseCharacters);
        Assert.Equal(SecretRecipeKind.Characters, generator.Recipe?.Kind);
        Assert.Equal("20-character password", generator.Recipe?.Describe("password"));
        Assert.Null(generator.Error);
    }

    [Fact]
    public void The_default_character_options_are_the_core_s_default_recipe()
    {
        var generator = new GeneratorViewModel();

        Assert.Equal(PasswordGenerator.DefaultLength, generator.Length);
        Assert.True(generator.Uppercase);
        Assert.True(generator.Lowercase);
        Assert.True(generator.Digits);
        Assert.True(generator.Symbols);
        Assert.Equal(PasswordGenerator.Symbols, generator.SymbolSet);
        Assert.Empty(generator.LeaveOut);
        Assert.Equal(0, generator.MinimumDigits);
        Assert.Equal(0, generator.MinimumSymbols);
        Assert.False(generator.IsAdvancedOpen);
        Assert.Equal(SecretRecipe.Default, generator.Recipe);
    }

    [Fact]
    public void The_character_options_make_the_recipe_the_core_generates()
    {
        var generator = new GeneratorViewModel { Length = 32, Symbols = false, LeaveOut = PasswordGenerator.Lookalikes };

        Assert.Equal("32-character password", generator.Recipe?.Describe("password"));
        Assert.Equal(PasswordAlphabet.Uppercase | PasswordAlphabet.Lowercase | PasswordAlphabet.Digits, generator.Recipe!.Value.Characters.Alphabet);
        Assert.Equal(PasswordGenerator.Lookalikes, generator.Recipe!.Value.Characters.Excluded);
        Assert.Null(generator.Error);
    }

    [Fact]
    public void Advanced_makes_the_symbols_the_characters_left_out_and_the_minimums_of_the_recipe()
    {
        var generator = new GeneratorViewModel { SymbolSet = "!-_", LeaveOut = "0O", MinimumDigits = 2, MinimumSymbols = 3 };
        var recipe = generator.Recipe!.Value.Characters;

        Assert.Equal("!-_", recipe.SymbolSet);
        Assert.Equal("0O", recipe.Excluded);
        Assert.Equal(2, recipe.MinimumDigits);
        Assert.Equal(3, recipe.MinimumSymbols);
        Assert.True(generator.IsAdvancedOpen);

        generator.IsAdvancedOpen = false;

        Assert.True(generator.IsAdvancedOpen);
    }

    [Fact]
    public void Advanced_stays_folded_until_opened_and_folds_again_once_nothing_in_it_is_set()
    {
        var generator = new GeneratorViewModel();

        Assert.False(generator.IsAdvancedOpen);

        generator.IsAdvancedOpen = true;
        Assert.True(generator.IsAdvancedOpen);

        generator.IsAdvancedOpen = false;
        Assert.False(generator.IsAdvancedOpen);
    }

    [Fact]
    public void Minimums_the_core_cannot_meet_offer_no_recipe_and_say_the_length_they_need()
    {
        var generator = new GeneratorViewModel { Length = 8, MinimumDigits = 5, MinimumSymbols = 5 };
        Assert.False((PasswordRecipe.Default with { Length = 8, MinimumDigits = 5, MinimumSymbols = 5 }).TryValidate(out _));

        // A–Z and a–z once each, five digits and five symbols: twelve, as A16's too-strict state says it.
        Assert.Null(generator.Recipe);
        Assert.Equal("The minimums need 12 characters.", generator.Error);
    }

    [Fact]
    public void A_passphrase_takes_its_capitals_and_number()
    {
        var generator = new GeneratorViewModel { UseWords = true, Capitalize = true, AddNumber = true, Separator = "_" };
        var recipe = generator.Recipe!.Value.Words;

        Assert.True(recipe.Capitalize);
        Assert.True(recipe.AddNumber);
        Assert.Equal('_', recipe.Separator);
    }

    [Fact]
    public void Remembered_settings_come_back_as_they_were_kept()
    {
        var characters = SecretRecipe.For(new PasswordRecipe
        {
            Length = 24,
            Alphabet = PasswordAlphabet.Lowercase | PasswordAlphabet.Digits | PasswordAlphabet.Symbols,
            SymbolSet = "#$",
            Excluded = "l",
            ExcludeLookalikes = true,
            MinimumDigits = 2,
        });
        var generator = new GeneratorViewModel();

        generator.TakeRecipe(characters);

        Assert.False(generator.Uppercase);
        Assert.True(generator.Lowercase);
        Assert.Equal("#$", generator.SymbolSet);
        Assert.Equal("lI1O0", generator.LeaveOut);
        Assert.True(generator.IsAdvancedOpen);
        Assert.Equal(24, generator.Recipe!.Value.Characters.Length);
        Assert.Equal(2, generator.Recipe!.Value.Characters.MinimumDigits);

        var words = SecretRecipe.For(PassphraseRecipe.Default with { WordCount = 8, Separator = '_', Capitalize = true, AddNumber = true });
        generator.TakeRecipe(words);

        Assert.Equal(words, generator.Recipe);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void Any_one_kind_of_character_is_enough(bool upper, bool lower, bool digits, bool symbols)
    {
        var generator = new GeneratorViewModel { Uppercase = upper, Lowercase = lower, Digits = digits, Symbols = symbols };

        Assert.NotNull(generator.Recipe);
        Assert.Null(generator.Error);
    }

    [Fact]
    public void Turning_every_kind_of_character_off_offers_no_recipe_and_shows_the_core_s_reason()
    {
        var generator = new GeneratorViewModel { Uppercase = false, Lowercase = false, Digits = false, Symbols = false };
        new PasswordRecipe { Length = generator.Length, Alphabet = PasswordAlphabet.None }.TryValidate(out var reason);

        Assert.Null(generator.Recipe);
        Assert.Equal(reason, generator.Error);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(0)]
    [InlineData(257)]
    public void A_length_the_core_refuses_offers_no_recipe_and_shows_the_core_s_reason(int length)
    {
        var generator = new GeneratorViewModel { Length = length };
        (PasswordRecipe.Default with { Length = length }).TryValidate(out var reason);

        Assert.Null(generator.Recipe);
        Assert.Equal(reason, generator.Error);
    }

    [Fact]
    public void Each_character_option_raises_the_error_line()
    {
        var generator = new GeneratorViewModel();
        var raised = new HashSet<string>();
        generator.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);

        foreach (var choose in new Action[]
        {
            () => generator.Length = 24,
            () => generator.Uppercase = false,
            () => generator.Lowercase = false,
            () => generator.Digits = false,
            () => generator.LeaveOut = PasswordGenerator.Lookalikes,
            () => generator.MinimumDigits = 1,
            () => generator.MinimumSymbols = 1,
            () => generator.SymbolSet = "!",
            () => generator.Symbols = false,
        })
        {
            raised.Clear();
            choose();

            Assert.Contains(nameof(GeneratorViewModel.Error), raised);
        }
    }

    [Fact]
    public void Choosing_words_gives_a_six_word_recipe()
    {
        var generator = new GeneratorViewModel { UseWords = true };

        Assert.Equal(6, generator.WordCount);
        Assert.Equal(SecretRecipeKind.Words, generator.Recipe?.Kind);
        Assert.Equal("6-word passphrase", generator.Recipe?.Describe("password"));
        Assert.Equal(PasswordGenerator.DefaultSeparator.ToString(), generator.Separator);
    }

    [Fact]
    public void The_radio_pair_is_one_choice_read_two_ways()
    {
        var generator = new GeneratorViewModel { UseCharacters = false };

        Assert.True(generator.UseWords);

        generator.UseCharacters = true;
        Assert.False(generator.UseWords);
    }

    /// <summary>
    /// The error line's changes announce themselves, or the screen keeps a stale reason.
    /// </summary>
    [Fact]
    public void Changing_the_count_raises_the_error_line()
    {
        var generator = new GeneratorViewModel { UseWords = true };
        var raised = new List<string?>();
        generator.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        generator.WordCount = 10;

        Assert.Contains(nameof(GeneratorViewModel.Error), raised);
    }

    /// <summary>Each choice raises every line that reads it, and nothing else.</summary>
    [Fact]
    public void Each_choice_raises_exactly_the_lines_that_read_it()
    {
        var generator = new GeneratorViewModel();
        var raised = new List<string>();
        generator.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);

        generator.UseWords = true;
        Assert.Equal(
            [
                nameof(GeneratorViewModel.UseWords),
                nameof(GeneratorViewModel.UseCharacters),
                nameof(GeneratorViewModel.Error),
            ],
            raised);

        raised.Clear();
        generator.WordCount = 8;
        Assert.Equal(
            [nameof(GeneratorViewModel.WordCount), nameof(GeneratorViewModel.Error)],
            raised);

        raised.Clear();
        generator.Separator = "ab";
        Assert.Equal([nameof(GeneratorViewModel.Separator), nameof(GeneratorViewModel.Error)], raised);
    }

    [Fact]
    public void The_bounds_the_control_offers_are_the_generator_s_own()
    {
        Assert.Equal(PasswordGenerator.MinimumWords, GeneratorViewModel.MinimumWords);
        Assert.Equal(PasswordGenerator.MaximumWords, GeneratorViewModel.MaximumWords);
        Assert.Equal(PasswordGenerator.MinimumLength, GeneratorViewModel.MinimumLength);
        Assert.Equal(PasswordGenerator.MaximumLength, GeneratorViewModel.MaximumLength);
    }

    /// <summary>
    /// A refused choice offers no recipe, rather than quietly falling back to the default.
    /// </summary>
    /// <remarks>
    /// Somebody who typed four words and got six would never be told. The form stops instead, and
    /// <see cref="GeneratorViewModel.Error"/> is what it says.
    /// </remarks>
    [Theory]
    [InlineData(5)]
    [InlineData(0)]
    [InlineData(33)]
    public void A_count_outside_the_bounds_offers_no_recipe_and_says_why(int count)
    {
        var generator = new GeneratorViewModel { UseWords = true, WordCount = count };

        Assert.Null(generator.Recipe);
        Assert.NotNull(generator.Error);
        Assert.Contains("6", generator.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("a")]
    [InlineData("")]
    [InlineData("ab")]
    public void A_separator_the_words_use_or_that_is_not_one_character_offers_no_recipe(string separator)
    {
        var generator = new GeneratorViewModel { UseWords = true, Separator = separator };

        Assert.Null(generator.Recipe);
        Assert.NotNull(generator.Error);
    }

    [Fact]
    public void A_refused_word_count_leaves_the_character_choice_generating()
    {
        var generator = new GeneratorViewModel { UseWords = true, WordCount = 2 };

        Assert.Null(generator.Recipe);

        generator.UseCharacters = true;

        Assert.NotNull(generator.Recipe);
        Assert.Null(generator.Error);
    }

    /// <summary>
    /// Every property answers, always, because none of them reaches the vault.
    /// </summary>
    /// <remarks>
    /// <c>SecretHygieneTests</c> requires that no view-model property throw after a lock — a
    /// silent throw is not an empty screen. This one holds no session at all, which is the reason
    /// it passes; asserting it is what would notice the day somebody gives it one.
    /// </remarks>
    [Fact]
    public void Every_property_answers_without_a_session()
    {
        var generator = new GeneratorViewModel { UseWords = true };

        foreach (var property in typeof(GeneratorViewModel)
            .GetProperties(System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Static))
        {
            property.GetValue(property.GetGetMethod(nonPublic: true)!.IsStatic ? null : generator);
        }
    }
}
