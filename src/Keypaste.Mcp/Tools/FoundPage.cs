using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Keypaste.Core;

namespace Keypaste.Mcp.Tools;

/// <summary>An item a search found as this bridge shows it, and why it matched, which is null where this version cannot tell.</summary>
internal sealed record FoundItem(FoundAccess Access, AccessMatch? Match);

/// <summary>Where a search goes on in one vault.</summary>
/// <param name="Position">How many of its matches earlier pages passed.</param>
/// <param name="Handle">The last of those it showed, which finds the place again once the vault has changed; null for none.</param>
internal readonly record struct FoundPlace(int Position, string? Handle);

/// <summary>What one vault's owner sent for a search.</summary>
/// <param name="Route">The vault.</param>
/// <param name="Rows">One for each item it sent, in its order, null where this bridge does not show the item.</param>
/// <param name="Projects">The projects it named, unfiltered.</param>
/// <param name="From">The place it was asked to go on from.</param>
/// <param name="Passed">How many of its matches come before what it sent.</param>
/// <param name="Matched">How many matched in it in all.</param>
internal sealed record VaultFinds(VaultRoute Route, IReadOnlyList<FoundItem?> Rows, IReadOnlyList<AccessProject> Projects, FoundPlace From, int Passed, int Matched);

/// <summary>The items an agent is shown at once, the best of every vault's, and where the next page starts.</summary>
/// <remarks>
/// Each vault's items keep the order its owner gave them, so a page always ends at one place in each, which is all the next one needs:
/// the bridge keeps nothing between calls.
/// </remarks>
internal sealed class FoundPage
{
    /// <summary>The longest <c>after</c> argument, which holds a place for each vault the bridge serves.</summary>
    internal const int MaximumAfterLength = 4096;

    private const char _separator = '.';
    private const char _handleMark = '-';
    private const int _searchLength = 8;

    private readonly int[] _taken;
    private readonly IReadOnlyList<VaultFinds> _vaults;

    /// <summary>Takes the best <see cref="AccessIndex.MaximumShown"/> items, a vault listed earlier first between equals.</summary>
    /// <param name="vaults">What each vault that answered sent, in the bridge's order.</param>
    internal FoundPage(IReadOnlyList<VaultFinds> vaults)
    {
        _vaults = vaults;
        _taken = new int[vaults.Count];
        List<(VaultFinds Vault, FoundItem Item)> shown = [];

        while (shown.Count < AccessIndex.MaximumShown && Best() is { } best)
        {
            shown.Add((vaults[best], vaults[best].Rows[_taken[best]]!));
            _taken[best]++;
        }

        // Past what this bridge does not show, or the next page would start at it again.
        for (var vault = 0; vault < vaults.Count; vault++)
        {
            if (Next(vaults[vault], _taken[vault]) == vaults[vault].Rows.Count)
            {
                _taken[vault] = vaults[vault].Rows.Count;
            }
        }

        Shown = shown;
        Remaining = vaults.Select((vault, at) => vault.Matched - vault.Passed - _taken[at]).Sum();
    }

    /// <summary>The items shown, best first, each with its vault.</summary>
    internal IReadOnlyList<(VaultFinds Vault, FoundItem Item)> Shown { get; }

    /// <summary>How many more matched.</summary>
    internal int Remaining { get; }

    /// <summary>Where the page after this one goes on in the vault at <paramref name="vault"/>; it names no item this bridge does not show.</summary>
    internal FoundPlace PlaceIn(int vault) =>
        _taken[vault] is > 0 and var taken
            ? new FoundPlace(_vaults[vault].Passed + taken, _vaults[vault].Rows[taken - 1] is { } last ? EntryHandle.For(last.Access.Entry.Listing.Name) : null)
            : _vaults[vault].From;

    /// <summary>The places a search's <c>after</c> argument names, one for each vault it reaches.</summary>
    /// <param name="after">The argument, or null for the first page.</param>
    /// <param name="query">The search it came with.</param>
    /// <param name="vaults">The names of the vaults the search reaches, in order.</param>
    /// <returns>The places, or null when it is not what <see cref="Write"/> makes for that search of those vaults.</returns>
    internal static IReadOnlyList<FoundPlace>? Read(string? after, AccessQuery query, IReadOnlyList<string> vaults)
    {
        if (after is null)
        {
            return new FoundPlace[vaults.Count];
        }

        var parts = after.Split(_separator);

        if (parts.Length != vaults.Count + 1 || parts[0] != SearchOf(query, vaults))
        {
            return null;
        }

        List<FoundPlace> places = [];

        foreach (var part in parts.Skip(1))
        {
            var mark = part.IndexOf(_handleMark, StringComparison.Ordinal);
            var handle = mark < 0 ? null : part[(mark + 1)..];

            if (!int.TryParse(mark < 0 ? part : part[..mark], NumberStyles.None, CultureInfo.InvariantCulture, out var position)
                || (handle is not null && !EntryHandle.LooksLikeHandle(handle)))
            {
                return null;
            }

            places.Add(new FoundPlace(position, handle));
        }

        return places;
    }

    /// <summary>The places as the <c>after</c> argument carries them, with a mark of the search they belong to.</summary>
    internal static string Write(AccessQuery query, IReadOnlyList<string> vaults, IEnumerable<FoundPlace> places) =>
        string.Join(_separator, places
            .Select(place => place.Position.ToString(CultureInfo.InvariantCulture) + (place.Handle is { } handle ? _handleMark + handle : string.Empty))
            .Prepend(SearchOf(query, vaults)));

    /// <summary>A mark of a search and the vaults it reaches, the same whenever the same search is made. It guards against a mix-up and holds no secret.</summary>
    private static string SearchOf(AccessQuery query, IReadOnlyList<string> vaults)
    {
        string?[] parts = [query.Text?.Trim(), query.Host?.Trim(), query.Kind?.ToString(), query.RelatedTo?.Trim(), query.Project?.Trim(), .. vaults];

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts))))[.._searchLength];
    }

    /// <summary>The vault whose next shown item is the best, or null when none has one left.</summary>
    private int? Best()
    {
        int? best = null;

        for (var vault = 0; vault < _vaults.Count; vault++)
        {
            _taken[vault] = Next(_vaults[vault], _taken[vault]);

            if (_taken[vault] < _vaults[vault].Rows.Count
                && (best is not { } held || RankAt(vault).CompareTo(RankAt(held)) > 0))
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

    private (AccessMatchReason Reason, int Site, int Score) RankAt(int vault) => _vaults[vault].Rows[_taken[vault]]!.Match?.Rank ?? default;
}
