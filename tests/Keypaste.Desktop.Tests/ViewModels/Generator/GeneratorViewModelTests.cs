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
        Assert.False(generator.AvoidsLookalikes);
        Assert.Equal(SecretRecipe.Default, generator.Recipe);
    }

    [Fact]
    public void The_character_options_make_the_recipe_the_core_generates()
    {
        var generator = new GeneratorViewModel { Length = 32, Symbols = false, AvoidsLookalikes = true };

        Assert.Equal("32-character password", generator.Recipe?.Describe("password"));
        Assert.Equal(PasswordAlphabet.Uppercase | PasswordAlphabet.Lowercase | PasswordAlphabet.Digits, generator.Recipe!.Value.Characters.Alphabet);
        Assert.True(generator.Recipe!.Value.Characters.ExcludeLookalikes);
        Assert.Null(generator.Error);
    }

    /// <summary>The device's file names the look-alikes among the characters left out, where an item's settings use the switch.</summary>
    [Fact]
    public void Look_alikes_are_known_whether_a_recipe_switches_them_off_or_names_them()
    {
        var generator = new GeneratorViewModel();

        generator.TakeRecipe(SecretRecipe.For(PasswordRecipe.Default with { ExcludeLookalikes = true }));
        Assert.True(generator.AvoidsLookalikes);

        generator.TakeRecipe(SecretRecipe.For(PasswordRecipe.Default with { Excluded = PasswordGenerator.Lookalikes }));
        Assert.True(generator.AvoidsLookalikes);

        generator.TakeRecipe(SecretRecipe.For(PasswordRecipe.Default with { Excluded = "0" }));
        Assert.False(generator.AvoidsLookalikes);
    }

    [Theory]
    [InlineData(".", "point")]
    [InlineData("_", "line")]
    [InlineData(",", "comma")]
    [InlineData("\\", "other")]
    public void One_separator_is_chosen_and_a_remembered_other_one_is_kept(string separator, string chosen)
    {
        var generator = new GeneratorViewModel { UseWords = true, Separator = separator };

        Assert.Equal(
            [chosen == "point", chosen == "line", chosen == "comma", chosen == "other"],
            [generator.PointBetween, generator.LineBetween, generator.CommaBetween, generator.OtherBetween]);
        Assert.Equal(separator[0], generator.Recipe!.Value.Words.Separator);

        // A choice turned off changes nothing; the one turned on says what goes between.
        generator.PointBetween = false;
        Assert.Equal(separator, generator.Separator);
        generator.LineBetween = true;
        Assert.Equal("_", generator.Separator);

        // The remembered one stays offered, so choosing another can be taken back.
        Assert.Equal(chosen == "other", generator.HasOtherSeparator);
        generator.OtherBetween = true;
        Assert.Equal(chosen == "other" ? separator : "_", generator.Separator);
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
        Assert.True(generator.AvoidsLookalikes);
        Assert.Equal(24, generator.Recipe!.Value.Characters.Length);
        // No choice says a symbol set, other characters left out or a minimum, and they come back all the same.
        Assert.Equal(characters, generator.Recipe);
        Assert.Equal(SecretRecipe.For(PasswordRecipe.Default with { Length = 24, Alphabet = characters.Characters.Alphabet, ExcludeLookalikes = true }), generator.Choices);

        var words = SecretRecipe.For(PassphraseRecipe.Default with { WordCount = 8, Separator = '_', Capitalize = true, AddNumber = true });
        generator.TakeRecipe(words);

        Assert.Equal(words, generator.Recipe);
    }

    /// <summary>No control shows a saved rule, so a refusal that comes from one says so and what to change.</summary>
    [Fact]
    public void A_refusal_from_a_saved_rule_names_the_rules_and_the_way_past_them()
    {
        var generator = new GeneratorViewModel();
        generator.TakeRecipe(SecretRecipe.For(PasswordRecipe.Default with { Length = 24, Alphabet = PasswordAlphabet.Default & ~PasswordAlphabet.Digits, SymbolSet = "!#$%&*+-=?@^_", MinimumSymbols = 7, Excluded = "0123456789" }));
        Assert.Null(generator.Error);

        generator.Length = 8;
        Assert.Equal("The rules saved on this login need at least 9 characters.", generator.Error);

        generator.Length = 24;
        generator.Digits = true;
        Assert.Equal("The rules saved on this login can't be met with these settings; change the length or the kinds of character.", generator.Error);

        generator.Digits = false;
        Assert.Null(generator.Error);

        // Turned off and on again, a kind keeps its rules, and what is saved in between still names the symbols.
        generator.Symbols = false;
        Assert.Equal("!#$%&*+-=?@^_", generator.Recipe!.Value.Characters.SymbolSet);
        generator.Symbols = true;
        Assert.Equal(7, generator.Recipe!.Value.Characters.MinimumSymbols);

        // The person's own settings keep their own reason.
        generator.Uppercase = generator.Lowercase = generator.Symbols = false;
        Assert.Equal("A generated password needs at least one kind of character.", generator.Error);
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
        Assert.Equal(char.ToUpperInvariant(reason[0]) + reason[1..] + ".", generator.Error);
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
        Assert.Equal(char.ToUpperInvariant(reason[0]) + reason[1..] + ".", generator.Error);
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
            () => generator.AvoidsLookalikes = true,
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
        Assert.Equal(
            [
                nameof(GeneratorViewModel.Separator),
                nameof(GeneratorViewModel.OtherSeparator),
                nameof(GeneratorViewModel.HasOtherSeparator),
                nameof(GeneratorViewModel.PointBetween),
                nameof(GeneratorViewModel.LineBetween),
                nameof(GeneratorViewModel.CommaBetween),
                nameof(GeneratorViewModel.OtherBetween),
                nameof(GeneratorViewModel.Error),
            ],
            raised);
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
