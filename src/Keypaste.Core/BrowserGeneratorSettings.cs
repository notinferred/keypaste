using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Keypaste.Core;

/// <summary>What a person chose in the browser's password popup, as the extension sends it: words of a fixed list, so nothing a page wrote fits in it.</summary>
/// <remarks>
/// <c>password length=20 upper lower digits symbols no-lookalikes</c>, or <c>passphrase words=6 separator=. capitals number</c>.
/// Each word is there once at most, after the kind; a password names its length and a passphrase its words.
/// </remarks>
public sealed record BrowserGeneratorSettings
{
    /// <summary>The longest settings are read; every choice at once takes fewer.</summary>
    public const int LongestText = 96;

    private BrowserGeneratorSettings()
    {
    }

    /// <summary>The passphrase asked for, or null for a password.</summary>
    public PassphraseRecipe? Words { get; private init; }

    /// <summary>The password asked for, before the site's rules; its length and kinds alone count.</summary>
    public PasswordRecipe Characters { get; private init; }

    /// <summary>Reads what the extension sent.</summary>
    /// <param name="text">The settings.</param>
    /// <param name="settings">What was chosen.</param>
    /// <returns>Whether every word was one of the list, once.</returns>
    public static bool TryParse(string text, [NotNullWhen(true)] out BrowserGeneratorSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(text);

        settings = null;

        if (text.Length > LongestText)
        {
            return false;
        }

        var parts = text.Split(' ');

        if (parts.Distinct(StringComparer.Ordinal).Count() != parts.Length)
        {
            return false;
        }

        settings = parts[0] switch
        {
            "password" => Password(parts.AsSpan(1)),
            "passphrase" => Passphrase(parts.AsSpan(1)),
            _ => null,
        };

        return settings is not null;
    }

    private static BrowserGeneratorSettings? Password(ReadOnlySpan<string> parts)
    {
        int? length = null;
        var alphabet = PasswordAlphabet.None;
        var avoid = false;

        foreach (var part in parts)
        {
            switch (part)
            {
                case "upper":
                    alphabet |= PasswordAlphabet.Uppercase;
                    break;
                case "lower":
                    alphabet |= PasswordAlphabet.Lowercase;
                    break;
                case "digits":
                    alphabet |= PasswordAlphabet.Digits;
                    break;
                case "symbols":
                    alphabet |= PasswordAlphabet.Symbols;
                    break;
                case "no-lookalikes":
                    avoid = true;
                    break;
                default:
                    if (length is not null || !TryNumber(part, "length=", out length))
                    {
                        return null;
                    }

                    break;
            }
        }

        return length is { } chosen
            ? new BrowserGeneratorSettings { Characters = new PasswordRecipe { Length = chosen, Alphabet = alphabet, ExcludeLookalikes = avoid } }
            : null;
    }

    private static BrowserGeneratorSettings? Passphrase(ReadOnlySpan<string> parts)
    {
        int? words = null;
        var separator = PasswordGenerator.DefaultSeparator;
        var separated = false;
        var capitals = false;
        var number = false;

        foreach (var part in parts)
        {
            switch (part)
            {
                case "capitals":
                    capitals = true;
                    break;
                case "number":
                    number = true;
                    break;
                case "separator=." or "separator=_" or "separator=," when !separated:
                    separator = part[^1];
                    separated = true;
                    break;
                default:
                    if (words is not null || !TryNumber(part, "words=", out words))
                    {
                        return null;
                    }

                    break;
            }
        }

        return words is { } chosen
            ? new BrowserGeneratorSettings { Words = new PassphraseRecipe { WordCount = chosen, Separator = separator, Capitalize = capitals, AddNumber = number } }
            : null;
    }

    private static bool TryNumber(string part, string name, out int? number)
    {
        number = null;

        if (!part.StartsWith(name, StringComparison.Ordinal)
            || !int.TryParse(part.AsSpan(name.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var read)
            || read is < 1 or > PasswordGenerator.MaximumLength)
        {
            return false;
        }

        number = read;
        return true;
    }
}
