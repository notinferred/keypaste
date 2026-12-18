using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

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
