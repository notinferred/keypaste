using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Keypaste.Core.SiteIcons;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.Tests;

/// <summary>An icon library in memory that keeps the name of each site it was asked for.</summary>
internal sealed class FakeIconLibrary : HttpMessageHandler
{
    /// <summary>A filled square, 2 units inside the grid, which no kind's icon looks like.</summary>
    internal const string Square = "M2 2H22V22H2Z";

    private readonly Lock _gate = new();
    private readonly List<string> _asked = [];
    private readonly Queue<DateTimeOffset> _minute = new();
    private TaskCompletionSource? _held;
    private string? _answered;
    private int _underWay;

    /// <summary>What it answers for a site: the lines, an empty answer for a failing server, or nothing for a site it has none for.</summary>
    internal Func<string, string?> Answer { get; set; } = site => $"{site} {Square}\n";

    /// <summary>What an empty answer comes as.</summary>
    internal HttpStatusCode Failure { get; init; } = HttpStatusCode.ServiceUnavailable;

    /// <summary>Whether a held request that is closed ends as one whose transport went first.</summary>
    internal bool ClosesFirst { get; init; }

    /// <summary>The most requests in any minute, on <see cref="Clock"/>.</summary>
    internal int MostInAMinute { get; private set; }

    internal ManualClock Clock { get; } = new(AppClock.Start);

    /// <summary>The sites asked for, in order.</summary>
    internal IReadOnlyList<string> Asked
    {
        get
        {
            lock (_gate)
            {
                return [.. _asked];
            }
        }
    }

    /// <summary>When it was last asked, on <see cref="Clock"/>.</summary>
    internal DateTimeOffset LastAsked { get; private set; }

    internal int UnderWay => Volatile.Read(ref _underWay);

    /// <summary>The most requests that were under way at once.</summary>
    internal int MostAtOnce { get; private set; }

    /// <summary>The app's count of what it asked, one for every unlock.</summary>
    internal SiteIconLimits Limits { get; } = new();

    /// <summary>The app's icons asked of this library, through the app's own way to the internet.</summary>
    internal SiteIcons For(DesktopPreferences preferences) => For(preferences, []);

    /// <summary><see cref="For(DesktopPreferences)"/>, whose answers these vaults save while they are open.</summary>
    internal SiteIcons For(DesktopPreferences preferences, params AppVaultSession[] vaults)
    {
        var over = preferences.Internet.Over(this);
        return new SiteIcons(new SiteIconClient(over, new Uri("https://icons.example.com/")), preferences, Limits, Clock, UiThread.Post, over, () => [.. vaults.Where(vault => vault.IsUnlocked)]);
    }

    /// <summary>Leaves every request without its answer until <see cref="Release"/>.</summary>
    /// <param name="except">A site answered all the same.</param>
    internal void Hold(string? except = null)
    {
        _answered = except;
        _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal void Release()
    {
        var held = _held;
        _held = null;
        held?.SetResult();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var site = request.RequestUri!.AbsolutePath["/v1/".Length..];
        string? answer;

        lock (_gate)
        {
            // Chosen as it is asked, so a test that then changes Answer changes only the requests after this one.
            answer = Answer(site);
            _asked.Add(site);
            LastAsked = Clock.GetUtcNow();
            _minute.Enqueue(LastAsked);

            while (LastAsked - _minute.Peek() >= TimeSpan.FromMinutes(1))
            {
                _minute.Dequeue();
            }

            MostInAMinute = Math.Max(MostInAMinute, _minute.Count);
            MostAtOnce = Math.Max(MostAtOnce, ++_underWay);
        }

        try
        {
            if (_held is { } held && site != _answered)
            {
                await held.Task.WaitAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (ClosesFirst)
        {
            throw new ObjectDisposedException(nameof(FakeIconLibrary));
        }
        finally
        {
            lock (_gate)
            {
                _underWay--;
            }
        }

        return new HttpResponseMessage(answer switch { null => HttpStatusCode.NotFound, "" => Failure, _ => HttpStatusCode.OK })
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(answer ?? string.Empty)) { Headers = { ContentType = new MediaTypeHeaderValue("text/plain") } },
        };
    }
}
