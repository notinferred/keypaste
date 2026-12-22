using Keypaste.Core;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>
/// The generator's settings: a password's length, its four kinds of character and Advanced's symbols, characters to leave
/// out and minimums, or a passphrase's words, separator, capitals and number.
/// </summary>
/// <remarks>
/// <para>
/// Shared by every form that makes a value rather than written twice: the drift worth preventing is two screens that
/// disagree about what the generator does, and that lives in the recipe, not in the layout.
/// </para>
/// <para>
/// <b>It holds no secret.</b> A recipe is settings, so this survives a lock with nothing to clear. How strong a value is
/// belongs to the value, which the popover estimates; these settings only say what can be generated.
/// </para>
/// </remarks>
internal sealed partial class GeneratorViewModel : ObservableObject
{
    private const bool _symbolsByDefault = true;

    private string _separator = PasswordGenerator.DefaultSeparator.ToString();
    private bool _advancedOpen;

    internal GeneratorViewModel()
    {
    }

    /// <summary>Restores both modes before the generator starts listening for changes.</summary>
    internal void TakeOptions(GeneratorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        TakeRecipe(SecretRecipe.For(options.Password));
        TakeRecipe(SecretRecipe.For(options.Passphrase));
        UseWords = options.UseWords;
    }

    /// <summary>Takes every setting <paramref name="other"/> holds, as Use carries a generator's settings back to its form.</summary>
    internal void TakeChoicesFrom(GeneratorViewModel other)
    {
        ArgumentNullException.ThrowIfNull(other);

        UseWords = other.UseWords;
        Length = other.Length;
        Uppercase = other.Uppercase;
        Lowercase = other.Lowercase;
        Digits = other.Digits;
        Symbols = other.Symbols;
        SymbolSet = other.SymbolSet;
        LeaveOut = other.LeaveOut;
        MinimumDigits = other.MinimumDigits;
        MinimumSymbols = other.MinimumSymbols;
        WordCount = other.WordCount;
        Separator = other.Separator;
        Capitalize = other.Capitalize;
        AddNumber = other.AddNumber;
        IsAdvancedOpen = other.IsAdvancedOpen || other.SetsAdvanced;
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
        SymbolSet = characters.SymbolSet ?? PasswordGenerator.Symbols;

        // Leaving out the lookalikes is leaving out those characters, which the one box says without a second setting.
        var leaveOut = (characters.Excluded ?? string.Empty) + (characters.ExcludeLookalikes ? PasswordGenerator.Lookalikes : string.Empty);
        LeaveOut = new string([.. leaveOut.Distinct()]);
        MinimumDigits = characters.MinimumDigits;
        MinimumSymbols = characters.MinimumSymbols;
        IsAdvancedOpen = SetsAdvanced;
    }

    /// <summary>Makes letters and digits alone, since a database's password fills into its DATABASE_URL unencoded.</summary>
    internal void LeaveOutSymbolsForDatabase() => Symbols = false;

    /// <summary>Draws symbols again, as a new generator does, once the item is no longer a database.</summary>
    internal void TakeBackSymbols() => Symbols = _symbolsByDefault;

    /// <summary>Whether to draw words from the list rather than characters from an alphabet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseCharacters), nameof(Error))]
    internal partial bool UseWords { get; set; }

    /// <summary>The other half of the pair, so one binding can drive two segments.</summary>
    internal bool UseCharacters
    {
        get => !UseWords;
        set => UseWords = !value;
    }

    /// <summary>How many characters a password gets.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial int Length { get; set; } = PasswordGenerator.DefaultLength;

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
    internal partial bool Symbols { get; set; } = _symbolsByDefault;

    /// <summary>The punctuation symbols are drawn from, as the box holds it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error), nameof(SetsAdvanced), nameof(IsAdvancedOpen))]
    internal partial string SymbolSet { get; set; } = PasswordGenerator.Symbols;

