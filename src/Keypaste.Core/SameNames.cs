namespace Keypaste.Core;

/// <summary>Finds what tells items of one name apart, as a person sees them: a username only one of them has, else a web address only one has.</summary>
public static class SameNames
{
    /// <summary>Reads what tells each of several items of one name from the others.</summary>
    /// <param name="alike">Each item's username and web address.</param>
    /// <returns>Each item's own username or web address, in the same order, as given; empty where each is blank or looks like another item's.</returns>
    public static IReadOnlyList<string> Tells(IReadOnlyList<(string Username, string Url)> alike)
    {
        ArgumentNullException.ThrowIfNull(alike);

        var seen = alike.SelectMany(item => new[] { AsSeen(item.Username), AsSeen(item.Url) }.Distinct(StringComparer.Ordinal))
            .CountBy(value => value, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);

        return [.. alike.Select(item => OnlyOne(item.Username) ? item.Username : OnlyOne(item.Url) ? item.Url : string.Empty)];

        bool OnlyOne(string value) => AsSeen(value) is { Length: > 0 } drawn && seen[drawn] == 1;
    }

    /// <summary>A text as an eye reads it, so two that differ only in spaces, invisible characters or how an accent is stored are one.</summary>
    /// <param name="text">The text as the vault holds it or as it is drawn.</param>
    /// <returns>What to compare, never what to draw.</returns>
    public static string AsSeen(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var seen = new StringBuilder(text.Length);

        foreach (var rune in DisplayTextSanitizer.Sanitize(text).Text.EnumerateRunes().Where(rune => !IsBlank(rune)))
        {
            seen.Append(rune);
        }

        return string.Join(' ', seen.ToString().Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // Letters, marks and symbols that draw nothing, which the sanitizer keeps because their categories hold visible ones too.
    private static bool IsBlank(Rune rune) => rune.Value is
        0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x2800 or 0x3164
        or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0 or (>= 0xE0100 and <= 0xE01EF);
}
