using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>Where a project's table puts its columns: the names at least as wide as the longest, the environments sharing the rest, each wide enough to read.</summary>
/// <param name="Name">The width of the names.</param>
/// <param name="Each">The width of an environment.</param>
/// <param name="Total">The width of the whole table.</param>
internal sealed record TableColumns(double Name, double Each, double Total)
{
    // A table of short names keeps a column that still reads as one.
    private const int _shortestName = 12;

    /// <summary>The columns of a table with nothing in it.</summary>
    internal static TableColumns None { get; } = new(0, 0, 0);

    /// <summary>The columns that fit <paramref name="room"/>, wider than it once the environments no longer fit.</summary>
    /// <param name="room">The width there is.</param>
    /// <param name="longestName">How many characters the longest name has.</param>
    /// <param name="environments">How many environments show.</param>
    /// <returns>The columns.</returns>
    internal static TableColumns In(double room, int longestName, int environments)
    {
        var least = Token.Of<double>("KpTableColumnLeast");
        var needed = Math.Ceiling((Math.Max(_shortestName, longestName) * Token.Of<double>("KpTableNameCharacter")) + Token.Of<double>("KpTableNameRoom"));

        // The names get air beside them while every environment still fits.
        var name = Math.Max(needed, Math.Min(Token.Of<double>("KpTableNameWidth"), room - (least * environments)));
        var each = Math.Max(least, (room - name) / Math.Max(1, environments));
        return new(name, each, Math.Max(room, name + Math.Round(each * environments)));
    }

    /// <summary>Where an environment's column starts and how wide it is; the last one takes what dividing the room left over.</summary>
    internal (double Left, double Width) Of(int index, int environments)
    {
        var left = Name + Math.Round(Each * index);
        return (left, index == environments - 1 ? Total - left : Name + Math.Round(Each * (index + 1)) - left);
    }
}
