using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core;

/// <summary>
/// A site's password rules in the syntax of the HTML <c>passwordrules</c> attribute, as Apple's password-manager-resources
/// specifies it, and the recipe that meets them.
/// </summary>
/// <remarks>
/// <para>
/// The syntax is <c>name: value;</c> rules: <c>required:</c> and <c>allowed:</c> take character classes (<c>upper</c>,
/// <c>lower</c>, <c>digit</c>, <c>special</c>, <c>ascii-printable</c>, <c>unicode</c>, or <c>[…]</c> listing
/// characters), and <c>minlength:</c>, <c>maxlength:</c>, <c>max-repeating:</c> (the most of one character in a row),
/// <c>max-sequential:</c> (the longest run such as <c>abc</c> or <c>321</c>) and the older <c>max-consecutive:</c>, which
/// Apple's parser reads as both, take a number. Each
/// <c>required:</c> rule asks for one character from its classes; everything required or allowed may appear, and
/// with neither, any printable ASCII.
/// </para>
/// <para>
/// It parses as Apple's reference parser does: an unknown rule or class name is ignored, so a page naming a later
/// addition still presets what keypaste understands; in <c>[…]</c> a <c>-</c> counts only first, a <c>]</c> only as
/// <c>]]</c> at the end, and anything outside printable ASCII is dropped; a rule with no value, zero, or a number past
/// 2^53 is dropped. A value that is not a number, or a <c>[</c> never closed, is an error, since a person typing rules
/// wants to hear about a typo.
/// </para>
/// </remarks>
public sealed class PasswordRules
{
    /// <summary>Every printable ASCII character, space included, which <c>ascii-printable</c> names.</summary>
    private static readonly string _asciiPrintable = string.Concat(Enumerable.Range(0x20, 0x5F).Select(code => (char)code));

    private PasswordRules(IReadOnlyList<string> required, string allowed, int? minimumLength, int? maximumLength, int? maximumRepeating, int? maximumSequential)
    {
        Required = required;
        Allowed = allowed;
        MinimumLength = minimumLength;
        MaximumLength = maximumLength;
        MaximumRepeating = maximumRepeating;
        MaximumSequential = maximumSequential;
    }

    /// <summary>Each <c>required:</c> rule's characters, one of which a password must hold.</summary>
    public IReadOnlyList<string> Required { get; }

    /// <summary>Every character a password may hold: what is required or allowed, or all printable ASCII when neither is named.</summary>
    public string Allowed { get; }

    /// <summary>The <c>minlength:</c>, the largest when given more than once, or null.</summary>
    public int? MinimumLength { get; }

    /// <summary>The <c>maxlength:</c>, the smallest when given more than once, or null.</summary>
    public int? MaximumLength { get; }

    /// <summary>The <c>max-repeating:</c> or <c>max-consecutive:</c>, the smallest when given more than once, or null.</summary>
    public int? MaximumRepeating { get; }

    /// <summary>The <c>max-sequential:</c> or <c>max-consecutive:</c>, the smallest when given more than once, or null.</summary>
    public int? MaximumSequential { get; }

    /// <summary>Reads rules written in the <c>passwordrules</c> syntax.</summary>
    /// <param name="text">The rules, such as <c>minlength: 10; required: lower; required: digit;</c>.</param>
    /// <param name="rules">The rules, or null on an error.</param>
    /// <param name="error">What is wrong, or empty.</param>
    /// <returns>Whether the text parsed.</returns>
    public static bool TryParse(string text, [NotNullWhen(true)] out PasswordRules? rules, out string error)
    {
        ArgumentNullException.ThrowIfNull(text);

        rules = null;
        List<string> required = [];
        var allowed = new SortedSet<char>();
        int? minimum = null, maximum = null, repeating = null, sequential = null;
        var position = 0;

        while (true)
        {
            SkipSpace(text, ref position);

            if (position >= text.Length)
            {
                break;
            }

            if (text[position] == ';')
            {
                position++;
                continue;
            }

            var name = ReadIdentifier(text, ref position).ToLowerInvariant();
            SkipSpace(text, ref position);

            if (name.Length == 0 || position >= text.Length || text[position] != ':')
            {
                error = Invariant($"expected a rule such as 'minlength: 12;' at character {position + 1}");
                return false;
            }

            position++;

            switch (name)
            {
                case "required":
                case "allowed":
                    if (!TryReadClasses(text, ref position, out var characters, out error))
                    {
                        return false;
                    }

                    if (characters.Length > 0)
                    {
                        if (name == "required")
                        {
                            required.Add(characters);
                        }

                        allowed.UnionWith(characters);
                    }

                    break;

                case "minlength":
                case "maxlength":
                case "max-consecutive":
                case "max-repeating":
                case "max-sequential":
                    if (!TryReadNumber(text, ref position, out var read))
                    {
                        error = $"'{name}' needs a whole number";
                        return false;
                    }

                    if (read is not { } number)
                    {
                        break;
                    }

                    if (name == "minlength")
                    {
                        minimum = Math.Max(minimum ?? 0, number);
                    }
                    else if (name == "maxlength")
                    {
                        maximum = Math.Min(maximum ?? int.MaxValue, number);
                    }

                    if (name is "max-repeating" or "max-consecutive")
                    {
                        repeating = Math.Min(repeating ?? int.MaxValue, number);
                    }

                    if (name is "max-sequential" or "max-consecutive")
                    {
                        sequential = Math.Min(sequential ?? int.MaxValue, number);
                    }

                    break;

                default:
                    SkipRule(text, ref position);
                    break;
            }
        }

        rules = new PasswordRules(required, allowed.Count == 0 ? _asciiPrintable : string.Concat(allowed), minimum, maximum, repeating, sequential);
        error = string.Empty;
        return true;
    }

