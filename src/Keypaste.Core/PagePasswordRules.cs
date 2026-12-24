using System.Globalization;

namespace Keypaste.Core;

/// <summary>
/// The recipe a browser's request for a new password is generated from: what the page's password field states, else what the
/// bundled library records for its site, else keypaste's default, each held to the field's lengths.
/// </summary>
/// <remarks>
/// <para>
/// The field's <c>passwordrules</c> come first, since the page says them itself; then <see cref="SitePasswordRules"/>' entry for
/// the site; then the field's <c>pattern</c> when <see cref="TryConvertPattern"/> can read it as rules; then
/// <see cref="PasswordRecipe.Default"/>. The field's <c>minlength</c> and <c>maxlength</c> narrow whichever is used, as a
/// <c>minlength:</c> and <c>maxlength:</c> rule would. A password is <see cref="PasswordGenerator.DefaultLength"/> characters long
/// when the rules allow it, and otherwise the nearest length they allow.
/// </para>
/// <para>
/// The rules only preset the generator (THREATS.md T-70): a page or a library entry can ask for a weaker password than keypaste's
/// default, never one shorter than <see cref="PasswordGenerator.MinimumLength"/>, which is refused instead.
/// </para>
/// </remarks>
public static class PagePasswordRules
{
    /// <summary>The recipe for a page's password field.</summary>
    /// <param name="host">The page's host, from the tab's address.</param>
    /// <param name="passwordRules">The field's <c>passwordrules</c>, or empty.</param>
    /// <param name="minLength">The field's <c>minlength</c>, or null.</param>
    /// <param name="maxLength">The field's <c>maxlength</c>, or null.</param>
    /// <param name="pattern">The field's <c>pattern</c>, or empty.</param>
    /// <param name="recipe">The recipe.</param>
    /// <param name="source">Where its rules came from, in words a log line completes, such as <c>the page's rules</c>.</param>
    /// <param name="error">Why no password can meet them, or empty.</param>
    /// <returns>Whether a recipe meets them.</returns>
    public static bool TryRecipe(
        string host,
        string passwordRules,
        int? minLength,
        int? maxLength,
        string pattern,
        out PasswordRecipe recipe,
        out string source,
        out string error) =>
        TryRead(host, passwordRules, minLength, maxLength, pattern, out recipe, out _, out source, out error);

    /// <summary>The recipe for a page's password field with what the person chose in the browser's popup, held to what the site takes.</summary>
    /// <param name="host">The page's host, from the tab's address.</param>
    /// <param name="passwordRules">The field's <c>passwordrules</c>, or empty.</param>
    /// <param name="minLength">The field's <c>minlength</c>, or null.</param>
    /// <param name="maxLength">The field's <c>maxlength</c>, or null.</param>
    /// <param name="pattern">The field's <c>pattern</c>, or empty.</param>
    /// <param name="settings">What the person chose.</param>
    /// <param name="recipe">The recipe.</param>
    /// <param name="limits">What the site takes, such as <c>min=8 max=16 upper lower digits</c>, or empty when it states nothing.</param>
    /// <param name="source">Where the site's rules came from, in words a log line completes.</param>
    /// <param name="error">Why nothing can meet both, or empty.</param>
    /// <returns>Whether a recipe meets both.</returns>
    public static bool TryRecipe(
        string host,
        string passwordRules,
        int? minLength,
        int? maxLength,
        string pattern,
        BrowserGeneratorSettings settings,
        out SecretRecipe recipe,
        out string limits,
        out string source,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(settings);

        recipe = default;
        limits = string.Empty;

        if (!TryRead(host, passwordRules, minLength, maxLength, pattern, out var site, out var rules, out source, out error))
        {
            return false;
        }

        limits = rules is null ? string.Empty : Limits(site, rules);

        if (settings.Words is { } words)
        {
            recipe = SecretRecipe.For(words);
            return words.TryValidate(out error) && (rules is null || Takes(words, rules, out error));
        }

        var chosen = Chosen(site, rules, settings.Characters);
        recipe = SecretRecipe.For(chosen);
        return chosen.TryValidate(out error);
    }

