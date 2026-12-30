namespace Keypaste.Core;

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
    /// <summary>How many draws that miss the recipe are discarded before giving up.</summary>
    /// <remarks>
    /// A fail-closed backstop, not a tuning knob. <see cref="PasswordRecipe.TryValidate"/> refuses a recipe met by
    /// fewer than <see cref="PasswordRecipe.MinimumAcceptance"/> of draws, so for any recipe it admits the chance of all of these
    /// missing is below (1 − 0.003)^10,000, about one in ten trillion. A draw is at most 256 characters, so the
    /// worst case is a few milliseconds.
    /// </remarks>
    public const int MaximumAttempts = 10_000;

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
        var wanted = PasswordRecipe.Classes.Select(single => (Characters: recipe.Characters(single), Minimum: recipe.MinimumOf(single)))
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

        switch (recipe.Kind)
        {
            case SecretRecipeKind.Words:
                Append(recipe.Words, buffer);
                break;
            default:
                Append(recipe.Characters, buffer);
                break;
        }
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