    /// <summary>Characters never generated, from any kind.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error), nameof(SetsAdvanced), nameof(IsAdvancedOpen))]
    internal partial string LeaveOut { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error), nameof(SetsAdvanced), nameof(IsAdvancedOpen))]
    internal partial int MinimumDigits { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error), nameof(SetsAdvanced), nameof(IsAdvancedOpen))]
    internal partial int MinimumSymbols { get; set; }

    /// <summary>Whether Advanced is unfolded; it stays open while anything in it is set, so a setting never hides.</summary>
    internal bool IsAdvancedOpen
    {
        get => _advancedOpen || SetsAdvanced;
        set => SetProperty(ref _advancedOpen, value);
    }

    /// <summary>Whether anything in Advanced differs from the generator's own default.</summary>
    internal bool SetsAdvanced =>
        !string.Equals(SymbolSet, PasswordGenerator.Symbols, StringComparison.Ordinal) || LeaveOut.Length > 0 || MinimumDigits != 0 || MinimumSymbols != 0;

    /// <summary>The fewest characters the generator will produce.</summary>
    internal static int MinimumLength => PasswordGenerator.MinimumLength;

    /// <summary>The most characters the generator will produce.</summary>
    internal static int MaximumLength => PasswordGenerator.MaximumLength;

    /// <summary>How many words a passphrase gets.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    internal partial int WordCount { get; set; } = PasswordGenerator.DefaultWords;

    /// <summary>What goes between the words, as the box holds it.</summary>
    internal string Separator
    {
        get => _separator;
        set
        {
            if (SetProperty(ref _separator, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Error));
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
    internal static int MinimumWords => PasswordGenerator.MinimumWords;

    /// <summary>The most words the generator will produce.</summary>
    internal static int MaximumWords => PasswordGenerator.MaximumWords;

    /// <summary>Why the current settings cannot be generated, or null when they can.</summary>
    internal string? Error => Recipe is null && Refusal() is { Length: > 0 } refusal ? refusal : null;

    /// <summary>What to generate, or null when the settings on screen are not a recipe.</summary>
    /// <remarks>
    /// Null rather than a fallback: a count or a separator the core refuses must stop the form, not quietly become the
    /// default, or somebody who asked for four words gets six and is never told.
    /// </remarks>
    internal SecretRecipe? Recipe
    {
        get
        {
            if (!UseWords)
            {
                return CharacterRecipe.TryValidate(out _) ? SecretRecipe.For(CharacterRecipe) : null;
            }

            return _separator.Length == 1 && WordRecipe.TryValidate(out _) ? SecretRecipe.For(WordRecipe) : null;
        }
    }

    private PasswordRecipe CharacterRecipe => new()
    {
        Length = Length,
        Alphabet = (Uppercase ? PasswordAlphabet.Uppercase : PasswordAlphabet.None)
            | (Lowercase ? PasswordAlphabet.Lowercase : PasswordAlphabet.None)
            | (Digits ? PasswordAlphabet.Digits : PasswordAlphabet.None)
            | (Symbols ? PasswordAlphabet.Symbols : PasswordAlphabet.None),
        SymbolSet = string.Equals(SymbolSet, PasswordGenerator.Symbols, StringComparison.Ordinal) ? null : SymbolSet,
        Excluded = LeaveOut.Length == 0 ? null : LeaveOut,
        MinimumDigits = Digits ? MinimumDigits : 0,
        MinimumSymbols = Symbols ? MinimumSymbols : 0,
    };

    private PassphraseRecipe WordRecipe => new()
    {
        WordCount = WordCount,
        Separator = _separator.Length == 1 ? _separator[0] : PasswordGenerator.DefaultSeparator,
        Capitalize = Capitalize,
        AddNumber = AddNumber,
    };

    private string Refusal()
    {
        if (!UseWords)
        {
            // The minimums outgrow a length the generator otherwise takes: said as the drawing says it, with the length they need.
            if (CharacterRecipe is { Alphabet: not PasswordAlphabet.None } recipe && Length >= MinimumLength && Length <= MaximumLength && recipe.LengthMinimumsNeed > Length)
            {
                return UseText.MinimumsNeed(recipe.LengthMinimumsNeed);
            }

            return CharacterRecipe.TryValidate(out var refusal) ? string.Empty : refusal;
        }

        if (_separator.Length != 1)
        {
            return "Choose a single character to separate the words.";
        }

        return WordRecipe.TryValidate(out var error) ? string.Empty : error;
    }
}
