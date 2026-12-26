using System.Collections.ObjectModel;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>
/// The most recent timed report, any saved-copy warnings and, in a place of its own, the notice of a change a lock lost. All wait behind a dialog.
/// Nothing else in the app names a lost change, so its notice alone also waits for the window to be in use, and each has its turn.
/// </summary>
internal sealed class ToastStack(TimeProvider clock, Action<Action> post) : IDisposable
{
    private static readonly TimeSpan _shortest = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan _perCharacter = TimeSpan.FromMilliseconds(60);
    private readonly Dictionary<Toast, string> _savedCopies = [];
    private (string Message, ToastTone Tone, ToastAction? Offer, string? Details)? _waiting;
    private Toast? _timed;
    private readonly List<(DroppedEdit Lost, Toast Notice)> _losses = [];
    private bool _isHeld;
    private bool _isInView = true;

    internal ObservableCollection<Toast> Shown { get; } = [];

    /// <summary>The one notice up of a change a lock lost, or none; the next takes its place once it was read.</summary>
    internal ObservableCollection<Toast> Lost { get; } = [];

    internal static TimeSpan DurationOf(string message) => TimeSpan.FromTicks(Math.Max(_shortest.Ticks, _perCharacter.Ticks * message.Length));

    internal bool IsHeld
    {
        get => _isHeld;
        set
        {
            if (_isHeld == value)
            {
                return;
            }

            _isHeld = value;
            ShowNextLoss();
            if (value)
            {
                if (_timed is { } report)
                {
                    _waiting = report.Content;
                    TakeDown(report);
                }

                Shown.Clear();
                return;
            }

            foreach (var warning in _savedCopies.Keys)
            {
                Shown.Add(warning);
            }

            if (_waiting is var (message, tone, offer, details))
            {
                _waiting = null;
                Show(message, tone, offer, details);
            }
        }
    }

    /// <summary>Whether the window is the one in use, and not hidden or behind another app.</summary>
    internal bool IsInView
    {
        get => _isInView;
        set
        {
            _isInView = value;
            ShowNextLoss();
        }
    }

    internal void Show(string message, ToastTone tone, ToastAction? offer = null, string? details = null)
    {
        if (_isHeld)
        {
            LetGo(_waiting?.Offer);
            _waiting = (message, tone, offer, details);
            return;
        }

        if (_timed is { } prior)
        {
            if (prior.Content == (message, tone, offer, details))
            {
                prior.Restart();
                return;
            }

            Remove(prior);
        }

        _timed = new Toast(message, tone, clock, post, Remove, offer, details: details);
        Shown.Add(_timed);
    }

    /// <summary>Names a change its vault's lock lost, once however often it is asked to before it was read.</summary>
    /// <param name="lost">The change.</param>
    /// <param name="message">What to say of it.</param>
    /// <param name="offer">What the notice offers.</param>
    /// <param name="told">Run once the notice had its whole time in view or was answered, and not when the vault's next lock withdraws it.</param>
    internal void ShowLost(DroppedEdit lost, string message, ToastAction? offer, Action told)
    {
        if (_losses.Exists(loss => loss.Lost == lost))
        {
            return;
        }

        _losses.Add((lost, new Toast(message, ToastTone.Information, clock, post, Read, offer, waits: true)));
        ShowNextLoss();

        void Read(Toast notice)
        {
            Remove(notice);
            told();
        }
    }

    /// <summary>The copy stays outside the vault after saving, so the warning needs an explicit dismissal.</summary>
    internal void SavedCopy(string message, string vaultKey)
    {
        var warning = new Toast(message, ToastTone.Warning, clock, post, Remove, stays: true);
        _savedCopies.Add(warning, vaultKey);
        if (!_isHeld)
        {
            Shown.Add(warning);
        }
    }

    /// <summary>Do not name an attachment, its location or a changed item after the vault is locked or closed.</summary>
    internal void KeepReportsFrom(IEnumerable<string?> unlocked)
    {
        if (_savedCopies.Count == 0 && _losses.Count == 0)
        {
            return;
        }

        var keys = unlocked.ToHashSet(StringComparer.Ordinal);
        foreach (var copy in _savedCopies.Where(copy => !keys.Contains(copy.Value)).ToList())
        {
            Remove(copy.Key);
        }

        foreach (var loss in _losses.Where(loss => !keys.Contains(loss.Lost.VaultKey)).ToList())
        {
            Remove(loss.Notice);
        }
    }

    // When the anchor locks, only still-open vaults carry their warnings into the replacement shell.
    internal IReadOnlyList<(string Message, string VaultKey)> SavedCopies =>
        [.. _savedCopies.Select(pair => (pair.Key.Message, pair.Value))];

    /// <summary>Withdraws an offer when its vault locks, including a notice waiting behind a dialog.</summary>
    internal void Withdraw(ToastAction offer)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (ReferenceEquals(_waiting?.Offer, offer))
        {
            LetGo(offer);
            _waiting = null;
        }

        if (_timed is { } showing && ReferenceEquals(showing.Content.Offer, offer))
        {
            Remove(showing);
        }
    }

    public void Dispose()
    {
        LetGo(_waiting?.Offer);
        _waiting = null;
        if (_timed is { } timed)
        {
            Remove(timed);
        }

        foreach (var warning in _savedCopies.Keys.ToList())
        {
            Remove(warning);
        }

        foreach (var loss in _losses.ToList())
        {
            Remove(loss.Notice);
        }
    }

    private void ShowNextLoss()
    {
        var next = _isHeld || _losses.Count == 0 ? null : _losses[0].Notice;
        if (Lost.FirstOrDefault() is { } up && up != next)
        {
            up.Waits = true;
            // Its box goes, and may never say that the pointer left it.
            up.Release();
            Lost.Clear();
        }

        if (next is null)
        {
            return;
        }

        if (Lost.Count == 0)
        {
            Lost.Add(next);
        }

        next.Waits = !_isInView;
    }

    private static void LetGo(ToastAction? offer) => offer?.Gone?.Invoke();

    private void Remove(Toast toast)
    {
        TakeDown(toast);

        if (!toast.IsTaken)
        {
            LetGo(toast.Content.Offer);
        }
    }

    // Takes a toast off the screen, its offer still to be made again.
    private void TakeDown(Toast toast)
    {
        toast.Dispose();
        if (ReferenceEquals(toast, _timed))
        {
            _timed = null;
        }

        _savedCopies.Remove(toast);
        Shown.Remove(toast);
        if (_losses.RemoveAll(loss => loss.Notice == toast) > 0)
        {
            ShowNextLoss();
        }
    }
}
