using Keypaste.Core.Settings;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>
/// The generator's settings: a password's length, its four kinds of character, whether it avoids look-alikes, or a passphrase's words, separator, capitals and number.
/// </summary>
/// <remarks>
/// <para>
/// Shared by every form that makes a value rather than written twice: the drift worth preventing is two screens that
/// disagree about what the generator does, and that lives in the recipe, not in the layout.
/// </para>
/// <para>
/// <b>It holds no secret.</b> A recipe is settings, so this survives a lock with nothing to clear. How strong a value is
/// belongs to the value, which the window estimates; these settings only say what can be generated.
/// </para>
/// </remarks>
internal sealed partial class GeneratorViewModel : ObservableObject
{
    private string _separator = PassphraseRecipe.DefaultSeparator.ToString();

    // What an item's saved settings ask for that no choice here says, such as the only symbols its site takes. They stay in force and stay saved.
    private PasswordRecipe _rules = PasswordRecipe.Default;

    internal GeneratorViewModel()
    {
    }

    /// <summary>Why the page the value goes to would refuse what some settings make, or null where nothing but the generator limits them.</summary>
    internal Func<SecretRecipe, string?>? WhyNot { get; init; }

    /// <summary>Restores both modes before the generator starts listening for changes.</summary>
    internal void TakeOptions(GeneratorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        TakeRecipe(SecretRecipe.For(options.Password));
        TakeRecipe(SecretRecipe.For(options.Passphrase));
        UseWords = options.UseWords;
        // The rules belong to an item's own site, so none is taken from what this device last used.
        _rules = PasswordRecipe.Default;
    }

    /// <summary>Takes the settings <paramref name="other"/> holds, as Apply carries a generator's settings back to its form.</summary>
    /// <param name="other">The settings to take.</param>
    /// <param name="withRules">Whether to take an item's saved rules with them, which hold only for a value made under them.</param>
    internal void TakeChoicesFrom(GeneratorViewModel other, bool withRules)
    {
        ArgumentNullException.ThrowIfNull(other);

        UseWords = other.UseWords;
        Length = other.Length;
        Uppercase = other.Uppercase;
        Lowercase = other.Lowercase;
        Digits = other.Digits;
        Symbols = other.Symbols;
        AvoidsLookalikes = other.AvoidsLookalikes;
        _rules = withRules ? other._rules : PasswordRecipe.Default;
        WordCount = other.WordCount;
        Separator = other.Separator;
        Capitalize = other.Capitalize;
        AddNumber = other.AddNumber;
    }

    /// <summary>Takes the settings an item remembers, so its generator starts where it was last used.</summary>
    internal void TakeRecipe(SecretRecipe recipe)
    {
        if (recipe.Kind == SecretRecipeKind.Words)
        {
            var words = recipe.Words;
            UseWords = true;
            WordCount = words.WordCount;
            Separator = words.Separator.ToString();
            Capitalize = words.Capitalize;
            AddNumber = words.AddNumber;
            return;
        }

        var characters = recipe.Characters;
        UseWords = false;
        Length = characters.Length;
        Uppercase = (characters.Alphabet & PasswordAlphabet.Uppercase) != 0;
        Lowercase = (characters.Alphabet & PasswordAlphabet.Lowercase) != 0;
        Digits = (characters.Alphabet & PasswordAlphabet.Digits) != 0;
        Symbols = (characters.Alphabet & PasswordAlphabet.Symbols) != 0;
        // A recipe may say the look-alikes by its switch or by naming them.
        var excluded = characters.Excluded ?? string.Empty;
        var namesLookalikes = PasswordRecipe.Lookalikes.All(alike => excluded.Contains(alike, StringComparison.Ordinal));
        AvoidsLookalikes = characters.ExcludeLookalikes || namesLookalikes;
        _rules = characters with { Excluded = namesLookalikes ? string.Concat(excluded.Except(PasswordRecipe.Lookalikes)) : excluded };
    }

    /// <summary>Makes letters and digits alone, since other KeePass apps fill a database's password into its DATABASE_URL unencoded.</summary>
    internal void LeaveOutSymbolsForDatabase() => Symbols = false;

