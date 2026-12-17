namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What the person chose for how Items' list is arranged, held by the shell so it outlives each rebuild of the screen until the app closes.</summary>
internal sealed class ListArrangement
{
    internal ListGrouping Grouping { get; set; }

    /// <summary>The sections folded away, by key.</summary>
    internal HashSet<string> Collapsed { get; } = new(StringComparer.Ordinal);

    /// <summary>The same-site rows unfolded, by key.</summary>
    internal HashSet<string> Expanded { get; } = new(StringComparer.Ordinal);
}
