namespace Keypaste.Core;

/// <summary>Names close enough to a mistyped one to be the one that was meant.</summary>
public static class NearNames
{
    /// <summary>How many a mistyped name is answered with.</summary>
    public const int Maximum = 3;

    // One slip in a short name makes another name; in a longer one, two still leave it recognisable.
    private const int _shortName = 5;

    /// <summary>The names equal to <paramref name="name"/> but for case, or within a slip or two of it, closest first.</summary>
    public static IReadOnlyList<string> Of(string name, IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(names);

        var slips = name.Length <= _shortName ? 1 : 2;

        return
        [
            .. names
                .Distinct(StringComparer.Ordinal)
                .Select(each => (Name: each, Slips: Slips(InvariantUpper.Of(name), InvariantUpper.Of(each))))
                .Where(each => each.Slips <= slips)
                .OrderBy(each => each.Slips)
                .ThenBy(each => each.Name, StringComparer.Ordinal)
                .Take(Maximum)
                .Select(each => each.Name),
        ];
    }

    /// <summary>The fewest letters added, dropped, changed or swapped with their neighbour that turn one text into the other.</summary>
    private static int Slips(string from, string to)
    {
        var steps = new int[from.Length + 1, to.Length + 1];

        for (var row = 0; row <= from.Length; row++)
        {
            for (var column = 0; column <= to.Length; column++)
            {
                if (row == 0 || column == 0)
                {
                    steps[row, column] = row + column;
                    continue;
                }

                var changed = steps[row - 1, column - 1] + (from[row - 1] == to[column - 1] ? 0 : 1);
                var least = Math.Min(changed, Math.Min(steps[row - 1, column], steps[row, column - 1]) + 1);

                steps[row, column] = row > 1 && column > 1 && from[row - 1] == to[column - 2] && from[row - 2] == to[column - 1]
                    ? Math.Min(least, steps[row - 2, column - 2] + 1)
                    : least;
            }
        }

        return steps[from.Length, to.Length];
    }
}