    /// <summary>Takes the separators this device remembers back to the ones a DATABASE_URL holds as they are.</summary>
    internal void LeaveOutOtherSeparatorForDatabase()
    {
        if (OtherSeparator is { } other)
        {
            Separator = Between(other) || _separator.Length != 1 ? PassphraseRecipe.DefaultSeparator.ToString() : _separator;
            OfferOther(null);
        }
    }

    /// <summary>Whether to draw words from the list rather than characters from an alphabet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseCharacters), nameof(Kind), nameof(Error))]
    internal partial bool UseWords { get; set; }

    /// <summary>Whether to draw characters from an alphabet.</summary>
    internal bool UseCharacters => !UseWords;

    /// <summary>What the Type menu offers.</summary>
    internal IReadOnlyList<string> Kinds { get; } = [Strings.Password, Strings.Passphrase];

    /// <summary>The kind chosen; null, which a menu says while it closes, chooses nothing.</summary>
    internal string? Kind
    {
        get => Kinds[UseWords ? 1 : 0];
        set => UseWords = value is null ? UseWords : value == Kinds[1];
    }

    /// <summary>How many characters a password gets.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial int Length { get; set; } = PasswordRecipe.DefaultLength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial bool Uppercase { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial bool Lowercase { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial bool Digits { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial bool Symbols { get; set; } = true;

    /// <summary>Whether the characters that read alike, such as 0 and O, are left out.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial bool AvoidsLookalikes { get; set; }

    /// <summary>The fewest characters the generator will produce.</summary>
    internal static int MinimumLength => PasswordRecipe.MinimumLength;

    /// <summary>The most characters the generator will produce.</summary>
    internal static int MaximumLength => PasswordRecipe.MaximumLength;

    /// <summary>How many words a passphrase gets.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial int WordCount { get; set; } = PassphraseRecipe.DefaultWords;

    /// <summary>What goes between the words.</summary>
    internal string Separator
    {
        get => _separator;
        set
        {
            if (SetProperty(ref _separator, value ?? string.Empty))
            {
                if (_separator.Length > 0 && !Offered.Any(choice => Between(choice.Separator)))
                {
                    OfferOther(_separator);
                }

                OnPropertyChanged(nameof(ChosenSeparator));
                OnPropertyChanged(nameof(Error));
            }
        }
    }

    // Three marks a DATABASE_URL holds as they are.
    private static SeparatorChoice[] Offered => [new(".", Strings.Dots), new("_", Strings.Underscores), new(",", Strings.Commas)];

    /// <summary>A separator an item or this device remembers and no other choice offers, which stays offered beside them, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Separators))]
    internal partial string? OtherSeparator { get; private set; }

    /// <summary>What the Between menu offers.</summary>
    internal IReadOnlyList<SeparatorChoice> Separators => OtherSeparator is { } other ? [.. Offered, new(other, UseText.SavedSeparator(other))] : Offered;

    // A menu whose list changes says again what it had chosen, which is no choice of the person's.
    private bool _changesList;

    private void OfferOther(string? separator)
    {
        _changesList = true;
        OtherSeparator = separator;
        _changesList = false;
        OnPropertyChanged(nameof(ChosenSeparator));
    }

    /// <summary>The separator chosen, or null for one no menu offers.</summary>
    internal SeparatorChoice? ChosenSeparator
    {
        get => Separators.FirstOrDefault(choice => Between(choice.Separator));
        set
        {
            if (!_changesList && value is not null)
            {
                Separator = value.Separator;
            }
        }
    }

    /// <summary>Whether each word starts with a capital.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial bool Capitalize { get; set; }

    /// <summary>Whether one word gets a digit after it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial bool AddNumber { get; set; }

    /// <summary>The fewest words the generator will produce.</summary>
    internal static int MinimumWords => PassphraseRecipe.MinimumWords;

    /// <summary>The most words the generator will produce.</summary>
    internal static int MaximumWords => PassphraseRecipe.MaximumWords;

    /// <summary>Why the current settings cannot be generated, or null when they can.</summary>
    internal string? Error => Recipe is null && Refusal() is { Length: > 0 } refusal ? UseText.AsSentence(refusal) : null;

