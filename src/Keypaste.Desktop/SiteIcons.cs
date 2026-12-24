#pragma warning disable RS0030 // The unlocked app's own icon client and its transport.
using Avalonia;
using Avalonia.Media;
using Keypaste.Core.Online;
using Keypaste.Core.SiteIcons;
using Keypaste.Core.Web;
using Keypaste.Desktop.Preferences;

namespace Keypaste.Desktop;

/// <summary>The websites' icons for what is on screen, asked of the icon library while a vault is open.</summary>
/// <remarks>
/// <para>
/// Only a tile on screen asks, once it has stayed <see cref="Settled"/>, so scrolling past an item asks for nothing. At most
/// <see cref="AtOnce"/> requests are under way and <see cref="PerMinute"/> are sent in any minute; the tiles past that wait, and ask by
/// themselves while they stay on screen. A site is asked for once until a lock, whatever its answer. One
/// that gets no usable answer is left alone for <see cref="AfterFailure"/>, and so is every site while the library can't be reached or
/// refuses more; what failed is then asked for after the rest.
/// </para>
/// <para>
/// Answers are kept in memory until the vaults lock and never written: a file of them would be a list of the person's websites beside a
/// locked vault. That costs one request for each website shown, each time the app is unlocked.
/// </para>
/// </remarks>
internal sealed class SiteIcons : IDisposable
{
    internal const int AtOnce = 4;

    /// <summary>The most requests in any minute: the library refuses past about 300 from one address, which other computers may share.</summary>
    internal const int PerMinute = 200;

    private static readonly TimeSpan _minute = TimeSpan.FromMinutes(1);

    private readonly SiteIconClient _client;
    private readonly IDisposable? _transport;
    private readonly DesktopPreferences _preferences;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly CancellationTokenSource _closed = new();
    private readonly ITimer _timer;

    private readonly Dictionary<string, SiteIconSet> _answers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Geometry?> _drawn = new(StringComparer.Ordinal);

    // The sites on screen that wait for an answer, the oldest first.
    private readonly List<Waiting> _waiting = [];
    private readonly HashSet<string> _underWay = new(StringComparer.Ordinal);

    // When each request of the last minute was sent, the oldest first.
    private readonly Queue<DateTimeOffset> _sent = new();
    // When a site that failed may be asked for again.
    private readonly Dictionary<string, DateTimeOffset> _failed = new(StringComparer.Ordinal);
    private int _locks;
    private DateTimeOffset _notBefore = DateTimeOffset.MinValue;
    private bool _disposed;

