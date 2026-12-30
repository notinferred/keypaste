using Avalonia;
using Keypaste.Core;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Where the lines of an open key are, known before they are drawn, as the rows under them start after them.</summary>
/// <param name="Names">Each environment's name on its lines.</param>
/// <param name="Heights">How high each line is.</param>
/// <param name="Name">The width of the names.</param>
/// <param name="Pad">The room around the lines.</param>
internal sealed record TableLinePlaces(IReadOnlyList<IReadOnlyList<string>> Names, IReadOnlyList<double> Heights, double Name, Thickness Pad)
{
    internal static TableLinePlaces Of(IReadOnlyList<string> environments, bool isNarrow)
    {
        var (character, room) = (Token.Of<double>("KpTableNameCharacter"), Token.Of<double>("KpTableLineNameRoom"));
        var most = (int)((Token.Of<double>(isNarrow ? "KpTableLineNameNarrowMost" : "KpTableLineNameMost") - room) / character);
        List<IReadOnlyList<string>> names = [.. environments.Select(environment => WrappedName.Lines(EntryNameSanitizer.Sanitize(environment).Text, most))];
        var longest = names.SelectMany(name => name).Select(line => line.Length).DefaultIfEmpty().Max();
        return new(
            names,
            [.. names.Select(name => WrappedName.Height(name.Count, Token.Of<double>("KpTableRowHeight")))],
            Math.Max(Token.Of<double>("KpTableLineNameLeast"), Math.Ceiling((longest * character) + room)),
            Token.Of<Thickness>(isNarrow ? "KpTableLinesNarrowPad" : "KpTableLinesPad"));
    }

    /// <summary>How high the open key is under its row.</summary>
    internal double Height
    {
        get
        {
            var edge = Token.Of<Thickness>("KpHairline");
            return Pad.Top + Pad.Bottom + edge.Top + edge.Bottom + Heights.Sum();
        }
    }
}
