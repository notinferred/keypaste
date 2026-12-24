using System.Globalization;

namespace Keypaste.Core.Browser;

/// <summary>Whether two usernames are one to a reader, for deciding whether a login may be saved with nobody asked and which draft is a login's.</summary>
/// <remarks>Wider than a site's own rules, since taking two for one only means the person is asked. Unicode forms are told alike only where the process has ICU, as the app does.</remarks>
internal static class LoginUsername
{
    /// <summary>Whether a username holds nothing that shows.</summary>
    internal static bool IsBlank(string username) => Plain(username) is { Length: 0 };

    /// <summary>Whether two usernames read the same: in any case, in one Unicode form, with characters that don't show left out. Null when one can't be read as text.</summary>
    internal static bool? AreSame(string one, string other) =>
        string.Equals(one, other, StringComparison.Ordinal) ? true
        : Plain(one) is { } plain && Plain(other) is { } against ? string.Equals(plain, against, StringComparison.OrdinalIgnoreCase)
        : null;

    /// <summary>Whether a username can be read as text, holding no code point Unicode keeps from text.</summary>
    internal static bool IsText(string username) => Plain(username) is not null;

    private static string? Plain(string username)
    {
        var runes = username.EnumerateRunes().ToList();

        if (runes.Exists(rune => (rune.Value & 0xFFFE) == 0xFFFE || rune.Value is >= 0xFDD0 and <= 0xFDEF))
        {
            return null;
        }

        try
        {
            return string.Concat(runes.Where(rune => Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Format or UnicodeCategory.Control)))
                .Normalize(NormalizationForm.FormKC)
                .Trim();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