    /// <summary>Asks one library, on the UI thread.</summary>
    /// <param name="client">The library.</param>
    /// <param name="preferences">The app's settings, whose Offline mode holds every request.</param>
    /// <param name="clock">The clock the waits run on.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    /// <param name="transport">What the client sends over, disposed with this.</param>
    internal SiteIcons(SiteIconClient client, DesktopPreferences preferences, TimeProvider clock, Action<Action> post, IDisposable? transport = null)
    {
        _client = client;
        _transport = transport;
        _preferences = preferences;
        _clock = clock;
        _post = post;
        _timer = clock.CreateTimer(_ => _post(Ask), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _preferences.Changed += OnPreferencesChanged;
    }

    /// <summary>How long a tile stays on screen before its site is asked for.</summary>
    internal static TimeSpan Settled { get; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How long a site without a usable answer, or a library that can't be asked, is left alone.</summary>
    internal static TimeSpan AfterFailure { get; } = TimeSpan.FromMinutes(5);

    /// <summary>The icons of the library itself, which only the program people run asks.</summary>
    internal static SiteIcons FromLibrary(DesktopPreferences preferences, TimeProvider clock, Action<Action> post)
    {
        var transport = SiteIconClient.CreateTransport(preferences.Internet);
        return new SiteIcons(new SiteIconClient(transport, SiteIconClient.Library), preferences, clock, post, transport);
    }

    /// <summary>Shows the icon of an item's website, at once when it is known, else when it arrives.</summary>
    /// <param name="address">The item's web address.</param>
    /// <param name="show">Called with the icon; never called for a site without one.</param>
    /// <returns>Ends the wait when disposed; null when there is nothing to wait for.</returns>
    internal IDisposable? Show(string address, Action<Geometry> show)
    {
        if (_disposed || IconSite.Of(address) is not { } asked)
        {
            return null;
        }

        if (_answers.ContainsKey(asked.Site))
        {
            Draw(asked, show);
            return null;
        }

        var waiting = new Waiting(this, asked, show, _clock.GetUtcNow());
        _waiting.Add(waiting);
        Ask();
        return waiting;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _preferences.Changed -= OnPreferencesChanged;
        _timer.Dispose();
        _closed.Cancel();
        _closed.Dispose();
        _transport?.Dispose();
        _waiting.Clear();
        Forget();
    }

    /// <summary>Forgets every website asked for, as any vault locks, whichever vault's items named it; an icon on screen stays drawn.</summary>
    internal void Forget()
    {
        _locks++;
        _answers.Clear();
        _drawn.Clear();
        _failed.Clear();
    }

    private void OnPreferencesChanged(object? sender, EventArgs e) => _post(Ask);

    /// <summary>Asks for the tiles that have settled, as far as the limits let it, and sets the timer for when more may be asked.</summary>
    private void Ask()
    {
        if (_disposed || _preferences.Internet.IsOffline)
        {
            return;
        }

        var now = _clock.GetUtcNow();

        while (_sent.TryPeek(out var oldest) && now - oldest >= _minute)
        {
            _sent.Dequeue();
        }

        var free = now < _notBefore ? 0 : Math.Min(AtOnce - _underWay.Count, PerMinute - _sent.Count);

        var ready = _waiting.Where(waiting => !_underWay.Contains(waiting.Asked.Site) && ReadyAt(waiting) <= now)
            .Select(waiting => waiting.Asked.Site)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(site => _failed.GetValueOrDefault(site));

        foreach (var site in ready.Take(free).ToList())
        {
            _underWay.Add(site);
            _sent.Enqueue(now);
            _ = AskAsync(site, _locks, _closed.Token);
        }

        if (_waiting.Where(waiting => !_underWay.Contains(waiting.Asked.Site)).Select(waiting => (DateTimeOffset?)ReadyAt(waiting)).Min() is not { } earliest)
        {
            return;
        }

        DateTimeOffset[] waits = [earliest, _notBefore, _sent.Count >= PerMinute ? _sent.Peek() + _minute : now];

        // With nothing to wait for but a place under way, the next answer asks.
        if (waits.Max() is var next && next > now)
        {
            _timer.Change(next - now, Timeout.InfiniteTimeSpan);
        }
    }

    private DateTimeOffset ReadyAt(Waiting waiting)
    {
        var settled = waiting.Since + Settled;
        return _failed.TryGetValue(waiting.Asked.Site, out var again) && again > settled ? again : settled;
    }

    private async Task AskAsync(string site, int locks, CancellationToken closed)
    {
        SiteIconSet? answer = null;
        var away = false;

        try
        {
            answer = await Task.Run(() => _client.AskAsync(site, closed), closed).ConfigureAwait(false);
        }
        catch (Exception exception) when (closed.IsCancellationRequested && exception is (OperationCanceledException or ObjectDisposedException))
        {
            // A lock closed the transport, perhaps before this request reached it.
            return;
        }
        catch (IconLibraryAwayException)
        {
            away = true;
        }
        catch (OfflineException)
        {
            // It waits as it did, for Offline mode to be turned off, which may have happened already.
            _post(() =>
            {
                _underWay.Remove(site);
                Ask();
            });
            return;
        }

        _post(() => Answered(site, answer, away, locks));
    }

    private void Answered(string site, SiteIconSet? answer, bool away, int locks)
    {
        if (_disposed)
        {
            return;
        }

        _underWay.Remove(site);

        if (answer is null)
        {
            var again = _clock.GetUtcNow() + AfterFailure;
            _notBefore = away ? again : _notBefore;

            if (locks == _locks)
            {
                _failed[site] = again;
            }

            Ask();
            return;
        }

        var shown = _waiting.Where(waiting => string.Equals(waiting.Asked.Site, site, StringComparison.Ordinal)).ToList();

        // An answer to a vault that locked meanwhile is forgotten with it, unless another vault's item waits for it.
        if (locks != _locks && shown.Count == 0)
        {
            Ask();
            return;
        }

        _failed.Remove(site);
        _answers[site] = answer;

        foreach (var waiting in shown)
        {
            _waiting.Remove(waiting);
            Draw(waiting.Asked, waiting.Show);
        }

        Ask();
    }

    private void Draw((string Host, string Site) asked, Action<Geometry> show)
    {
        if (!_drawn.TryGetValue(asked.Host, out var geometry))
        {
            geometry = _answers[asked.Site].For(asked.Host) is { } icon ? Outline(icon) : null;
            _drawn[asked.Host] = geometry;
        }

        if (geometry is not null)
        {
            show(geometry);
        }
    }

    private static StreamGeometry Outline(IconPath icon)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.SetFillRule(FillRule.NonZero);
        var open = false;

        foreach (var step in icon.Steps)
        {
            var end = new Point(step.X, step.Y);

            switch (step.Kind)
            {
                case IconStepKind.Move:
                    if (open)
                    {
                        context.EndFigure(isClosed: true);
                    }

                    context.BeginFigure(end, isFilled: true);
                    open = true;
                    break;

                case IconStepKind.Line:
                    context.LineTo(end);
                    break;

                case IconStepKind.Curve:
                    context.CubicBezierTo(new Point(step.X1, step.Y1), new Point(step.X2, step.Y2), end);
                    break;

                case IconStepKind.Close:
                    if (open)
                    {
                        context.EndFigure(isClosed: true);
                    }

                    open = false;
                    break;
            }
        }

        if (open)
        {
            context.EndFigure(isClosed: true);
        }

        return geometry;
    }

    private sealed record Waiting(SiteIcons Owner, (string Host, string Site) Asked, Action<Geometry> Show, DateTimeOffset Since) : IDisposable
    {
        public void Dispose() => Owner._waiting.Remove(this);
    }
}