    /// <summary>What to generate, or null when the settings on screen are not a recipe.</summary>
    /// <remarks>
    /// Null rather than a fallback: a count or a separator the core refuses must stop the form, not quietly become the
    /// default, or somebody who asked for four words gets six and is never told.
    /// </remarks>
    internal SecretRecipe? Recipe
    {
        get
        {
            if (WhyNot?.Invoke(Asked) is not null)
            {
                return null;
            }

            if (!UseWords)
            {
                return CharacterRecipe.TryValidate(out _) ? SecretRecipe.For(CharacterRecipe) : null;
            }

            return _separator.Length == 1 && WordRecipe.TryValidate(out _) ? SecretRecipe.For(WordRecipe) : null;
        }
    }

    /// <summary>The choices on screen without an item's own rules, which is all this device remembers.</summary>
    internal SecretRecipe? Choices => Recipe is not { Kind: SecretRecipeKind.Characters, Characters: var characters }
        ? Recipe
        : SecretRecipe.For(WithoutRules(characters));

    private bool Between(string separator) => string.Equals(_separator, separator, StringComparison.Ordinal);

    private static PasswordRecipe WithoutRules(PasswordRecipe recipe) =>
        PasswordRecipe.Default with { Length = recipe.Length, Alphabet = recipe.Alphabet, ExcludeLookalikes = recipe.ExcludeLookalikes };

    private PasswordRecipe CharacterRecipe => new()
    {
        Length = Length,
        Alphabet = (Uppercase ? PasswordAlphabet.Uppercase : PasswordAlphabet.None)
            | (Lowercase ? PasswordAlphabet.Lowercase : PasswordAlphabet.None)
            | (Digits ? PasswordAlphabet.Digits : PasswordAlphabet.None)
            | (Symbols ? PasswordAlphabet.Symbols : PasswordAlphabet.None),
        ExcludeLookalikes = AvoidsLookalikes,
        SymbolSet = _rules.SymbolSet,
        Excluded = string.IsNullOrEmpty(_rules.Excluded) ? null : _rules.Excluded,
        MinimumDigits = Digits ? _rules.MinimumDigits : 0,
        MinimumSymbols = Symbols ? _rules.MinimumSymbols : 0,
        MaximumRepeating = _rules.MaximumRepeating,
        MaximumSequential = _rules.MaximumSequential,
    };

    /// <summary>Whether <paramref name="settings"/> hold rules of an item's own, which no choice here says.</summary>
    internal static bool HoldsRules(SecretRecipe? settings)
    {
        if (settings is not { } recipe)
        {
            return false;
        }

        var generator = new GeneratorViewModel();
        generator.TakeRecipe(recipe);
        return generator.Recipe != generator.Choices;
    }

    // Where only the item's saved rules stand in the way, which no control shows, the reason names them and what to change.
    private string? SavedRuleRefusal()
    {
        var recipe = CharacterRecipe;

        if (!WithoutRules(recipe).TryValidate(out _))
        {
            return null;
        }

        return recipe.LengthMinimumsNeed > recipe.Length ? UseText.SavedRulesNeedLength(recipe.LengthMinimumsNeed) : Strings.SavedRulesNotMet;
    }

    private PassphraseRecipe WordRecipe => new()
    {
        WordCount = WordCount,
        Separator = _separator.Length == 1 ? _separator[0] : PassphraseRecipe.DefaultSeparator,
        Capitalize = Capitalize,
        AddNumber = AddNumber,
    };

    private SecretRecipe Asked => UseWords ? SecretRecipe.For(WordRecipe) : SecretRecipe.For(CharacterRecipe);

    private string Refusal()
    {
        if (WhyNot?.Invoke(Asked) is { } why)
        {
            return why;
        }

        if (!UseWords)
        {
            if (!Uppercase && !Lowercase && !Digits && !Symbols)
            {
                return Strings.ChooseACharacterKind;
            }

            return CharacterRecipe.TryValidate(out var refusal) ? string.Empty : SavedRuleRefusal() ?? refusal;
        }

        if (_separator.Length != 1)
        {
            return "choose a single character to separate the words";
        }

        return WordRecipe.TryValidate(out var error) ? string.Empty : error;
    }
}
