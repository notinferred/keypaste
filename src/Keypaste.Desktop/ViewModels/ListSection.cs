using System.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>What Items' list is split into sections by, from its header's menu, as Outlook arranges mail.</summary>
internal enum ListGrouping
{
    /// <summary>Today, This week and Older, by when each item last changed.</summary>
    Date = 0,

    /// <summary>The item's KeePass group, one section per path.</summary>
    Folder = 1,

    /// <summary>Logins, API keys, cards and the rest.</summary>
    Kind = 2,

    /// <summary>The registrable domain of the item's website.</summary>
    Website = 3,

    /// <summary>One list with no sections.</summary>
    None = 4,
}

/// <summary>A heading in Items' list over one section's rows, which folds them away and cannot be chosen.</summary>
/// <param name="Key">What the section is, kept across rebuilds of the list so it stays folded: its grouping and its title.</param>
/// <param name="Title">What it says, such as Today or Work / AWS.</param>
/// <param name="Count">How many items it holds.</param>
/// <param name="IsCollapsed">Whether its rows are folded away.</param>
internal sealed record ListSection(string Key, string Title, int Count, bool IsCollapsed)
{
    internal string Chevron => IsCollapsed ? "chevron-right" : "chevron-down";

    internal string CountText => Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>What a screen reader says of its row: the title, how many items and whether it is folded.</summary>
    internal string Spoken => UseText.Fold(IsCollapsed, Title, UseText.Items(CountText));

    /// <summary>Its fold's name and tooltip: what pressing it does.</summary>
    internal string FoldLabel => UseText.ShowOrHide(IsCollapsed, Title);

    public override string ToString() => Spoken;
}

/// <summary>The accounts on one website, folded into one row of Items' list that unfolds to show each; never chosen itself.</summary>
/// <param name="Key">The section and site it belongs to, kept across rebuilds of the list so it stays unfolded.</param>
/// <param name="Site">The registrable domain the accounts share, as the list shows it.</param>
/// <param name="Rows">The accounts, in the list's order.</param>
/// <param name="IsExpanded">Whether each account shows under it.</param>
internal sealed record SiteRow(string Key, string Site, IReadOnlyList<EntryRow> Rows, bool IsExpanded)
{
    internal string Chevron => IsExpanded ? "chevron-down" : "chevron-right";

    internal string CountText => UseText.Accounts(Rows.Count);

    /// <summary>The accounts' usernames, or their titles where they have none: names, never a value.</summary>
    internal string Accounts => string.Join(", ", Rows.Select(row => row.DisplayUsername.Length > 0 ? row.DisplayUsername : row.DisplayTitle));

    /// <summary>The tile of its first account, which holds the site's mark.</summary>
    internal EntryRow First => Rows[0];

    internal bool NeedsAttention => Rows.Any(row => row.NeedsAttention);

    internal string FoldLabel => UseText.ShowOrHide(!IsExpanded, CountText);

    /// <summary>What a screen reader says of its row: the site, how many accounts and whether it is folded.</summary>
    internal string Spoken => UseText.Fold(!IsExpanded, Site, CountText);

    public override string ToString() => Spoken;

    public bool Equals(SiteRow? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal) && IsExpanded == other.IsExpanded && Rows.SequenceEqual(other.Rows);

    public override int GetHashCode() => HashCode.Combine(Key, IsExpanded, Rows.Count);
}

/// <summary>What the person chose for how Items' list is arranged, held by the shell so it outlives each rebuild of the screen until the app closes.</summary>
internal sealed class ListArrangement
{
    internal ListGrouping Grouping { get; set; }

    /// <summary>The sections folded away, by key.</summary>
    internal HashSet<string> Collapsed { get; } = new(StringComparer.Ordinal);

    /// <summary>The same-site rows unfolded, by key.</summary>
    internal HashSet<string> Expanded { get; } = new(StringComparer.Ordinal);
}

/// <summary>The three ranges Items' list is split into while it is grouped by date, as Outlook splits mail.</summary>
internal static class RowSections
{
    internal const int Today = 0;

    internal const int ThisWeek = 1;

    internal const int Older = 7;

    internal static string Title(int daysBack) => daysBack switch
    {
        Today => Strings.Today,
        < Older => Strings.ThisWeek,
        _ => Strings.Older,
    };

    /// <summary>The range an item changed in, against the person's own day, as the fewest days back it starts; one whose time was not read is Older.</summary>
    internal static int Of(DateTimeOffset? modified, DateTimeOffset now)
    {
        if (modified is not { } at)
        {
            return Older;
        }

        var days = (now.Date - at.ToLocalTime().Date).Days;

        return days <= 0 ? Today : days < 7 ? ThisWeek : Older;
    }
}
