using System.Collections.ObjectModel;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The requests that wait for the person without a card, the oldest first, each opening its card. Those a tool sent once its cards had
/// stopped share one line. It shows nothing while none waits, and holds what the person is told after a lock ended some.
/// </summary>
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
        EndedIsToldCommand = new RelayCommand(_requests.EndedAtLockIsTold);
        Refresh();
    }

    // Instance member because a compiled binding reads the list's model, not a type's constants.
#pragma warning disable CA1822
    internal string Heading => WaitingWords.Heading;
#pragma warning restore CA1822

    /// <summary>Every request, whether it has a line of its own or is on a group's.</summary>
    internal IReadOnlyList<UnansweredRow> Rows { get; private set; } = [];

    /// <summary>The list's lines: an <see cref="UnansweredRow"/>, or a <see cref="WaitingGroup"/> where its first request stands.</summary>
    internal ObservableCollection<object> Lines { get; } = [];

    /// <summary>Raised before lines change, as the keyboard may be on one that goes.</summary>
    internal event Action? Changing;

    /// <summary>How many wait.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(HasRows))]
    internal partial int Count { get; private set; }

    internal string CountText => UseText.Count(Count);

    internal bool HasRows => Count > 0;

    /// <summary>How many requests a lock ended, for the notice after the unlock, or none once it is told.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndedText), nameof(HasEnded))]
    internal partial int Ended { get; private set; }

    internal string EndedText => WaitingWords.EndedAtLock(Ended);

    internal bool HasEnded => Ended > 0;

    /// <summary>Takes that notice away for good.</summary>
    internal RelayCommand EndedIsToldCommand { get; }

    public void Dispose()
    {
        _disposed = true;
        _requests.Changed -= OnChanged;
        _ages?.Dispose();
        _ages = null;
    }

    private void OnChanged(object? sender, EventArgs e) => _post(Refresh);

    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        Ended = _requests.EndedAtLock;
        List<UnansweredRow> rows = [.. _requests.All.Select(request => Rows.FirstOrDefault(row => row.Request == request) ?? new UnansweredRow(request, _clock.GetUtcNow(), _requests.BringForward))];

        if (!rows.SequenceEqual(Rows))
        {
            Changing?.Invoke();
            Rows = rows;
            Arrange();
        }

        Age();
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

    private void Arrange()
    {
        var groups = Rows.Where(row => !row.Request.Question.HadCard).GroupBy(row => WaitingGroup.SourceOf(row.Request)).Where(group => group.Count() > 1).ToDictionary(group => group.Key);
        List<object> lines = [];

        foreach (var row in Rows)
        {
            if (row.Request.Question.HadCard || !groups.TryGetValue(WaitingGroup.SourceOf(row.Request), out var members))
            {
                lines.Add(row);
            }
            else if (ReferenceEquals(members.First(), row))
            {
                var line = Lines.OfType<WaitingGroup>().FirstOrDefault(each => each.Source.Equals(members.Key)) ?? new WaitingGroup(members.Key);
                Follow(line.Rows, [.. members]);
                lines.Add(line);
            }
        }

        Follow(Lines, lines);
    }

    // What stays keeps its control, so the keyboard and a screen reader stay on it.
    private static void Follow<T>(ObservableCollection<T> shown, IReadOnlyList<T> now)
        where T : class
    {
        for (var index = shown.Count - 1; index >= 0; index--)
        {
            if (!now.Contains(shown[index]))
            {
                shown.RemoveAt(index);
            }
        }

        foreach (var (index, each) in now.Index())
        {
            if (index >= shown.Count || !ReferenceEquals(shown[index], each))
            {
                // One already further down moves up, as a group does whose oldest request had a line of its own.
                if (shown.IndexOf(each) is var at and >= 0)
                {
                    shown.Move(at, index);
                }
                else
                {
                    shown.Insert(index, each);
                }
            }
        }
    }

    private void Age()
    {
        var now = _clock.GetUtcNow();

        foreach (var row in Rows)
        {
            row.Tick(now);
        }

        foreach (var group in Lines.OfType<WaitingGroup>())
        {
            group.Tick(now);
        }
    }
}
