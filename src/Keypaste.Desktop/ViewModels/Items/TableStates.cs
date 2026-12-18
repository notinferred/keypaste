using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Items', Trash's and the activity log's tables, as the shell holds them and <c>[[window]]</c> keeps them.</summary>
internal sealed class TableStates
{
    internal const string Title = "title";
    internal const string Recent = "recent";
    internal const string Kind = "kind";
    internal const string Modified = "modified";
    internal const string DeletedFrom = "deleted-from";
    internal const string Deleted = "deleted";

    /// <summary>Items' sorts, as the list's Recent menu offers them (DESIGN, List header: Recent, Name, Kind, Changed).</summary>
    internal static readonly IReadOnlyList<TableColumn> ItemColumns =
    [
        new(Recent, () => Strings.Recent, IsTime: true),
        new(Title, () => Strings.Name),
        new(Kind, () => Strings.Kind),
        new(Modified, () => Strings.Changed, IsTime: true),
    ];

    internal static readonly IReadOnlyList<TableColumn> TrashColumns =
    [
        new(Title, () => Strings.Title),
        new(DeletedFrom, () => Strings.DeletedFrom),
        new(Deleted, () => Strings.Deleted, IsTime: true),
    ];

    internal TableState Items { get; } = NewItems();

    internal TableState Trash { get; } = NewTrash();

    /// <summary>The item pane's label column, which no table holds but lasts as long as they do.</summary>
    internal LabelColumn ItemLabels { get; } = new();

    internal string? SortsText => Joined(',', All.Select(table => table.SortText));

    private IEnumerable<TableState> All => [Items, Trash];

    /// <summary>Items run most recent first, in one list, until another order is chosen.</summary>
    internal static TableState NewItems() => new("items", ItemColumns, new TableOrder(Recent, Descending: true));

    internal static TableState NewTrash() => new("trash", TrashColumns, new TableOrder(Deleted, Descending: true));

    /// <summary>Reads what <c>app.toml</c> kept; what does not read leaves its table as it is.</summary>
    internal static TableStates Read(string? sorts)
    {
        var states = new TableStates();

        foreach (var table in states.All)
        {
            table.Restore(Part(sorts, ',', table.Id));
        }

        return states;
    }

    private static string? Joined(char separator, IEnumerable<string?> parts) =>
        string.Join(separator, parts.OfType<string>()) is { Length: > 0 } joined ? joined : null;

    private static string? Part(string? text, char separator, string id)
    {
        var prefix = id + ":";

        return text?.Split(separator).FirstOrDefault(part => part.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
    }
}
