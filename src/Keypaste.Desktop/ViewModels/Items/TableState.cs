namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>How one table is sorted and sized. Presentation only: nothing here reaches a vault or the audit log.</summary>
/// <remarks>
/// The table's own order holds until a head is pressed. A column the window has dropped gives its order back to the
/// table's own while it is gone, so no row is in an order the screen cannot show.
/// </remarks>
/// <param name="id">How the table is named in <c>app.toml</c>.</param>
/// <param name="columns">Its columns.</param>
/// <param name="ownOrder">Its order until one is chosen, or null for the order the rows arrive in.</param>
internal sealed class TableState(string id, IReadOnlyList<TableColumn> columns, TableOrder? ownOrder)
{
    private readonly HashSet<string> _dropped = new(StringComparer.Ordinal);
    private TableOrder? _chosen;

    /// <summary>Raised when <see cref="Order"/> changes.</summary>
    internal event Action? OrderChanged;

    internal string Id => id;

    internal IReadOnlyList<TableColumn> Columns => columns;

    /// <summary>The header's sorts: each column, and which way the one in force runs.</summary>
    internal IReadOnlyList<SortChoice> SortChoices =>
    [
        .. columns.Select(column => new SortChoice(
            column.Key,
            column.Name,
            HeadName(column.Key),
            Order is { AsRowsArrive: false } order && order.Column == column.Key ? (order.Descending ? "arrow-down" : "arrow-up") : null)),
    ];

    /// <summary>The order in force, or null for the order the rows arrive in.</summary>
    internal TableOrder? Order => _chosen is { } chosen && !_dropped.Contains(chosen.Column) ? chosen : ownOrder;

    /// <summary>Whether nothing has been chosen, so the table has nothing to keep or reset.</summary>
    internal bool IsOwnWay => _chosen is null;

    internal string? SortText => _chosen is { } chosen
        ? $"{id}:{chosen.Column}:{(chosen.Descending ? "desc" : "asc")}"
        : null;

    /// <summary>A sort menu's column: it, running its own way (newest first for a time), or as it runs already when it is in force.</summary>
    internal void Choose(string column)
    {
        if (Order is { } order && order.Column == column)
        {
            return;
        }

        var chosen = new TableOrder(column, Column(column).IsTime);
        _chosen = chosen == ownOrder ? null : chosen;
        OrderChanged?.Invoke();
    }

    /// <summary>A sort menu's Ascending or Descending: the column in force, run that way.</summary>
    internal void Run(bool descending)
    {
        if (Order is not { } order || order.Descending == descending)
        {
            return;
        }

        var chosen = new TableOrder(order.Column, descending);
        _chosen = chosen == ownOrder ? null : chosen;
        OrderChanged?.Invoke();
    }

    /// <summary>A head's press: its column, and again to reverse.</summary>
    internal void Press(string column)
    {
        var chosen = Order is { } order && order.Column == column
            ? new TableOrder(column, !order.Descending)
            : new TableOrder(column, Column(column).IsTime);

        _chosen = chosen == ownOrder ? null : chosen;
        OrderChanged?.Invoke();
    }

    /// <summary>What a column is called, or null when <paramref name="key"/> is not one of this table's.</summary>
    internal string? NameOf(string key) => columns.FirstOrDefault(column => column.Key == key)?.Name;

    /// <summary>What a head says of itself: its column and the direction, in words.</summary>
    internal string HeadName(string column)
    {
        var named = Column(column);

        return Order is { } order && order.Column == column
            ? $"{named.Name}, sorted {Direction(named, order.Descending)}"
            : $"{named.Name}, not sorted";
    }

    /// <summary>Says whether the window shows a column, which decides whether a sort by it holds.</summary>
    internal void Show(string column, bool shows)
    {
        var before = Order;

        if (shows)
        {
            _dropped.Remove(column);
        }
        else
        {
            _dropped.Add(column);
        }

        if (before != Order)
        {
            OrderChanged?.Invoke();
        }
    }

    /// <summary>Back to the table's own order.</summary>
    internal void Reset()
    {
        _chosen = null;
        OrderChanged?.Invoke();
    }

    /// <summary>Takes what <c>app.toml</c> kept, leaving the table's own order for anything that does not fit its columns.</summary>
    internal void Restore(string? sort)
    {
        if (sort?.Split(':') is [var column, var direction and ("asc" or "desc")] && columns.Any(known => known.Key == column))
        {
            var chosen = new TableOrder(column, direction == "desc");
            _chosen = chosen == ownOrder ? null : chosen;
        }
    }

    private static string Direction(TableColumn column, bool descending) => column.IsTime
        ? descending ? "newest first" : "oldest first"
        : descending ? "descending" : "ascending";

    private TableColumn Column(string key) => columns[IndexOf(key)];

    private int IndexOf(string key)
    {
        for (var index = 0; index < columns.Count; index++)
        {
            if (columns[index].Key == key)
            {
                return index;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(key), key, "Not a column of this table.");
    }
}
