namespace Keypaste.Desktop;

/// <summary>
/// How often the icon library may be asked, counted for as long as the app runs, since a lock ends the <see cref="SiteIcons"/> of its unlock
/// and the library's own limit goes on.
/// </summary>
internal sealed class SiteIconLimits
{
    private static readonly TimeSpan _minute = TimeSpan.FromMinutes(1);

    // When each request of the last minute was sent, the oldest first.
    private readonly Queue<DateTimeOffset> _sent = new();
    private DateTimeOffset _notBefore = DateTimeOffset.MinValue;

    /// <summary>How many more requests may be sent now.</summary>
    internal int Free(DateTimeOffset now)
    {
        while (_sent.TryPeek(out var oldest) && now - oldest >= _minute)
        {
            _sent.Dequeue();
        }

        return now < _notBefore ? 0 : SiteIcons.PerMinute - _sent.Count;
    }

    /// <summary>The earliest time another request may be sent; one already past when nothing holds it.</summary>
    internal DateTimeOffset Next => _sent.Count >= SiteIcons.PerMinute && _sent.Peek() + _minute is var room && room > _notBefore ? room : _notBefore;

    /// <summary>Counts a request sent.</summary>
    internal void Count(DateTimeOffset now) => _sent.Enqueue(now);

    /// <summary>Holds every request until <paramref name="until"/>, after the library couldn't be reached or refused more.</summary>
    internal void Hold(DateTimeOffset until) => _notBefore = until;
}