    /// <summary>The recipe whose every password meets these rules.</summary>
    /// <param name="length">The length asked for, or null for <see cref="PasswordGenerator.DefaultLength"/> brought within the rules' lengths.</param>
    /// <param name="recipe">The recipe, when it exists.</param>
    /// <param name="error">Why no recipe meets them, or empty.</param>
    /// <returns>Whether a recipe meets them.</returns>
    /// <remarks>
    /// <para>
    /// Each letter case and the digits are on when the rules allow any of them, with the ones they don't allow left out.
    /// The symbols are the allowed punctuation, narrowed to what each rule requiring only symbols names, and of those the
    /// ones <see cref="PasswordGenerator.Symbols"/> also holds, so a site that allows every symbol still gets none that
    /// break a shell; only when none of those remain are the site's own used.
    /// A space is never generated.
    /// </para>
    /// <para>
    /// Every class that is on appears, so a <c>required:</c> rule is met when its characters include all of one class's;
    /// a rule asking for one of a few letters, which no class guarantees, is refused with its reason, as is a
    /// <c>maxlength</c> below <see cref="PasswordGenerator.MinimumLength"/>, which keypaste never generates.
    /// </para>
    /// </remarks>
    public bool TryRecipe(int? length, out PasswordRecipe recipe, out string error)
    {
        recipe = default;

        var shortest = Math.Max(MinimumLength ?? 0, PasswordGenerator.MinimumLength);
        var longest = Math.Min(MaximumLength ?? int.MaxValue, PasswordGenerator.MaximumLength);

        if (MaximumLength < PasswordGenerator.MinimumLength)
        {
            error = Invariant($"the rules allow at most {MaximumLength} characters, and keypaste generates at least {PasswordGenerator.MinimumLength}");
            return false;
        }

        if (MinimumLength > PasswordGenerator.MaximumLength || shortest > longest)
        {
            error = Invariant($"the rules ask for at least {MinimumLength} characters and at most {MaximumLength}, which no password keypaste generates meets");
            return false;
        }

        if (length is { } asked && (asked < shortest || asked > longest))
        {
            error = Invariant($"the rules allow {shortest} to {longest} characters, and {asked} was asked for");
            return false;
        }

        var alphabet = PasswordAlphabet.None;
        var excluded = new StringBuilder();

        foreach (var single in new[] { PasswordAlphabet.Lowercase, PasswordAlphabet.Uppercase, PasswordAlphabet.Digits })
        {
            var source = PasswordGenerator.SourceOf(single);

            if (source.Any(Allowed.Contains))
            {
                alphabet |= single;
                excluded.Append(string.Concat(source.Where(c => !Allowed.Contains(c, StringComparison.Ordinal))));
            }
        }

        // A rule requiring one of a few symbols, and no letter or digit, narrows the symbols to those, so every drawn symbol meets it.
        var punctuation = string.Concat(Allowed.Where(c => PasswordGenerator.ClassOf(c) == PasswordAlphabet.Symbols
            && Required.All(rule => rule.Any(char.IsAsciiLetterOrDigit) || rule.Contains(c, StringComparison.Ordinal))));
        var safe = string.Concat(punctuation.Where(c => PasswordGenerator.Symbols.Contains(c, StringComparison.Ordinal)));
        var symbols = safe.Length > 0 ? safe : punctuation;

        if (symbols.Length > 0)
        {
            alphabet |= PasswordAlphabet.Symbols;
        }

        var candidate = new PasswordRecipe
        {
            Length = length ?? Math.Clamp(PasswordGenerator.DefaultLength, shortest, longest),
            Alphabet = alphabet,
            SymbolSet = symbols.Length == 0 || string.Equals(symbols, SortedSymbols, StringComparison.Ordinal) ? null : symbols,
            Excluded = excluded.Length == 0 ? null : excluded.ToString(),
            MaximumRepeating = MaximumRepeating is { } repeats && repeats < PasswordGenerator.MaximumLength ? repeats : 0,
            MaximumSequential = MaximumSequential is { } run && run < PasswordGenerator.MaximumLength ? run : 0,
        };

        foreach (var rule in Required)
        {
            if (!PasswordGenerator.Classes.Any(single => candidate.Characters(single) is { Length: > 0 } characters
                && characters.All(c => rule.Contains(c, StringComparison.Ordinal))))
            {
                error = $"the rules require one of '{rule}', which keypaste's generator can't promise without the rest of its kind";
                return false;
            }
        }

        if (!candidate.TryValidate(out error))
        {
            return false;
        }

        recipe = candidate;
        return true;
    }

