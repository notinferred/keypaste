using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Audit;

namespace Keypaste.Core.Ownership;

/// <summary>A search whose bridge has yet to say which of the items it was sent its answer names.</summary>
/// <param name="Request">The ID of the search and of its line.</param>
/// <param name="Session">The unlock it was answered from.</param>
/// <param name="Caller">The process it was answered to, or null where the system does not say.</param>
/// <param name="Line">Its line.</param>
/// <param name="Items">The UUID of each item sent, by its handle.</param>
internal sealed record SentSearch(string Request, string? Session, int? Caller, AuditRecord Line, IReadOnlyDictionary<string, string> Items);

/// <summary>The searches answered to a bridge serving several vaults, each kept until it says which items its answer names.</summary>
/// <remarks>
/// A bridge that never says so leaves the search's own line as it is, which lists every item sent. Only the latest are kept, and none
/// past its unlock, so such a bridge fills nothing.
/// </remarks>
internal sealed class SentSearches
{
    /// <summary>The most searches kept, past which the oldest is forgotten and what its bridge says of it is refused.</summary>
    internal const int Maximum = 64;

    private readonly Lock _lock = new();
    private readonly List<SentSearch> _searches = [];

    /// <summary>Keeps a search about to be sent.</summary>
    internal void Add(SentSearch search)
    {
        lock (_lock)
        {
            _searches.RemoveAll(earlier => !string.Equals(earlier.Session, search.Session, StringComparison.Ordinal));

            if (_searches.Count == Maximum)
            {
                _searches.RemoveAt(0);
            }

            _searches.Add(search);
        }
    }

    /// <summary>Takes the search a bridge speaks of, which it can do once and only from the process and the unlock it was answered to.</summary>
    internal bool TryTake(string request, string session, int? caller, [NotNullWhen(true)] out SentSearch? search)
    {
        lock (_lock)
        {
            search = _searches.Find(sent => string.Equals(sent.Request, request, StringComparison.Ordinal)
                && string.Equals(sent.Session, session, StringComparison.Ordinal)
                && sent.Caller == caller);

            return search is not null && _searches.Remove(search);
        }
    }
}
