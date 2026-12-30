using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A key's or an environment's name whole in a column, on as many lines as it needs, since two long ones can differ only at their end.</summary>
internal static class WrappedName
{
    /// <summary>Breaks a name after its <c>_</c> or <c>-</c>, or inside a part longer than a line.</summary>
    /// <param name="name">The name.</param>
    /// <param name="most">How many characters a line takes.</param>
    /// <returns>The lines.</returns>
    internal static IReadOnlyList<string> Lines(string name, int most)
    {
        if (name.Length <= most)
        {
            return [name];
        }

        List<string> lines = [];
        var rest = name.AsSpan();

        while (rest.Length > most)
        {
            var at = rest[..most].LastIndexOfAny('_', '-') + 1;
            at = at > 0 ? at : most;
            lines.Add(rest[..at].ToString());
            rest = rest[at..];
        }

        lines.Add(rest.ToString());
        return lines;
    }

    /// <summary>How high a row of a name on so many lines is, one line's being <paramref name="least"/>.</summary>
    internal static double Height(int lines, double least) =>
        lines <= 1 ? least : Math.Max(least, (lines * Token.Of<double>("KpTableNameLineHeight")) + Token.Of<double>("KpTableNameLinesRoom"));
}
