using System.CommandLine;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// The flags that shape a generated password or passphrase: <c>--generate</c> with them on the two verbs that store a
/// secret, <c>set</c> and <c>project set</c>, and the same flags on <c>keypaste generate</c>, which prints one.
/// </summary>
/// <remarks>
/// <para>
/// <b>On <c>set</c> and <c>project set</c> they generate <i>into the vault</i>, and print only a count.</b>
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

    /// <summary>The shaping flags <c>set</c> and <c>project set</c> take, hidden from their help.</summary>
    private static readonly GenerateOption _stored = new(hidden: true);

    private readonly Option<string> _length;
    private readonly Option<bool> _noUpper;
    private readonly Option<bool> _noLower;
    private readonly Option<bool> _noDigits;
    private readonly Option<bool> _noSymbols;
    private readonly Option<string> _symbols;
    private readonly Option<string> _exclude;
    private readonly Option<bool> _noLookalikes;
    private readonly Option<string> _minDigits;
    private readonly Option<string> _minSymbols;
    private readonly Option<string> _rules;
    private readonly Option<string> _site;
    private readonly Option<string> _words;
    private readonly Option<string> _separator;
    private readonly Option<bool> _capitalize;
    private readonly Option<bool> _number;

    private GenerateOption(bool hidden)
    {
        _length = Syntax.Value("--length", "N", $"that many characters, {PasswordGenerator.DefaultLength} by default");
        _noUpper = Syntax.Flag("--no-upper", "no upper-case letters");
        _noLower = Syntax.Flag("--no-lower", "no lower-case letters");
        _noDigits = Syntax.Flag("--no-digits", "no digits");
        _noSymbols = Syntax.Flag("--no-symbols", "no symbols");
        _symbols = Syntax.Value("--symbols", "SET", $"the symbols to use, {PasswordGenerator.Symbols} by default");
        _exclude = Syntax.Value("--exclude", "CHARS", "leave out these characters");
        _noLookalikes = Syntax.Flag("--no-lookalikes", "leave out characters that look alike");
        _minDigits = Syntax.Value("--min-digits", "N", "at least that many digits");
        _minSymbols = Syntax.Value("--min-symbols", "N", "at least that many symbols");
        _rules = Syntax.Value("--rules", "RULES", "meet a site's rules, written as its passwordrules");
        _site = Syntax.Value("--site", "DOMAIN", "meet the rules keypaste knows for that site");
        _words = Syntax.Value("--words", "N", $"a passphrase of that many words instead, {PasswordGenerator.MinimumWords} to {PasswordGenerator.MaximumWords}");
        _separator = Syntax.Value("--separator", "C", $"between the words, {PasswordGenerator.DefaultSeparator} by default");
        _capitalize = Syntax.Flag("--capitalize", "start each word with a capital");
        _number = Syntax.Flag("--number", "add a digit to one word");
        Shaping =
        [
            _length, _noUpper, _noLower, _noDigits, _noSymbols, _symbols, _exclude, _noLookalikes, _minDigits, _minSymbols,
            _rules, _site, _words, _separator, _capitalize, _number,
        ];

        foreach (var option in Shaping)
        {
            option.Hidden = hidden;
        }
    }

    /// <summary>The shaping flags <c>keypaste generate</c> takes, listed in its help.</summary>
    internal static GenerateOption Listed { get; } = new(hidden: false);

    /// <summary><c>--generate</c> and the shaping flags, for <c>set</c>'s and <c>project set</c>'s initializer.</summary>
    internal static Option[] Options { get; } = [_generate, .. _stored.Shaping];

    /// <summary>The flags that shape the recipe, in the order help lists them.</summary>
    internal Option[] Shaping { get; }

    /// <summary>The flags that shape a password of characters, and only that.</summary>
    private Option[] CharacterFlags => [_length, _noUpper, _noLower, _noDigits, _noSymbols, _symbols, _exclude, _noLookalikes, _minDigits, _minSymbols];

    /// <summary>The flags that shape a passphrase, besides <c>--words</c>.</summary>
    private Option[] WordFlags => [_separator, _capitalize, _number];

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
            error = FirstGiven(line, _stored.Shaping) is { } given
                ? $"{given} only means something with --generate"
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

    /// <summary>Reads the shaping flags into a recipe, <see cref="SecretRecipe.Default"/>'s twenty characters when none is given.</summary>
    /// <param name="line">The parsed command line.</param>
    /// <param name="recipe">What to generate.</param>
    /// <param name="error">A message naming the problem, or empty.</param>
    /// <returns><see langword="false"/> on a usage mistake.</returns>
    /// <remarks>
    /// Mixing the character flags with <c>--words</c> is an error: the two describe different kinds of secret, and silently
    /// honouring one of them is a guess. <c>--rules</c> and <c>--site</c> decide every set, so of the character flags only
    /// <c>--length</c> and <c>--no-lookalikes</c> go with them.
    /// </remarks>
    internal bool TryShape(ParseResult line, out SecretRecipe recipe, out string error)
    {
        recipe = default;

        var wordsText = line.GetValue(_words);
        var rulesText = line.GetValue(_rules);
        var siteText = line.GetValue(_site);

        if (wordsText is null && FirstGiven(line, WordFlags) is { } wordFlag)
        {
            error = $"{wordFlag} only means something with --words";
            return false;
        }

        if (wordsText is not null && FirstGiven(line, [.. CharacterFlags, _rules, _site]) is { } characterFlag)
        {
            error = $"--words and {characterFlag} describe different kinds of secret; pick one";
            return false;
        }

        if (rulesText is not null && siteText is not null)
        {
            error = "--rules and --site each give the rules; pick one";
            return false;
        }

        if ((rulesText ?? siteText) is not null
            && FirstGiven(line, [_noUpper, _noLower, _noDigits, _noSymbols, _symbols, _exclude, _minDigits, _minSymbols]) is { } setFlag)
        {
            error = $"{(rulesText is not null ? "--rules" : "--site")} decides which characters to use, so {setFlag} can't go with it";
            return false;
        }

        if (line.GetValue(_noSymbols) && line.GetValue(_symbols) is not null)
        {
            error = "--no-symbols and --symbols contradict each other; pick one";
            return false;
        }

        if (wordsText is not null)
        {
            return TryReadWords(line, wordsText, out recipe, out error);
        }

        return (rulesText ?? siteText) is not null
            ? TryReadRules(line, rulesText, siteText, out recipe, out error)
            : TryReadCharacters(line, out recipe, out error);
    }

    private static string? FirstGiven(ParseResult line, Option[] options)
    {
        foreach (var option in options)
        {
            var given = option switch
            {
                Option<bool> flag => line.GetValue(flag),
                Option<string> value => line.GetValue(value) is not null,
                _ => false,
            };

            if (given)
            {
                return option.Name;
            }
        }

        return null;
    }

    private bool TryReadCharacters(ParseResult line, out SecretRecipe recipe, out string error)
    {
        recipe = default;

        if (!TryCount(line, _length, "--length needs a whole number of characters", PasswordGenerator.DefaultLength, out var length, out error)
            || !TryCount(line, _minDigits, "--min-digits needs a whole number", 0, out var minDigits, out error)
            || !TryCount(line, _minSymbols, "--min-symbols needs a whole number", 0, out var minSymbols, out error))
        {
            return false;
        }

        var candidate = PasswordRecipe.Default with
        {
            Length = length,
            Alphabet = (line.GetValue(_noUpper) ? PasswordAlphabet.None : PasswordAlphabet.Uppercase)
                | (line.GetValue(_noLower) ? PasswordAlphabet.None : PasswordAlphabet.Lowercase)
                | (line.GetValue(_noDigits) ? PasswordAlphabet.None : PasswordAlphabet.Digits)
                | (line.GetValue(_noSymbols) ? PasswordAlphabet.None : PasswordAlphabet.Symbols),
            ExcludeLookalikes = line.GetValue(_noLookalikes),
            SymbolSet = line.GetValue(_symbols),
            Excluded = line.GetValue(_exclude),
            MinimumDigits = minDigits,
            MinimumSymbols = minSymbols,
        };

        if (!candidate.TryValidate(out error))
        {
            return false;
        }

        recipe = SecretRecipe.For(candidate);
        return true;
    }

    private bool TryReadRules(ParseResult line, string? rulesText, string? siteText, out SecretRecipe recipe, out string error)
    {
        recipe = default;

        int? length = null;
        if (line.GetValue(_length) is not null)
        {
            if (!TryCount(line, _length, "--length needs a whole number of characters", 0, out var asked, out error))
            {
                return false;
            }

            length = asked;
        }

        var source = "--rules";
        if (siteText is not null)
        {
            if (!SitePasswordRules.TryFind(siteText, out var domain, out var found))
            {
                error = $"no password rules known for '{siteText}'; give the site's own with --rules";
                return false;
            }

            source = $"{domain}'s rules";
            rulesText = found;
        }

        if (!PasswordRules.TryParse(rulesText!, out var rules, out error))
        {
            error = $"{source}: {error}";
            return false;
        }

        if (!rules.TryRecipe(length, out var candidate, out error))
        {
            error = $"{source}: {error}";
            return false;
        }

        candidate = candidate with { ExcludeLookalikes = line.GetValue(_noLookalikes) };

        if (!candidate.TryValidate(out error))
        {
            error = $"{source}: {error}";
            return false;
        }

        recipe = SecretRecipe.For(candidate);
        return true;
    }

    private bool TryReadWords(ParseResult line, string wordsText, out SecretRecipe recipe, out string error)
    {
        recipe = default;

        if (!int.TryParse(wordsText, NumberStyles.None, CultureInfo.InvariantCulture, out var words))
        {
            error = "--words needs a whole number of words";
            return false;
        }

        var separatorText = line.GetValue(_separator);

        if (separatorText is { Length: not 1 })
        {
            error = "--separator needs a single character";
            return false;
        }

        var candidate = new PassphraseRecipe
        {
            WordCount = words,
            Separator = separatorText?[0] ?? PasswordGenerator.DefaultSeparator,
            Capitalize = line.GetValue(_capitalize),
            AddNumber = line.GetValue(_number),
        };

        if (!candidate.TryValidate(out error))
        {
            return false;
        }

        recipe = SecretRecipe.For(candidate);
        return true;
    }

    private static bool TryCount(ParseResult line, Option<string> option, string refusal, int fallback, out int count, out string error)
    {
        count = fallback;
        error = string.Empty;

        if (line.GetValue(option) is { } text && !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count))
        {
            error = refusal;
            return false;
        }

        return true;
    }
}
