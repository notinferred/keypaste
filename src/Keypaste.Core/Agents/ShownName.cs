using System.Buffers;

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
        return ReadsAsWords(line) ? $"“{cut.Replace('“', '\'').Replace('”', '\'').Replace('"', '\'')}”" : cut;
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
        line.Contains("keypaste ", StringComparison.OrdinalIgnoreCase) || line.Equals("keypaste", StringComparison.OrdinalIgnoreCase)
        || line.AsSpan().ContainsAny(_marks)
        || line[^1] == '.'
        || line.Count(character => character == ' ') >= _mostWords;
}