    // The person's kinds among those the site takes, with any kind back that a rule of the site can't be met without.
    private static PasswordRecipe Chosen(PasswordRecipe site, PasswordRules? rules, PasswordRecipe asked)
    {
        var alphabet = site.Alphabet & asked.Alphabet;

        foreach (var rule in rules?.Required ?? [])
        {
            var meets = PasswordGenerator.Classes.Where(single => (site.Alphabet & single) != 0
                && site.Characters(single) is { Length: > 0 } characters
                && characters.All(c => rule.Contains(c, StringComparison.Ordinal))).ToList();

            if (meets.Count > 0 && !meets.Any(single => (alphabet & single) != 0))
            {
                alphabet |= meets[0];
            }
        }

        var shortest = Math.Max(rules?.MinimumLength ?? 0, PasswordGenerator.MinimumLength);
        var longest = Math.Min(rules?.MaximumLength ?? PasswordGenerator.MaximumLength, PasswordGenerator.MaximumLength);

        return site with
        {
            Length = Math.Clamp(asked.Length, shortest, longest),
            Alphabet = alphabet,
            SymbolSet = (alphabet & PasswordAlphabet.Symbols) != 0 ? site.SymbolSet : null,
            ExcludeLookalikes = asked.ExcludeLookalikes,
        };
    }

    // A passphrase is drawn whole, so the site must take the longest one its settings can make and every character any of them can hold.
    private static bool Takes(PassphraseRecipe words, PasswordRules rules, out string error)
    {
        var longest = (words.WordCount * WordList.LongestWord) + words.WordCount - 1 + (words.AddNumber ? 1 : 0);
        var shortest = (words.WordCount * WordList.ShortestWord) + words.WordCount - 1;
        var lower = PasswordGenerator.SourceOf(PasswordAlphabet.Lowercase);
        var upper = PasswordGenerator.SourceOf(PasswordAlphabet.Uppercase);
        var digits = PasswordGenerator.SourceOf(PasswordAlphabet.Digits);
        var holds = WordList.Characters + words.Separator + (words.Capitalize ? upper : string.Empty) + (words.AddNumber ? digits : string.Empty);

        // Every passphrase holds each of these: some lower-case letter, its separator, and a capital or a digit where asked for.
        bool Meets(string rule) => rule.Contains(words.Separator, StringComparison.Ordinal)
            || lower.All(c => rule.Contains(c, StringComparison.Ordinal))
            || (words.Capitalize && upper.All(c => rule.Contains(c, StringComparison.Ordinal)))
            || (words.AddNumber && digits.All(c => rule.Contains(c, StringComparison.Ordinal)));

        error = longest > (rules.MaximumLength ?? int.MaxValue) || shortest < (rules.MinimumLength ?? 0) || rules.MaximumRepeating is not null || rules.MaximumSequential is not null
            || !holds.All(c => rules.Allowed.Contains(c, StringComparison.Ordinal)) || !rules.Required.All(Meets)
                ? "a passphrase the site takes"
                : string.Empty;
        return error.Length == 0;
    }

    private static string Limits(PasswordRecipe site, PasswordRules rules)
    {
        List<string> said = [];

        if (rules.MinimumLength is { } shortest)
        {
            said.Add(string.Create(CultureInfo.InvariantCulture, $"min={shortest}"));
        }

        if (rules.MaximumLength is { } longest)
        {
            said.Add(string.Create(CultureInfo.InvariantCulture, $"max={longest}"));
        }

        foreach (var (single, name) in new[] { (PasswordAlphabet.Uppercase, "upper"), (PasswordAlphabet.Lowercase, "lower"), (PasswordAlphabet.Digits, "digits"), (PasswordAlphabet.Symbols, "symbols") })
        {
            if ((site.Alphabet & single) != 0)
            {
                said.Add(name);
            }
        }

        return string.Join(' ', said);
    }

