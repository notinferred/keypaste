using System.Buffers;

namespace Keypaste.Model;

/// <summary>Which arguments stand in quotes where a command is shown as one line.</summary>
public static class CommandQuoting
{
    // What a shell ends, joins, expands or redirects at. A backslash is not one, as before a closing quote it reads as an escape.
    private static readonly SearchValues<char> _special = SearchValues.Create("\"'`$&|;<>()[]{}*?!^");

    /// <summary>Whether an argument could read as something else without quotes: as several, as none or as something a shell acts on.</summary>
    /// <param name="argument">The argument as the program gets it.</param>
    /// <returns>Whether it stands in quotes.</returns>
    public static bool Needs(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        return argument is [] or ['~' or '#', ..] || argument.AsSpan().ContainsAny(_special) || argument.Any(char.IsWhiteSpace);
    }
}
