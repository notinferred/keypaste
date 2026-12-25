using System.Collections.ObjectModel;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The requests whose card went unanswered, the oldest first, each opening its card again. It shows nothing while none waits.</summary>
internal sealed partial class WaitingForYouViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(15);

    private readonly UnansweredRequests _requests;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private ITimer? _ages;
    private bool _disposed;

    /// <param name="requests">What waits, in every open vault.</param>
    /// <param name="clock">Tells how long ago each was asked.</param>
    /// <param name="post">Runs a change on the UI thread.</param>
    internal WaitingForYouViewModel(UnansweredRequests requests, TimeProvider clock, Action<Action>? post)
    {
        (_requests, _clock, _post) = (requests, clock, post ?? (run => run()));
        _requests.Changed += OnChanged;
        Refresh();
    }

    // Instance member because a compiled binding reads the list's model, not a type's constants.
#pragma warning disable CA1822
    internal string Heading => WaitingWords.Heading;
#pragma warning restore CA1822

    internal ObservableCollection<UnansweredRow> Rows { get; } = [];

    /// <summary>How many wait.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(HasRows))]
    internal partial int Count { get; private set; }

    internal string CountText => UseText.Count(Count);

    internal bool HasRows => Count > 0;

    public void Dispose()
    {
        _disposed = true;
        _requests.Changed -= OnChanged;
        _ages?.Dispose();
        _ages = null;
    }

    private void OnChanged(object? sender, EventArgs e) => _post(Refresh);

    // A row that stays keeps its place, so the keyboard and a screen reader stay on it.
    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        var now = _clock.GetUtcNow();
        var open = _requests.All;

        for (var index = Rows.Count - 1; index >= 0; index--)
        {
            if (!open.Any(request => request == Rows[index].Request))
            {
                Rows.RemoveAt(index);
            }
        }

        foreach (var (index, request) in open.Index())
        {
            if (index >= Rows.Count || Rows[index].Request != request)
            {
                Rows.Insert(index, new UnansweredRow(request, now, _requests.BringForward));
            }
        }

        Count = Rows.Count;

        if (HasRows)
        {
            _ages ??= _clock.CreateTimer(_ => _post(Age), null, _tick, _tick);
        }
        else
        {
            _ages?.Dispose();
            _ages = null;
        }
    }

    private void Age()
    {
        var now = _clock.GetUtcNow();

        foreach (var row in Rows)
        {
            row.Tick(now);
        }
    }
}
