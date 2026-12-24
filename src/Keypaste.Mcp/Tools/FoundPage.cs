using System.Globalization;
using Keypaste.Core;

namespace Keypaste.Mcp.Tools;

/// <summary>An item a search found as this bridge shows it, and why it matched, which is null where this version cannot tell.</summary>
internal sealed record FoundItem(FoundAccess Access, AccessMatch? Match);

/// <summary>What one vault's owner sent for a search.</summary>
/// <param name="Route">The vault.</param>
/// <param name="Rows">One for each item it sent, in its order, null where this bridge does not show the item.</param>
/// <param name="Projects">The projects it named, unfiltered.</param>
/// <param name="Skipped">How many of its matches earlier pages passed.</param>
/// <param name="Matched">How many matched in it, those included.</param>
/// <param name="Complete">Whether it says no other item matched.</param>
internal sealed record VaultFinds(VaultRoute Route, IReadOnlyList<FoundItem?> Rows, IReadOnlyList<AccessProject> Projects, int Skipped, int Matched, bool Complete);

/// <summary>The items an agent is shown at once, the best of every vault's, and where the next page starts.</summary>
/// <remarks>
/// Each vault's items keep the order its owner gave them, so a page always ends at one place in each, which is all the next one needs:
/// the bridge keeps nothing between calls.
/// </remarks>
internal sealed class FoundPage
{
    private const char _separator = '.';

    private readonly int[] _places;

    /// <summary>Takes the best <see cref="AccessIndex.MaximumShown"/> items, a vault listed earlier first between equals.</summary>
    /// <param name="vaults">What each vault that answered sent, in the bridge's order.</param>
    internal FoundPage(IReadOnlyList<VaultFinds> vaults)
    {
        _places = new int[vaults.Count];
        List<(VaultFinds Vault, FoundItem Item)> shown = [];

        while (shown.Count < AccessIndex.MaximumShown && Best(vaults) is { } best)
        {
            shown.Add((vaults[best], vaults[best].Rows[_places[best]]!));
            _places[best]++;
        }

        // Past what this bridge does not show, and past an item too large to be sent, or the next page would start at it again.
        for (var vault = 0; vault < vaults.Count; vault++)
        {
            if (Next(vaults[vault], _places[vault]) == vaults[vault].Rows.Count)
            {
                _places[vault] = Math.Max(vaults[vault].Rows.Count, vaults[vault].Skipped < vaults[vault].Matched ? 1 : 0);
            }

            _places[vault] += vaults[vault].Skipped;
        }

        Shown = shown;
        Remaining = vaults.Select((vault, at) => Math.Max(0, vault.Matched - _places[at])).Sum();
        IsCut = Remaining == 0 && vaults.Any(vault => !vault.Complete);
    }

    /// <summary>The items shown, best first, each with its vault.</summary>
    internal IReadOnlyList<(VaultFinds Vault, FoundItem Item)> Shown { get; }

    /// <summary>How many more matched.</summary>
    internal int Remaining { get; }

    /// <summary>Whether an owner left matches out that it neither counted nor can be asked for.</summary>
    internal bool IsCut { get; }

    /// <summary>Where the page after this one starts in the vault at <paramref name="vault"/>.</summary>
    internal int PlaceIn(int vault) => _places[vault];

    /// <summary>The places a search's <c>after</c> argument names, one for each vault it reaches.</summary>
    /// <param name="after">The argument, or null for the first page.</param>
    /// <param name="vaults">How many vaults the search reaches.</param>
    /// <returns>The places, or null when it is not what <see cref="Write"/> makes for that many vaults.</returns>
    internal static IReadOnlyList<int>? Read(string? after, int vaults)
    {
        if (after is null)
        {
            return new int[vaults];
        }

        var parts = after.Split(_separator);
        var places = new int[parts.Length];

        for (var part = 0; part < parts.Length; part++)
        {
            if (!int.TryParse(parts[part], NumberStyles.None, CultureInfo.InvariantCulture, out places[part]) || places[part] > AccessIndex.MaximumNames)
            {
                return null;
            }
        }

        return places.Length == vaults ? places : null;
    }

    /// <summary>The places as the <c>after</c> argument carries them.</summary>
    internal static string Write(IEnumerable<int> places) =>
        string.Join(_separator, places.Select(place => place.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The vault whose next shown item is the best, or null when none has one left.</summary>
    private int? Best(IReadOnlyList<VaultFinds> vaults)
    {
        int? best = null;

        for (var vault = 0; vault < vaults.Count; vault++)
        {
            _places[vault] = Next(vaults[vault], _places[vault]);

            if (_places[vault] < vaults[vault].Rows.Count
                && (best is not { } held || RankAt(vaults[vault], _places[vault]).CompareTo(RankAt(vaults[held], _places[held])) > 0))
            {
                best = vault;
            }
        }

        return best;
    }

    private static int Next(VaultFinds vault, int from)
    {
        while (from < vault.Rows.Count && vault.Rows[from] is null)
        {
            from++;
        }

        return from;
    }

    private static (AccessMatchReason Reason, int Site, int Score) RankAt(VaultFinds vault, int at) => vault.Rows[at]!.Match?.Rank ?? default;
}
