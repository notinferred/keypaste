using System.Buffers;
using System.Globalization;

namespace Keypaste.Core.Agents;

/// <summary>A run of words on a card or a page: keypaste's own, or a name, which is drawn apart from them.</summary>
/// <param name="Text">The words.</param>
/// <param name="IsName">Whether it is a name somebody else chose.</param>
public readonly record struct Word(string Text, bool IsName = false)
{
    /// <summary>The words as one text.</summary>
    /// <param name="words">The words.</param>
    /// <returns>The text.</returns>
    public static string Join(IEnumerable<Word> words) => string.Concat(words.Select(word => word.Text));
}

/// <summary>
/// Names from an agent or a vault as they may stand among keypaste's own words: one line, cut short, and in quotation marks when they
/// read as a sentence or as keypaste itself, so a name is never taken for something keypaste says (THREATS.md T-2, T-3).
/// </summary>
public static class ShownName
{
    /// <summary>The longest name on a card's line; more is on its Details.</summary>
    public const int MaximumLength = 32;

    private const int _mostWords = 4;
    private const int _shortest = 12;
    private const string _own = "keypaste";
    private const string _alike = "аеорсухкіјѕԁһɡӏαερικνοτυχγ";
    private const string _latin = "aeopcyxkijsdhglaepikvotuxy";
    private static readonly string[] _ownWords = ["all agents", "an agent", "all projects", "everything it can see"];

    private static readonly SearchValues<char> _marks = SearchValues.Create("?!:;,“”\"");

    /// <summary>The name as it is shown.</summary>
    /// <param name="name">The name.</param>
    /// <param name="maximumLength">The most characters of it to show.</param>
    /// <returns>The name.</returns>
    public static string Of(string name, int maximumLength = MaximumLength)
    {
        ArgumentNullException.ThrowIfNull(name);

        var line = DisplayTextSanitizer.SanitizeLine(name).Trim();

        if (line.Length == 0)
        {
            return "“ ”";
        }

        var cut = Cut(line, maximumLength);
        return ReadsAsWords(line) ? Quoted(cut) : cut;
    }

    /// <summary>Words that start with a name, with the name cut so that what follows it, such as the environment, stays in sight.</summary>
    /// <param name="words">The words.</param>
    /// <param name="room">The most characters of them all.</param>
    /// <returns>The words.</returns>
    public static IReadOnlyList<Word> Fitted(IReadOnlyList<Word> words, int room)
    {
        ArgumentNullException.ThrowIfNull(words);

        if (words is not [{ IsName: true } name, _, ..])
        {
            return words;
        }

        var most = Math.Max(_shortest, room - words.Skip(1).Sum(word => word.Text.Length));
        var cut = name.Text is ['“', .. var inner, '”'] ? $"“{Cut(inner, most - 2)}”" : Cut(name.Text, most);
        return [name with { Text = cut }, .. words.Skip(1)];
    }

    /// <summary>What an agent calls itself, which has no reason to hold keypaste's name, so any that does is in quotation marks.</summary>
    internal static string OfAgent(string name, int maximumLength)
    {
        var shown = Of(name, maximumLength);
        return shown[0] != '“' && Plain(name).Contains(_own, StringComparison.Ordinal) ? Quoted(shown) : shown;
    }

    private static string Quoted(string text) => $"“{text.Replace('“', '\'').Replace('”', '\'').Replace('"', '\'')}”";

    // Lower case, without marks and with the letters of other alphabets that look Latin as those they look like.
    private static string Plain(string text)
    {
        var letters = string.Concat(text.EnumerateRunes()).Normalize(NormalizationForm.FormKD).Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.Format)).Select(char.ToLowerInvariant);
        return string.Concat(letters.Select(letter => _alike.IndexOf(letter, StringComparison.Ordinal) is >= 0 and var at ? _latin[at] : letter));
    }

    /// <summary>Text cut to a length, never through a character, with an ellipsis where it was cut.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maximumLength">The most characters.</param>
    /// <returns>The text.</returns>
    public static string Cut(string text, int maximumLength)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length <= maximumLength)
        {
            return text;
        }

        var end = maximumLength - 1;
        return string.Concat(text.AsSpan(0, char.IsHighSurrogate(text[end - 1]) ? end - 1 : end), "…");
    }

    private static bool ReadsAsWords(string line) =>
        Plain(line).Split(' ').Contains(_own, StringComparer.Ordinal) || (!line.Contains(_own, StringComparison.OrdinalIgnoreCase) && Plain(line).Contains(_own, StringComparison.Ordinal))
        || _ownWords.Contains(Plain(line), StringComparer.Ordinal)
        || line.AsSpan().ContainsAny(_marks)
        || line[^1] == '.'
        || line.Count(character => character == ' ') >= _mostWords;
}
