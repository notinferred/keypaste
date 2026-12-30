namespace Keypaste.Core;

/// <summary>Which kinds of character a generated password may contain.</summary>
[Flags]
public enum PasswordAlphabet
{
    /// <summary>Nothing, which is not a password anyone can generate.</summary>
    None = 0,

    /// <summary><c>a</c> to <c>z</c>.</summary>
    Lowercase = 1,

    /// <summary><c>A</c> to <c>Z</c>.</summary>
    Uppercase = 2,

    /// <summary><c>0</c> to <c>9</c>.</summary>
    Digits = 4,

    /// <summary>The punctuation in <see cref="PasswordGenerator.Symbols"/>.</summary>
    Symbols = 8,

    /// <summary>All four.</summary>
    Default = Lowercase | Uppercase | Digits | Symbols,
}

/// <summary>What to generate.</summary>
/// <remarks>
/// Every setting beyond <see cref="Length"/>, <see cref="Alphabet"/> and <see cref="ExcludeLookalikes"/> defaults to
/// "no constraint", so <c>new PasswordRecipe { Length = 20, Alphabet = … }</c> means what it meant before they existed:
/// a null <see cref="SymbolSet"/> is <see cref="PasswordGenerator.Symbols"/>, a null <see cref="Excluded"/> leaves
/// nothing out, and a zero minimum, <see cref="MaximumRepeating"/> or <see cref="MaximumSequential"/> asks for nothing.
/// </remarks>
public readonly record struct PasswordRecipe
{
    /// <summary>How many characters.</summary>
    public int Length { get; init; }

    /// <summary>Which kinds of character are allowed.</summary>
    public PasswordAlphabet Alphabet { get; init; }

    /// <summary>Whether to leave out the characters that look alike.</summary>
    public bool ExcludeLookalikes { get; init; }

    /// <summary>The punctuation <see cref="PasswordAlphabet.Symbols"/> draws from, or null for <see cref="PasswordGenerator.Symbols"/>.</summary>
    /// <remarks>Printable ASCII punctuation only, which <see cref="TryValidate"/> holds it to; a repeated character counts once.</remarks>
    public string? SymbolSet { get; init; }

    /// <summary>Characters never generated, from any class, or null for none.</summary>
    public string? Excluded { get; init; }

    /// <summary>The fewest digits a password holds; zero asks only that a selected class appears.</summary>
    public int MinimumDigits { get; init; }

    /// <summary>The fewest symbols a password holds; zero asks only that a selected class appears.</summary>
    public int MinimumSymbols { get; init; }

    /// <summary>The most of one character in a row, as a site's <c>max-repeating</c> rule says, or zero for no limit.</summary>
    public int MaximumRepeating { get; init; }

    /// <summary>The longest run up or down the character codes, such as <c>abc</c> or <c>321</c>, as a site's <c>max-sequential</c> rule says, or zero for no limit.</summary>
    public int MaximumSequential { get; init; }

    /// <summary>Twenty characters from all four classes, keeping the lookalikes.</summary>
    /// <remarks>
    /// Lookalikes are kept by default because dropping them costs entropy to solve a problem —
    /// reading a password off one screen and typing it into another — that this product's copy
    /// button exists to remove. It is a flag for the times that fails.
    /// </remarks>
    public static PasswordRecipe Default { get; } = new()
    {
        Length = PasswordGenerator.DefaultLength,
        Alphabet = PasswordAlphabet.Default,
        ExcludeLookalikes = false,
    };

    /// <summary>How much entropy a password from this recipe carries.</summary>
    /// <remarks>
    /// Counted from the alphabet this recipe actually draws from, not from a number written down
    /// beside it, for the same reason <see cref="WordList.BitsPerWord"/> is derived: the default
    /// alphabet is 85 characters and 20 of them is about 128 bits, and a
    /// widened symbol set has to move the figure rather than leave it stale. Discarding the draws that miss a kind,
    /// a minimum or a run limit keeps only <see cref="Acceptance"/> of them, so the base-2 logarithm of that share is
    /// taken off: about a tenth of a bit for the default, more for a recipe with minimums. The run limits' part of the
    /// share is an estimate. Zero for a recipe with no alphabet, which <see cref="TryValidate"/> refuses anyway.
    /// </remarks>
    public double Bits
    {
        get
        {
            var alphabet = Characters().Length;
            var acceptance = Acceptance;

            return alphabet == 0 || acceptance <= 0 ? 0 : (Length * Math.Log2(alphabet)) + Math.Log2(acceptance);
        }
    }

    /// <summary>Whether this recipe sets anything beyond length, classes and lookalikes, which a 1.0 holder of the vault cannot honour.</summary>
    internal bool IsCustom =>
        SymbolSet is not null || !string.IsNullOrEmpty(Excluded) || MinimumDigits != 0 || MinimumSymbols != 0 || MaximumRepeating != 0
        || MaximumSequential != 0;

    /// <summary>Whether this is a recipe that can be generated.</summary>
    /// <param name="error">A message naming the problem, or empty when the recipe is valid.</param>
    /// <returns><see langword="true"/> when the recipe is valid.</returns>
    /// <remarks>
    /// Besides its shape, a recipe is refused when a fair draw would rarely meet it: <see cref="PasswordGenerator.Fill"/>
    /// discards draws until one does, so a recipe met by fewer than <see cref="PasswordGenerator.MinimumAcceptance"/> of
    /// draws is refused here, with the reason, rather than failing after thousands of attempts.
    /// </remarks>
    public bool TryValidate(out string error)
    {
        if (Length < PasswordGenerator.MinimumLength || Length > PasswordGenerator.MaximumLength)
        {
            error = $"a generated password must be between {PasswordGenerator.MinimumLength} and {PasswordGenerator.MaximumLength} characters";
            return false;
        }

        if (Alphabet == PasswordAlphabet.None)
        {
            error = "a generated password needs at least one kind of character";
            return false;
        }

        if (SymbolSet is { } symbols && TryFindNonSymbol(symbols) is { } stray)
        {
            error = $"a symbol set takes printable punctuation only, and {Describe(stray)} is not";
            return false;
        }

        if (SymbolSet is { Length: 0 } && (Alphabet & PasswordAlphabet.Symbols) != 0)
        {
            error = "the symbol set is empty; name at least one symbol, or turn symbols off";
            return false;
        }

        if (MinimumDigits < 0 || MinimumSymbols < 0 || MaximumRepeating < 0 || MaximumSequential < 0)
        {
            error = "a minimum or a run limit cannot be negative";
            return false;
        }

        if (MinimumDigits > 0 && (Alphabet & PasswordAlphabet.Digits) == 0)
        {
            error = "a minimum of digits needs digits turned on";
            return false;
        }

        if (MinimumSymbols > 0 && (Alphabet & PasswordAlphabet.Symbols) == 0)
        {
            error = "a minimum of symbols needs symbols turned on";
            return false;
        }

        foreach (var single in PasswordGenerator.Classes)
        {
            if ((Alphabet & single) != 0 && Characters(single).Length == 0)
            {
                error = $"every one of the {PasswordGenerator.NameOf(single)} is left out";
                return false;
            }
        }

        var needed = LengthMinimumsNeed;

        if (needed > Length)
        {
            error = Invariant($"the minimums need at least {needed} characters, and the password is {Length}");
            return false;
        }

        if (Acceptance < PasswordGenerator.MinimumAcceptance)
        {
            error = Invariant($"a {Length}-character password rarely meets these minimums or run limit by chance; lower them, lengthen the password or allow more characters");
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>Every character this recipe may produce, in a stable order.</summary>
    internal string Characters()
    {
        var alphabet = new StringBuilder();

        foreach (var single in PasswordGenerator.Classes)
        {
            alphabet.Append(Characters(single));
        }

        return alphabet.ToString();
    }

    /// <summary>
    /// The characters of one class this recipe may produce, or empty when it is not selected.
    /// </summary>
    /// <param name="single">One of the four classes.</param>
    /// <returns>The characters of that class, after any lookalike exclusion and <see cref="Excluded"/>, each once.</returns>
    internal string Characters(PasswordAlphabet single)
    {
        if ((Alphabet & single) == 0)
        {
            return string.Empty;
        }

        var source = single == PasswordAlphabet.Symbols && SymbolSet is { } symbols ? symbols : PasswordGenerator.SourceOf(single);
        var kept = new StringBuilder(source.Length);

        foreach (var c in source)
        {
            var leftOut = (ExcludeLookalikes && PasswordGenerator.Lookalikes.Contains(c, StringComparison.Ordinal))
                || (Excluded?.Contains(c, StringComparison.Ordinal) ?? false)
                || PasswordGenerator.ClassOf(c) != single;

            if (!leftOut && kept.ToString().IndexOf(c, StringComparison.Ordinal) < 0)
            {
                kept.Append(c);
            }
        }

        return kept.ToString();
    }

    /// <summary>The fewest characters the recipe's minimums need: each kind it uses at least once, digits and symbols at least their minimum.</summary>
    public int LengthMinimumsNeed
    {
        get
        {
            var needed = 0;
            foreach (var single in PasswordGenerator.Classes)
            {
                needed += MinimumOf(single);
            }

            return needed;
        }
    }

    /// <summary>How many characters of one class every password holds at least: its minimum, or one when it is selected.</summary>
    internal int MinimumOf(PasswordAlphabet single)
    {
        if ((Alphabet & single) == 0)
        {
            return 0;
        }

        var minimum = single switch
        {
            PasswordAlphabet.Digits => MinimumDigits,
            PasswordAlphabet.Symbols => MinimumSymbols,
            _ => 0,
        };

        return Math.Max(1, minimum);
    }

    /// <summary>The share of uniform draws over <see cref="Characters()"/> that meet the class minimums and the run limit.</summary>
    /// <remarks>
    /// The minimums' share is exact: the sum, over every count of each class at or above its minimum, of the ways to
    /// place those counts times each class's share of the alphabet to that power. The run limit's share is exact for
    /// the whole alphabet, and the two are multiplied as if independent; that product only decides a refusal, and a
    /// recipe it misjudges still never yields a password breaking the recipe, since <see cref="PasswordGenerator.Fill"/>
    /// checks every draw.
    /// </remarks>
    internal double Acceptance
    {
        get
        {
            var alphabet = Characters().Length;

            if (alphabet == 0 || Length <= 0)
            {
                return 0;
            }

            // used[k]: the probability that the classes so far fill exactly k positions, each meeting its minimum.
            var used = new double[Length + 1];
            used[0] = 1;

            foreach (var single in PasswordGenerator.Classes)
            {
                var size = Characters(single).Length;

                if (size == 0)
                {
                    continue;
                }

                var share = (double)size / alphabet;
                var next = new double[Length + 1];

                for (var before = 0; before <= Length; before++)
                {
                    if (used[before] == 0)
                    {
                        continue;
                    }

                    for (var count = MinimumOf(single); before + count <= Length; count++)
                    {
                        next[before + count] += used[before] * Choose(Length - before, count) * Math.Pow(share, count);
                    }
                }

                used = next;
            }

            var same = 1.0 / alphabet;

            // A sequence starts up or down from any character, and goes on only the way it started.
            return used[Length] * RunAcceptance(MaximumRepeating, same, same) * RunAcceptance(MaximumSequential, 2 * same, same);
        }
    }

    /// <summary>The share of draws whose runs stay within <paramref name="limit"/>, where a run grows from one character with <paramref name="start"/> and after that with <paramref name="extend"/>.</summary>
    private double RunAcceptance(int limit, double start, double extend)
    {
        if (limit == 0 || limit >= Length)
        {
            return 1;
        }

        // run[r]: the probability that the draw so far meets the limit and ends in a run of r + 1 characters.
        var run = new double[limit];
        run[0] = 1;

        for (var position = 1; position < Length; position++)
        {
            var next = new double[limit];

            for (var r = 0; r < run.Length; r++)
            {
                var grows = r == 0 ? start : extend;

                if (r + 1 < run.Length)
                {
                    next[r + 1] += run[r] * grows;
                }

                next[0] += run[r] * (1 - grows);
            }

            run = next;
        }

        return run.Sum();
    }

    private static double Choose(int n, int k)
    {
        var result = 1.0;

        for (var i = 1; i <= k; i++)
        {
            result = result * (n - k + i) / i;
        }

        return result;
    }

    private static char? TryFindNonSymbol(string symbols)
    {
        foreach (var c in symbols)
        {
            if (PasswordGenerator.ClassOf(c) != PasswordAlphabet.Symbols)
            {
                return c;
            }
        }

        return null;
    }

    private static string Describe(char c) => c switch
    {
        ' ' => "a space",
        _ when char.IsControl(c) => "a control character",
        _ => $"'{c}'",
    };
}

/// <summary>Generates passwords, and does not hand back a <see cref="string"/>.</summary>
/// <remarks>
/// <para>
/// <b>There is deliberately no <c>string Generate()</c>.</b> A <see cref="string"/> cannot be
/// wiped, and a generator gets used behind a Regenerate button that people press until they like
/// what they see — five presses would leave five copies nothing can clear. <see cref="Fill"/> is
/// the primitive and <see cref="Append(PasswordRecipe, SecretBuffer)"/> is the convenience; a
/// caller that genuinely needs a
/// string writes <c>new string(buffer.Value)</c> on one visible line, which is what
/// <c>keypaste set</c> already does with the prompt's buffer.
/// </para>
/// <para>
/// <b>Uniformity comes from <see cref="RandomNumberGenerator"/> and not from arithmetic here.</b>
/// <c>GetItems</c> supplies uniform samples without a custom implementation (docs/security-model.md law 6).
/// </para>
/// </remarks>
public static class PasswordGenerator
{
    /// <summary>The shortest password this will generate.</summary>
    public const int MinimumLength = 8;

    /// <summary>The longest password this will generate.</summary>
    public const int MaximumLength = 256;

    /// <summary>How many characters a password has when nobody says otherwise.</summary>
    /// <remarks>
    /// Twenty characters over the 85-character default alphabet is log2(85) × 20, or about 128
    /// bits — a number a reader can check rather than take on trust.
    /// </remarks>
    public const int DefaultLength = 20;

    /// <summary>The punctuation keypaste is willing to generate, and no other.</summary>
    /// <remarks>
    /// Space, <c>'</c>, <c>"</c>, backtick, <c>\</c>, <c>$</c>, <c>&amp;</c>, <c>&lt;</c>,
    /// <c>&gt;</c> and <c>|</c> are absent on purpose: they are the characters that break when a
    /// value is pasted into a shell, written into YAML, or put in a URL, and env values in
    /// particular travel through <c>keypaste project export --reveal</c>, whose quoting already fights
    /// them. The cost is small and countable — the full alphabet is 85 characters rather than 95.
    /// </remarks>
    public const string Symbols = "!#%()*+,-./:;=?@[]^_{}~";

    /// <summary>The characters <see cref="PasswordRecipe.ExcludeLookalikes"/> removes.</summary>
    public const string Lookalikes = "Il1O0";

    /// <summary>How many draws that miss the recipe are discarded before giving up.</summary>
    /// <remarks>
    /// A fail-closed backstop, not a tuning knob. <see cref="PasswordRecipe.TryValidate"/> refuses a recipe met by
    /// fewer than <see cref="MinimumAcceptance"/> of draws, so for any recipe it admits the chance of all of these
    /// missing is below (1 − 0.003)^10,000, about one in ten trillion. A draw is at most 256 characters, so the
    /// worst case is a few milliseconds.
    /// </remarks>
    public const int MaximumAttempts = 10_000;

    /// <summary>The smallest share of fair draws a recipe's minimums and run limit may keep and still be generated.</summary>
    public const double MinimumAcceptance = 0.003;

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
    /// about 256 characters: <see cref="MaximumLength"/>, in the same units.
    /// </remarks>
    public const int MaximumWords = 32;

    /// <summary>What separates the words when nobody says otherwise.</summary>
    /// <remarks>
    /// Not a hyphen, which is the conventional choice: the word list holds <c>drop-down</c>,
    /// <c>felt-tip</c>, <c>t-shirt</c> and <c>yo-yo</c>, so a hyphen-separated passphrase cannot
    /// be split back into the words it was counted in. A full stop appears in no word,
    /// and is already inside <see cref="Symbols"/>.
    /// </remarks>
    public const char DefaultSeparator = '.';

    /// <summary>The four classes, in the order they appear in a generated alphabet.</summary>
    internal static PasswordAlphabet[] Classes { get; } =
    [
        PasswordAlphabet.Lowercase,
        PasswordAlphabet.Uppercase,
        PasswordAlphabet.Digits,
        PasswordAlphabet.Symbols,
    ];

    /// <summary>Fills <paramref name="destination"/> with a password.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <param name="destination">Exactly <see cref="PasswordRecipe.Length"/> characters of space.</param>
    /// <exception cref="ArgumentException">The recipe is invalid, or the span is the wrong size.</exception>
    /// <exception cref="InvalidOperationException">No draw satisfied the recipe.</exception>
    /// <remarks>
    /// <para>
    /// <b>Every selected class appears, with its minimum and within the run limit, by discarding a draw that
    /// misses and drawing again</b> rather than by overwriting positions or shuffling a seeded set. Both of those need an
    /// argument about the distribution they leave behind. This one does not: rejecting draws from a
    /// uniform distribution is uniform over what survives.
    /// </para>
    /// <para>
    /// <b>There is no passphrase <c>Fill</c>.</b> A word count and a separator do not determine a
    /// character count — the list's words run from three to nine letters — so a caller cannot size
    /// the span before the draw, and the exact-size contract above could not be honoured.
    /// <see cref="Append(PassphraseRecipe, SecretBuffer)"/> is the primitive on that side.
    /// </para>
    /// </remarks>
    public static void Fill(PasswordRecipe recipe, Span<char> destination)
    {
        if (!recipe.TryValidate(out var error))
        {
            throw new ArgumentException(error, nameof(recipe));
        }

        if (destination.Length != recipe.Length)
        {
            throw new ArgumentException(
                $"expected {recipe.Length} characters of space, got {destination.Length}",
                nameof(destination));
        }

        var alphabet = recipe.Characters();
        var wanted = Classes.Select(single => (Characters: recipe.Characters(single), Minimum: recipe.MinimumOf(single)))
            .Where(kind => kind.Characters.Length > 0)
            .ToArray();

        for (var attempt = 0; attempt < MaximumAttempts; attempt++)
        {
            RandomNumberGenerator.GetItems<char>(alphabet, destination);

            if (Meets(recipe, wanted, destination))
            {
                return;
            }
        }

        destination.Clear();
        throw new InvalidOperationException(
            $"could not generate a password meeting the recipe in {MaximumAttempts} attempts");
    }

    /// <summary>Appends a freshly generated password to <paramref name="buffer"/>.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <param name="buffer">The buffer to append to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The recipe is invalid.</exception>
    /// <exception cref="InvalidOperationException">No draw satisfied the recipe.</exception>
    public static void Append(PasswordRecipe recipe, SecretBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        var generated = new char[recipe.Length];

        try
        {
            Fill(recipe, generated);
            buffer.Append(generated);
        }
        finally
        {
            Array.Clear(generated);
        }
    }

    /// <summary>Appends a freshly generated passphrase to <paramref name="buffer"/>.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <param name="buffer">The buffer to append to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The recipe is invalid.</exception>
    /// <remarks>
    /// <para>
    /// <b>The draw is the one the character generator makes, with <c>T</c> as
    /// <see cref="string"/>.</b> <c>GetItems</c> is generic and documented as free of modulo bias,
    /// so law 6 is satisfied here for the same reason and by the same call: no index arithmetic
    /// of ours stands between the entropy source and the word.
    /// </para>
    /// <para>
    /// The words go straight into the caller's buffer with the separator between them, so the
    /// passphrase never exists as a <see cref="string"/> on the way. The drawn words themselves
    /// are references into <see cref="WordList"/> and are not copies to clear; what identifies the
    /// secret is which of them were chosen, and that array is released with the frame.
    /// </para>
    /// </remarks>
    public static void Append(PassphraseRecipe recipe, SecretBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        if (!recipe.TryValidate(out var error))
        {
            throw new ArgumentException(error, nameof(recipe));
        }

        var drawn = new string[recipe.WordCount];
        RandomNumberGenerator.GetItems(WordList.Words, drawn.AsSpan());

        // GetInt32 is documented as uniform over its range, so the number's word and digit need no arithmetic of ours.
        var numbered = recipe.AddNumber ? RandomNumberGenerator.GetInt32(drawn.Length) : -1;

        for (var i = 0; i < drawn.Length; i++)
        {
            if (i > 0)
            {
                buffer.Append(recipe.Separator);
            }

            if (recipe.Capitalize)
            {
                buffer.Append(InvariantUpper.Of(drawn[i][0]));
                buffer.Append(drawn[i].AsSpan(1));
            }
            else
            {
                buffer.Append(drawn[i]);
            }

            if (i == numbered)
            {
                buffer.Append((char)('0' + RandomNumberGenerator.GetInt32(10)));
            }
        }
    }

    /// <summary>Appends a freshly generated secret of either kind to <paramref name="buffer"/>.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <param name="buffer">The buffer to append to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The recipe is invalid.</exception>
    public static void Append(SecretRecipe recipe, SecretBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        recipe.Append(buffer);
    }

    /// <summary>Appends a secret keypaste would also save from a page, since chance can spell what it refuses, such as <c>%word%</c>. A recipe that leaves hardly anything else gets the last try.</summary>
    /// <param name="recipe">What to generate.</param>
    /// <param name="buffer">The buffer, which holds this secret alone afterwards.</param>
    /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The recipe is invalid.</exception>
    public static void Make(SecretRecipe recipe, SecretBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        for (var tries = 0; tries == 0 || (tries < 100 && KeePassPlaceholders.StandsForAnotherValue(new string(buffer.Value))); tries++)
        {
            buffer.Clear();
            Append(recipe, buffer);
        }
    }

    /// <summary>Every character of one class, before any exclusion.</summary>
    internal static string SourceOf(PasswordAlphabet single) => single switch
    {
        PasswordAlphabet.Lowercase => "abcdefghijklmnopqrstuvwxyz",
        PasswordAlphabet.Uppercase => "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
        PasswordAlphabet.Digits => "0123456789",
        PasswordAlphabet.Symbols => Symbols,
        _ => string.Empty,
    };

    /// <summary>The class a character belongs to: a letter's case, a digit, printable ASCII punctuation, or none.</summary>
    internal static PasswordAlphabet ClassOf(char c) => c switch
    {
        >= 'a' and <= 'z' => PasswordAlphabet.Lowercase,
        >= 'A' and <= 'Z' => PasswordAlphabet.Uppercase,
        >= '0' and <= '9' => PasswordAlphabet.Digits,
        > ' ' and < (char)0x7F => PasswordAlphabet.Symbols,
        _ => PasswordAlphabet.None,
    };

    /// <summary>What a class is called in a sentence.</summary>
    internal static string NameOf(PasswordAlphabet single) => single switch
    {
        PasswordAlphabet.Lowercase => "lower-case letters",
        PasswordAlphabet.Uppercase => "upper-case letters",
        PasswordAlphabet.Digits => "digits",
        _ => "symbols",
    };

    private static bool Meets(PasswordRecipe recipe, (string Characters, int Minimum)[] wanted, ReadOnlySpan<char> candidate)
    {
        foreach (var (characters, minimum) in wanted)
        {
            if (Count(candidate, characters) < minimum)
            {
                return false;
            }
        }

        return (recipe.MaximumRepeating == 0 || LongestRepeat(candidate) <= recipe.MaximumRepeating)
            && (recipe.MaximumSequential == 0 || LongestSequence(candidate) <= recipe.MaximumSequential);
    }

    private static int Count(ReadOnlySpan<char> candidate, string wanted)
    {
        var count = 0;

        foreach (var c in candidate)
        {
            if (wanted.Contains(c, StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }

    private static int LongestRepeat(ReadOnlySpan<char> candidate)
    {
        var longest = 0;
        var run = 0;

        for (var i = 0; i < candidate.Length; i++)
        {
            run = i > 0 && candidate[i] == candidate[i - 1] ? run + 1 : 1;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    /// <summary>The longest run of characters each one code after the one before, or each one before.</summary>
    private static int LongestSequence(ReadOnlySpan<char> candidate)
    {
        var longest = Math.Min(candidate.Length, 1);
        var run = 1;
        var step = 0;

        for (var i = 1; i < candidate.Length; i++)
        {
            var difference = candidate[i] - candidate[i - 1];
            run = difference is 1 or -1 ? (difference == step ? run + 1 : 2) : 1;
            step = difference;
            longest = Math.Max(longest, run);
        }

        return longest;
    }
}
