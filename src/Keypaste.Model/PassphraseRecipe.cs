namespace Keypaste.Model;

/// <summary>What to generate: characters from an alphabet, or words from a list.</summary>
public enum SecretRecipeKind
{
    /// <summary>A <see cref="PasswordRecipe"/>: characters drawn from an alphabet.</summary>
    Characters,

    /// <summary>A <see cref="PassphraseRecipe"/>: words drawn from <see cref="WordList"/>.</summary>
    Words,
}

/// <summary>What passphrase to generate.</summary>
/// <remarks>
/// <para>
/// A second type rather than a kind field on <see cref="PasswordRecipe"/>. One type carrying
/// <c>Length</c>, <c>Alphabet</c>, <c>ExcludeLookalikes</c>, a word count and a separator admits
/// states with no meaning — words with an alphabet, characters with a word count — so its
/// validator would have to either ignore three fields or refuse
/// <c>PasswordRecipe.Default with { … }</c>, which is how every call site here builds a recipe.
/// </para>
/// <para>
/// <see cref="Separator"/> is a <see cref="char"/> and not a <see cref="string"/> so that a
/// default-constructed recipe is invalid rather than null: <c>default</c> carries <c>'\0'</c> and
/// no word count, and <see cref="TryValidate"/> refuses both.
/// </para>
/// </remarks>
public readonly record struct PassphraseRecipe
{
    /// <summary>The fewest words this will generate.</summary>
    /// <remarks>
    /// Six independent draws from 7,776 words give a generated share passphrase about 78 bits of entropy.
    /// </remarks>
    public const int MinimumWords = 6;

    /// <summary>How many words a passphrase has when nobody says otherwise.</summary>
    public const int DefaultWords = 6;

    /// <summary>The most words this will generate.</summary>
    /// <remarks>
    /// The list averages seven characters a word, so thirty-two words plus their separators is
    /// about 256 characters: <see cref="PasswordRecipe.MaximumLength"/>, in the same units.
    /// </remarks>
    public const int MaximumWords = 32;

    /// <summary>What separates the words when nobody says otherwise.</summary>
    /// <remarks>
    /// Not a hyphen, which is the conventional choice: the word list holds <c>drop-down</c>,
    /// <c>felt-tip</c>, <c>t-shirt</c> and <c>yo-yo</c>, so a hyphen-separated passphrase cannot
    /// be split back into the words it was counted in. A full stop appears in no word,
    /// and is already inside <see cref="PasswordRecipe.Symbols"/>.
    /// </remarks>
    public const char DefaultSeparator = '.';

    /// <summary>How many words.</summary>
    public int WordCount { get; init; }

    /// <summary>The character written between the words.</summary>
    public char Separator { get; init; }

    /// <summary>Whether each word starts with a capital, for a site that requires upper case; it adds no entropy.</summary>
    public bool Capitalize { get; init; }

    /// <summary>Whether one digit is added to the end of one word, both drawn at random, for a site that requires a digit.</summary>
    public bool AddNumber { get; init; }

    /// <summary>Six words separated by a full stop.</summary>
    /// <remarks>
    /// The default matches generated share passphrases and uses a full stop so hyphens inside words never split them.
    /// </remarks>
    public static PassphraseRecipe Default { get; } = new()
    {
        WordCount = DefaultWords,
        Separator = DefaultSeparator,
    };

    /// <summary>How much entropy a passphrase from this recipe carries.</summary>
    /// <remarks>An added number is one of ten digits on one of <see cref="WordCount"/> words, so it adds the base-2 logarithm of ten times the word count.</remarks>
    public double Bits => (WordCount * WordList.BitsPerWord) + (AddNumber && WordCount > 0 ? Math.Log2(10.0 * WordCount) : 0);

    /// <summary>Whether this recipe sets anything a 1.0 holder of the vault cannot honour.</summary>
    internal bool IsCustom => Capitalize || AddNumber;

    /// <summary>Whether this is a recipe that can be generated.</summary>
    /// <param name="error">A message naming the problem, or empty when the recipe is valid.</param>
    /// <returns><see langword="true"/> when the recipe is valid.</returns>
    /// <remarks>
    /// The separator refusal asks <see cref="WordList.Contains"/> rather than comparing against a
    /// written-down set: a character the list itself uses cannot separate its words, and a list
    /// re-vendored with different punctuation has to narrow the rule by itself.
    /// </remarks>
    public bool TryValidate(out string error)
    {
        if (WordCount < MinimumWords || WordCount > MaximumWords)
        {
            error = $"a generated passphrase must be between {MinimumWords} and {MaximumWords} words";
            return false;
        }

        if (Separator == '\0' || char.IsControl(Separator) || char.IsWhiteSpace(Separator))
        {
            error = "a passphrase separator must be a visible character";
            return false;
        }

        if (WordList.Contains(Separator))
        {
            error = $"'{Separator}' appears inside the words themselves, so it cannot separate them";
            return false;
        }

        if (AddNumber && char.IsAsciiDigit(Separator))
        {
            error = "a digit cannot separate the words when a number is added to one of them";
            return false;
        }

        if (Capitalize && char.IsAsciiLetter(Separator))
        {
            error = "a letter cannot separate capitalised words";
            return false;
        }

        error = string.Empty;
        return true;
    }
}