    private static bool TryRead(
        string host,
        string passwordRules,
        int? minLength,
        int? maxLength,
        string pattern,
        out PasswordRecipe recipe,
        out PasswordRules? parsed,
        out string source,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(passwordRules);
        ArgumentNullException.ThrowIfNull(pattern);

        recipe = default;
        parsed = null;
        string? rules;

        if (passwordRules.Trim().Length > 0)
        {
            (rules, source) = (passwordRules, "the page's rules");
        }
        else if (host.Length > 0 && SitePasswordRules.TryFind(host, out var domain, out var found))
        {
            (rules, source) = (found, $"{domain}'s rules in keypaste's library");
        }
        else if (TryConvertPattern(pattern, out var converted))
        {
            (rules, source) = (converted, "the page's pattern");
        }
        else
        {
            (rules, source) = (null, "keypaste's default");
        }

        var lengths = string.Concat(
            minLength is { } shortest ? string.Create(CultureInfo.InvariantCulture, $" minlength: {shortest};") : string.Empty,
            maxLength is { } longest ? string.Create(CultureInfo.InvariantCulture, $" maxlength: {longest};") : string.Empty);

        if (rules is null && lengths.Length == 0)
        {
            recipe = PasswordRecipe.Default;
            error = string.Empty;
            return true;
        }

        // keypaste's default alphabet stands in for rules the field doesn't state, so its lengths alone narrow the default.
        var text = (rules ?? $"allowed: upper, lower, digit, {Listed(PasswordGenerator.Symbols)};").TrimEnd();

        if (!text.EndsWith(';', StringComparison.Ordinal))
        {
            text += ";";
        }

        if (!PasswordRules.TryParse(text + lengths, out parsed, out error))
        {
            error = $"{source}: {error}";
            return false;
        }

        if (parsed.MinimumLength > Math.Min(parsed.MaximumLength ?? int.MaxValue, PasswordGenerator.MaximumLength))
        {
            error = $"{source}: a password can't be as long as they ask";
            return false;
        }

        var length = Math.Clamp(
            PasswordGenerator.DefaultLength,
            Math.Max(parsed.MinimumLength ?? 0, PasswordGenerator.MinimumLength),
            Math.Max(Math.Min(parsed.MaximumLength ?? int.MaxValue, PasswordGenerator.MaximumLength), PasswordGenerator.MinimumLength));

        if (!parsed.TryRecipe(length, out recipe, out error) || !recipe.TryValidate(out error))
        {
            error = $"{source}: {error}";
            recipe = default;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Reads a field's <c>pattern</c> as password rules when it is simple: an optional <c>^</c>, lookaheads such as <c>(?=.*\d)</c>,
    /// each read as a required class, then one character class with a count, then an optional <c>$</c>.
    /// </summary>
    /// <param name="pattern">The pattern as the page wrote it.</param>
    /// <param name="rules">The rules in the <c>passwordrules</c> syntax.</param>
    /// <returns>Whether it was simple enough to read; anything else is left to keypaste's default.</returns>
    /// <remarks>
    /// A class may hold <c>a-z</c>, <c>A-Z</c>, <c>0-9</c>, printable ASCII listed one by one, <c>\d</c>, <c>\w</c> and <c>\s</c>-free
    /// shorthands <c>.</c> and <c>\S</c>; a negated class, an alternation or a group of any other kind is not read.
    /// </remarks>
    public static bool TryConvertPattern(string pattern, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? rules)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        rules = null;
        var text = pattern.Trim();
        var at = 0;
        var built = new StringBuilder();

        if (text.Length == 0)
        {
            return false;
        }

        if (text[at] == '^')
        {
            at++;
        }

        while (text.AsSpan(at).StartsWith("(?=.*", StringComparison.Ordinal))
        {
            at += 5;

            if (!TryClass(text, ref at, out var required) || at >= text.Length || text[at] != ')')
            {
                return false;
            }

            at++;
            built.Append(CultureInfo.InvariantCulture, $"required: {required}; ");
        }

        if (!TryClass(text, ref at, out var allowed) || !TryCount(text, ref at, out var minimum, out var maximum))
        {
            return false;
        }

        if (at < text.Length && text[at] == '$')
        {
            at++;
        }

        if (at != text.Length)
        {
            return false;
        }

        built.Append(CultureInfo.InvariantCulture, $"allowed: {allowed};");

        if (minimum > 0)
        {
            built.Append(CultureInfo.InvariantCulture, $" minlength: {minimum};");
        }

        if (maximum is { } most)
        {
            built.Append(CultureInfo.InvariantCulture, $" maxlength: {most};");
        }

        rules = built.ToString();
        return true;
    }

    /// <summary>Reads one class at <paramref name="at"/> as <c>passwordrules</c> classes.</summary>
    private static bool TryClass(string text, ref int at, out string classes)
    {
        classes = string.Empty;

        if (at >= text.Length)
        {
            return false;
        }

        if (text[at] == '.')
        {
            at++;
            classes = "ascii-printable";
            return true;
        }

        if (text[at] == '\\' && at + 1 < text.Length && Shorthand(text[at + 1]) is { } shorthand)
        {
            at += 2;
            classes = shorthand;
            return true;
        }

        if (text[at] != '[' || at + 1 >= text.Length || text[at + 1] == '^')
        {
            return false;
        }

        at++;
        var names = new List<string>();
        var listed = new StringBuilder();

        while (at < text.Length && text[at] != ']')
        {
            if (text[at] == '\\')
            {
                if (at + 1 >= text.Length)
                {
                    return false;
                }

                if (Shorthand(text[at + 1]) is { } inner)
                {
                    names.Add(inner);
                }
                else if (text[at + 1] is >= '!' and <= '~' && !char.IsAsciiLetterOrDigit(text[at + 1]))
                {
                    listed.Append(text[at + 1]);
                }
                else
                {
                    return false;
                }

                at += 2;
                continue;
            }

            if (at + 2 < text.Length && text[at + 1] == '-' && text[at + 2] != ']')
            {
                var range = text.Substring(at, 3);

                switch (range)
                {
                    case "a-z":
                        names.Add("lower");
                        break;
                    case "A-Z":
                        names.Add("upper");
                        break;
                    case "0-9":
                        names.Add("digit");
                        break;
                    default:
                        if (range[0] > range[2] || range[0] < ' ' || range[2] > '~')
                        {
                            return false;
                        }

                        for (var c = range[0]; c <= range[2]; c++)
                        {
                            listed.Append(c);
                        }

                        break;
                }

                at += 3;
                continue;
            }

            if (text[at] is < '!' or > '~')
            {
                return false;
            }

            listed.Append(text[at]);
            at++;
        }

        if (at >= text.Length)
        {
            return false;
        }

        at++;

        if (listed.Length > 0)
        {
            names.Add(Listed(listed.ToString()));
        }

        classes = string.Join(", ", names.Distinct(StringComparer.Ordinal));
        return classes.Length > 0;
    }

    /// <summary>Characters as a <c>passwordrules</c> class, where a <c>-</c> counts only first and a <c>]</c> only as <c>]]</c> at the end.</summary>
    private static string Listed(string characters) =>
        "[" + (characters.Contains('-', StringComparison.Ordinal) ? "-" : string.Empty)
        + string.Concat(characters.Where(c => c is not ('-' or ']')).Distinct())
        + (characters.Contains(']', StringComparison.Ordinal) ? "]]" : "]");

    private static string? Shorthand(char letter) => letter switch
    {
        'd' => "digit",
        'w' => "upper, lower, digit, [_]",
        'S' => "ascii-printable",
        _ => null,
    };

    /// <summary>Reads a count at <paramref name="at"/>: <c>{m,n}</c>, <c>{m,}</c>, <c>{m}</c>, <c>+</c> or <c>*</c>.</summary>
    private static bool TryCount(string text, ref int at, out int minimum, out int? maximum)
    {
        minimum = 0;
        maximum = null;

        if (at >= text.Length)
        {
            return false;
        }

        if (text[at] is '+' or '*')
        {
            minimum = text[at] == '+' ? 1 : 0;
            at++;
            return true;
        }

        if (text[at] != '{')
        {
            return false;
        }

        var close = text.IndexOf('}', at, StringComparison.Ordinal);

        if (close < 0)
        {
            return false;
        }

        var inside = text[(at + 1)..close].Split(',');
        at = close + 1;

        if (inside.Length is < 1 or > 2 || !int.TryParse(inside[0], NumberStyles.None, CultureInfo.InvariantCulture, out minimum))
        {
            return false;
        }

        if (inside.Length == 1)
        {
            maximum = minimum;
            return true;
        }

        if (inside[1].Length == 0)
        {
            return true;
        }

        if (!int.TryParse(inside[1], NumberStyles.None, CultureInfo.InvariantCulture, out var most) || most < minimum)
        {
            return false;
        }

        maximum = most;
        return true;
    }
}
