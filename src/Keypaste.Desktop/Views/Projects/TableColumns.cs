using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Where a project's table puts its columns: the names, whole on as many lines as they need, then a mark for each environment or the values of the one in view.</summary>
/// <param name="Name">The width of the names.</param>
/// <param name="Each">The width of an environment.</param>
/// <param name="Total">The width of the whole table.</param>
/// <param name="Characters">How many characters of a name fit on a line.</param>
internal sealed record TableColumns(double Name, double Each, double Total, int Characters)
{
    // A table of short names keeps a column that still reads as one.
    private const int _shortestName = 12;

    // The longest line of a name: with every environment beside it, with more of them than fit easily, and the same in a narrow window.
    private const int _longest = 34;
    private const int _longestOfMany = 26;
    private const int _longestNarrow = 23;
    private const int _longestNarrowOfMany = 18;
    private const int _many = 4;

    /// <summary>The columns of a table with nothing in it.</summary>
    internal static TableColumns None { get; } = new(0, 0, 0, int.MaxValue);

    /// <summary>The columns that fit <paramref name="room"/>, wider than it once the environments no longer fit.</summary>
    /// <param name="room">The width there is.</param>
    /// <param name="longestName">How many characters the longest name has.</param>
    /// <param name="environments">How many environments have a mark, or 0 for the values of one.</param>
    /// <param name="isNarrow">Whether the window is narrow.</param>
    /// <returns>The columns.</returns>
    internal static TableColumns In(double room, int longestName, int environments, bool isNarrow)
    {
        var (character, beside) = (Token.Of<double>("KpTableNameCharacter"), Token.Of<double>("KpTableNameRoom"));
        var isMany = environments > _many;
        var most = isNarrow ? isMany ? _longestNarrowOfMany : _longestNarrow : isMany ? _longestOfMany : _longest;
        var characters = Math.Clamp(longestName, _shortestName, most);
        var needed = Math.Ceiling((characters * character) + beside);

        if (environments == 0)
        {
            return new(needed, Math.Max(0, room - needed), Math.Max(room, needed), characters);
        }

        var each = Math.Clamp(Math.Floor((room - needed) / environments), Token.Of<double>("KpTableMarkLeast"), Token.Of<double>("KpTableMarkMost"));
        var name = Math.Max(needed, room - (each * environments));
        return new(name, each, name + (each * environments), Math.Max(characters, (int)((name - beside) / character)));
    }

    /// <summary>Where an environment's column starts.</summary>
    internal double Left(int index) => Name + (Each * index);
}
