using System.Globalization;

namespace Keypaste.Core;

/// <summary>What a page's password field takes, as <see cref="PagePasswordRules"/> read it: where the generator starts, and why a choice can't go there.</summary>
public sealed class PagePasswordLimits
{
    private static readonly (PasswordAlphabet Kind, string Name)[] _kinds =
    [
        (PasswordAlphabet.Uppercase, "upper-case letters"),
        (PasswordAlphabet.Lowercase, "lower-case letters"),
        (PasswordAlphabet.Digits, "digits"),
        (PasswordAlphabet.Symbols, "symbols"),
    ];

    private readonly PasswordRecipe _site;
    private readonly PasswordRules? _rules;

    internal PagePasswordLimits(PasswordRecipe site, PasswordRules? rules) => (_site, _rules) = (site, rules);

    /// <summary>The settings a password for the page starts with, or null where nothing is stated, which leaves them to the person's own.</summary>
    public SecretRecipe? Start => _rules is null ? null : SecretRecipe.For(_site);

    /// <summary>Why the page would refuse what these settings make, or null when it takes it.</summary>
    /// <param name="asked">The person's settings.</param>
    /// <returns>A clause a sentence completes, such as <c>this site takes at most 16 characters</c>.</returns>
    public string? WhyNot(SecretRecipe asked)
    {
        if (_rules is not { } rules)
        {
            return null;
        }

        return asked.Kind == SecretRecipeKind.Words ? WhyNot(asked.Words, rules) : WhyNot(asked.Characters, rules);
    }

    private string? WhyNot(PasswordRecipe asked, PasswordRules rules)
    {
        if (asked.Length > rules.MaximumLength)
        {
            return string.Create(CultureInfo.InvariantCulture, $"this site takes at most {rules.MaximumLength} characters");
        }

        if (asked.Length < rules.MinimumLength)
        {
            return string.Create(CultureInfo.InvariantCulture, $"this site takes at least {rules.MinimumLength} characters");
        }

        if (_kinds.FirstOrDefault(kind => (asked.Alphabet & ~_site.Alphabet & kind.Kind) != 0) is { Name: { } refused })
        {
            return $"this site takes no {refused}";
        }

        if (_kinds.Where(kind => (asked.Alphabet & kind.Kind) != 0).SelectMany(kind => asked.Characters(kind.Kind)).Except(rules.Allowed).FirstOrDefault() is not '\0' and var character)
        {
            return $"this site doesn't take {character}";
        }

        // A rule is met by a kind whose every character it holds, as the site's own recipe was made to.
        foreach (var rule in rules.Required)
        {
            var meets = _kinds.Where(kind => Meets(_site, kind.Kind, rule)).ToList();

            if (meets.Count > 0 && !_kinds.Any(kind => (asked.Alphabet & kind.Kind) != 0 && Meets(asked, kind.Kind, rule)))
            {
                return $"this site needs {meets[0].Name}";
            }
        }

        return null;
    }

    private static bool Meets(PasswordRecipe recipe, PasswordAlphabet kind, string rule) =>
        recipe.Characters(kind) is { Length: > 0 } characters && characters.All(c => rule.Contains(c, StringComparison.Ordinal));

    // A passphrase is drawn whole, so the site must take the longest one its settings can make and every character any of them can hold.
    private static string? WhyNot(PassphraseRecipe words, PasswordRules rules)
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

        return longest > (rules.MaximumLength ?? int.MaxValue) || shortest < (rules.MinimumLength ?? 0) || rules.MaximumRepeating is not null || rules.MaximumSequential is not null
            || !holds.All(c => rules.Allowed.Contains(c, StringComparison.Ordinal)) || !rules.Required.All(Meets)
                ? "this site can't take this passphrase"
                : null;
    }
}