/// <summary>Either kind of recipe, and which kind it is.</summary>
/// <remarks>
/// <para>
/// This type is how a recipe records which kind produced a value. It travels with the recipe to the
/// surface that stores the value, which is what lets <c>keypaste set</c> say it generated a six-word
/// passphrase rather than a password, and <c>Vault.RememberGeneratorSettings</c> keeps one on an
/// item as the settings last used for it.
/// </para>
/// <para>
/// The two payloads are private on purpose, and only the approver protocol reads them back, to carry
/// a recipe to the vault's holder so a generated value never crosses the pipe. Keeping them
/// out of public reach is what makes "a words recipe carrying an alphabet" unrepresentable rather
/// than merely unread.
/// </para>
/// </remarks>
public readonly record struct SecretRecipe
{
    private readonly PasswordRecipe _password;
    private readonly PassphraseRecipe _passphrase;

    private SecretRecipe(SecretRecipeKind kind, PasswordRecipe password, PassphraseRecipe passphrase)
    {
        Kind = kind;
        _password = password;
        _passphrase = passphrase;
    }

    /// <summary>Which kind of secret this recipe makes.</summary>
    public SecretRecipeKind Kind { get; }

    /// <summary>The character recipe, meaningful when <see cref="Kind"/> is <see cref="SecretRecipeKind.Characters"/>.</summary>
    /// <remarks>Public so a screen that starts from remembered settings shows each one as it was kept.</remarks>
    public PasswordRecipe Characters => _password;

    /// <summary>The passphrase recipe, meaningful when <see cref="Kind"/> is <see cref="SecretRecipeKind.Words"/>.</summary>
    public PassphraseRecipe Words => _passphrase;

    /// <summary>Twenty characters from all four classes.</summary>
    public static SecretRecipe Default { get; } = For(PasswordRecipe.Default);

    /// <summary>Wraps a character recipe.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <returns>The recipe, as either kind.</returns>
    /// <remarks>
    /// A method rather than an implicit conversion: CA2225 wants a named alternative anyway, and a
    /// silent conversion between two recipe kinds is exactly the confusion the two types exist to
    /// prevent.
    /// </remarks>
    public static SecretRecipe For(PasswordRecipe recipe) =>
        new(SecretRecipeKind.Characters, recipe, default);

    /// <summary>Wraps a passphrase recipe.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <returns>The recipe, as either kind.</returns>
    public static SecretRecipe For(PassphraseRecipe recipe) =>
        new(SecretRecipeKind.Words, default, recipe);

    /// <summary>Whether this is a recipe that can be generated.</summary>
    /// <param name="error">A message naming the problem, or empty when the recipe is valid.</param>
    /// <returns><see langword="true"/> when the recipe is valid.</returns>
    public bool TryValidate(out string error) => Kind switch
    {
        SecretRecipeKind.Words => _passphrase.TryValidate(out error),
        _ => _password.TryValidate(out error),
    };

    /// <summary>How much entropy a secret from this recipe carries.</summary>
    public double Bits => Kind == SecretRecipeKind.Words ? _passphrase.Bits : _password.Bits;

    /// <summary>Whether this recipe sets anything beyond what keypaste 1.0 knew, so it must reach only a holder that honours it.</summary>
    internal bool IsCustom => Kind == SecretRecipeKind.Words ? _passphrase.IsCustom : _password.IsCustom;

    /// <summary>What this recipe makes, for a line a person reads.</summary>
    /// <param name="characterNoun">What a character secret is called here: a password, a value.</param>
    /// <returns>A phrase such as <c>20-character password</c> or <c>6-word passphrase</c>.</returns>
    /// <remarks>
    /// The noun is a parameter because the two verbs store different things: <c>keypaste set</c>
    /// stores a password and <c>keypaste project set</c> stores a variable's value, and calling an
    /// environment variable a password would be wrong. A passphrase is a passphrase either way.
    /// </remarks>
    public string Describe(string characterNoun) => Kind switch
    {
        SecretRecipeKind.Words => Invariant($"{_passphrase.WordCount}-word passphrase"),
        _ => $"{_password.Length}-character {characterNoun}",
    };
}