    /// <summary><see cref="PasswordGenerator.Symbols"/> in ordinal order, as the allowed punctuation is ordered.</summary>
    private static string SortedSymbols { get; } = string.Concat(PasswordGenerator.Symbols.Order());

    private static bool TryReadClasses(string text, ref int position, out string characters, out string error)
    {
        var found = new SortedSet<char>();
        characters = string.Empty;

        while (true)
        {
            while (position < text.Length && (text[position] == ',' || char.IsWhiteSpace(text[position])))
            {
                position++;
            }

            if (position >= text.Length || text[position] == ';')
            {
                break;
            }

            if (text[position] == '[')
            {
                if (!TryReadCustomClass(text, ref position, found))
                {
                    error = "a '[' listing characters is never closed with ']'";
                    return false;
                }

                continue;
            }

            var name = ReadIdentifier(text, ref position).ToLowerInvariant();

            if (name.Length == 0)
            {
                // A character no class name holds, which Apple's parser skips as it does here.
                position++;
                continue;
            }

            found.UnionWith(name switch
            {
                "upper" => PasswordGenerator.SourceOf(PasswordAlphabet.Uppercase),
                "lower" => PasswordGenerator.SourceOf(PasswordAlphabet.Lowercase),
                "digit" => PasswordGenerator.SourceOf(PasswordAlphabet.Digits),
                "special" => string.Concat(_asciiPrintable.Where(c => PasswordGenerator.ClassOf(c) is PasswordAlphabet.Symbols or PasswordAlphabet.None)),
                "ascii-printable" or "unicode" => _asciiPrintable,
                _ => string.Empty,
            });
        }

        characters = string.Concat(found);
        error = string.Empty;
        return true;
    }

    /// <summary>Reads <c>[…]</c> as Apple's parser does: a <c>-</c> only first, a closing <c>]</c> taken as a character when another follows it.</summary>
    private static bool TryReadCustomClass(string text, ref int position, SortedSet<char> found)
    {
        var start = ++position;

        while (position < text.Length)
        {
            var c = text[position++];

            if (c == ']')
            {
                if (position < text.Length && text[position] == ']')
                {
                    found.Add(']');
                    position++;
                }

                return true;
            }

            if (c >= ' ' && c < (char)0x7F && (c != '-' || position - 1 == start))
            {
                found.Add(c);
            }
        }

        return false;
    }

    /// <summary>
    /// Reads a rule's number as Apple's parser does: null, to drop the rule, for no value, zero or a number past 2^53, and one
    /// past an int read as the largest int, which no length reaches. False for a value that is not a number.
    /// </summary>
    private static bool TryReadNumber(string text, ref int position, out int? number)
    {
        const long LargestApple = (1L << 53) - 1;

        number = null;
        SkipSpace(text, ref position);
        var start = position;
        long value = 0;

        while (position < text.Length && char.IsAsciiDigit(text[position]))
        {
            value = value > LargestApple ? value : (value * 10) + (text[position] - '0');
            position++;
        }

        var digits = position - start;
        SkipSpace(text, ref position);

        if (position < text.Length && text[position] != ';')
        {
            return false;
        }

        number = digits == 0 || value == 0 || value > LargestApple ? null : (int)Math.Min(value, int.MaxValue);
        return true;
    }

    private static string ReadIdentifier(string text, ref int position)
    {
        var start = position;

        while (position < text.Length && (char.IsAsciiLetter(text[position]) || text[position] == '-'))
        {
            position++;
        }

        return text[start..position];
    }

    private static void SkipRule(string text, ref int position)
    {
        while (position < text.Length && text[position] != ';')
        {
            if (text[position] == '[')
            {
                _ = TryReadCustomClass(text, ref position, []);
                continue;
            }

            position++;
        }
    }

    private static void SkipSpace(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
        {
            position++;
        }
    }
}
