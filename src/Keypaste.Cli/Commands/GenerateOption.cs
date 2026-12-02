using System.CommandLine;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// The flags that shape a generated password or passphrase: <c>--generate</c> with them on the two verbs that store a
/// secret, <c>set</c> and <c>env set</c>, and the same flags on <c>keypaste generate</c>, which prints one.
/// </summary>
/// <remarks>
/// <para>
/// <b>On <c>set</c> and <c>env set</c> they generate <i>into the vault</i>, and print only a count.</b>
/// <c>keypaste get</c> requires <c>--reveal</c> before it will put a password on stdout, because stdout is shell history,
/// scrollback and CI logs, and generating where the value is already being stored needs no such exception: the password
/// goes into the vault and the only thing printed is what kind and how much of it there was.
/// </para>
/// <para>
/// Their help lists <c>--generate</c> alone and points to <c>keypaste generate --help</c>, which lists the shaping flags,
/// so the short help stays short and a recipe can be tried there before it is stored. One parser reads both, so the
/// verbs cannot drift into two spellings or two defaults of the same recipe.
/// </para>
/// </remarks>
internal sealed class GenerateOption
{
    private static readonly Option<bool> _generate = Syntax.Flag("--generate", "generate the value; `keypaste generate --help` shows how to shape it");

    /// <summary>The shaping flags <c>set</c> and <c>env set</c> take, hidden from their help.</summary>
    private static readonly GenerateOption _stored = new(hidden: true);

    private readonly Option<string> _length;
    private readonly Option<string> _words;
    private readonly Option<string> _separator;
    private readonly Option<bool> _noSymbols;
    private readonly Option<bool> _noLookalikes;

    private GenerateOption(bool hidden)
    {
        _length = Syntax.Value("--length", "N", $"that many characters, {PasswordGenerator.DefaultLength} by default");
        _words = Syntax.Value("--words", "N", $"a passphrase of that many words instead, {PasswordGenerator.MinimumWords} to {PasswordGenerator.MaximumWords}");
        _separator = Syntax.Value("--separator", "C", $"between the words, {PasswordGenerator.DefaultSeparator} by default");
        _noSymbols = Syntax.Flag("--no-symbols", "letters and digits only");
        _noLookalikes = Syntax.Flag("--no-lookalikes", "leave out characters that look alike");
        Shaping = [_length, _noSymbols, _noLookalikes, _words, _separator];

        foreach (var option in Shaping)
        {
            option.Hidden = hidden;
        }
    }

    /// <summary>The shaping flags <c>keypaste generate</c> takes, listed in its help.</summary>
    internal static GenerateOption Listed { get; } = new(hidden: false);

    /// <summary><c>--generate</c> and the shaping flags, for <c>set</c>'s and <c>env set</c>'s initializer.</summary>
    internal static Option[] Options { get; } = [_generate, .. _stored.Shaping];

    /// <summary>The flags that shape the recipe, in the order help lists them.</summary>
    internal Option[] Shaping { get; }

    /// <summary>Reads <c>--generate</c> and its shaping flags.</summary>
    /// <param name="line">The parsed command line.</param>
    /// <param name="recipe">What to generate, or null when <c>--generate</c> was not given.</param>
    /// <param name="error">A message naming the problem, or empty.</param>
    /// <returns><see langword="false"/> on a usage mistake.</returns>
    /// <remarks>
    /// A shaping flag without <c>--generate</c> is an error rather than a no-op. Somebody typing
    /// <c>--length 32</c> and getting a prompt has been ignored, not helped.
    /// </remarks>
    internal static bool TryRead(ParseResult line, out SecretRecipe? recipe, out string error)
    {
        recipe = null;

        if (!line.GetValue(_generate))
        {
            error = _stored.AnyGiven(line)
                ? "--length, --words, --separator, --no-symbols and --no-lookalikes only mean something with --generate"
                : string.Empty;
            return error.Length == 0;
        }

        if (!_stored.TryShape(line, out var shaped, out error))
        {
            return false;
        }

        recipe = shaped;
        return true;
    }

    private bool AnyGiven(ParseResult line) =>
        line.GetValue(_length) is not null
        || line.GetValue(_words) is not null
        || line.GetValue(_separator) is not null
        || line.GetValue(_noSymbols)
        || line.GetValue(_noLookalikes);

    /// <summary>Reads the shaping flags into a recipe, <see cref="SecretRecipe.Default"/>'s twenty characters when none is given.</summary>
    /// <param name="line">The parsed command line.</param>
    /// <param name="recipe">What to generate.</param>
    /// <param name="error">A message naming the problem, or empty.</param>
    /// <returns><see langword="false"/> on a usage mistake.</returns>
    /// <remarks>
    /// Mixing the character flags with <c>--words</c> is an error: the two describe different kinds of secret, and silently
    /// honouring one of them is a guess.
    /// </remarks>
    internal bool TryShape(ParseResult line, out SecretRecipe recipe, out string error)
    {
        recipe = default;

        var lengthText = line.GetValue(_length);
        var wordsText = line.GetValue(_words);
        var separatorText = line.GetValue(_separator);
        var shapedAsCharacters = lengthText is not null || line.GetValue(_noSymbols) || line.GetValue(_noLookalikes);

        if (shapedAsCharacters && wordsText is not null)
        {
            error = "--words and --length, --no-symbols and --no-lookalikes describe different kinds of secret; pick one";
            return false;
        }

        if (separatorText is not null && wordsText is null)
        {
            error = "--separator only means something with --words";
            return false;
        }

        return wordsText is null
            ? TryReadCharacters(line, lengthText, out recipe, out error)
            : TryReadWords(wordsText, separatorText, out recipe, out error);
    }

    private bool TryReadCharacters(ParseResult line, string? lengthText, out SecretRecipe recipe, out string error)
    {
        recipe = default;

        var length = PasswordGenerator.DefaultLength;
        if (lengthText is not null
            && !int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out length))
        {
            error = "--length needs a whole number of characters";
            return false;
        }

        var candidate = PasswordRecipe.Default with
        {
            Length = length,
            Alphabet = line.GetValue(_noSymbols)
                ? PasswordAlphabet.Lowercase | PasswordAlphabet.Uppercase | PasswordAlphabet.Digits
                : PasswordAlphabet.Default,
            ExcludeLookalikes = line.GetValue(_noLookalikes),
        };

        if (!candidate.TryValidate(out error))
        {
            return false;
        }

        recipe = SecretRecipe.For(candidate);
        return true;
    }

    private static bool TryReadWords(string wordsText, string? separatorText, out SecretRecipe recipe, out string error)
    {
        recipe = default;

        if (!int.TryParse(wordsText, NumberStyles.None, CultureInfo.InvariantCulture, out var words))
        {
            error = "--words needs a whole number of words";
            return false;
        }

        if (separatorText is { Length: not 1 })
        {
            error = "--separator needs a single character";
            return false;
        }

        var candidate = new PassphraseRecipe
        {
            WordCount = words,
            Separator = separatorText?[0] ?? PasswordGenerator.DefaultSeparator,
        };

        if (!candidate.TryValidate(out error))
        {
            return false;
        }

        recipe = SecretRecipe.For(candidate);
        return true;
    }
}
