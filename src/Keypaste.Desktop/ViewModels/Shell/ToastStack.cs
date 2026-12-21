using System.Collections.ObjectModel;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>The most recent timed report and any saved-copy warnings. All wait behind a dialog.</summary>
internal sealed class ToastStack(TimeProvider clock, Action<Action> post) : IDisposable
{
    private static readonly TimeSpan _shortest = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan _perCharacter = TimeSpan.FromMilliseconds(60);
    private readonly Dictionary<Toast, string> _savedCopies = [];
    private (string Message, ToastTone Tone, ToastAction? Offer)? _waiting;
    private Toast? _timed;
    private bool _isHeld;

    internal ObservableCollection<Toast> Shown { get; } = [];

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
            if (value)
            {
                if (_timed is { } report)
                {
                    _waiting = report.Content;
                    Remove(report);
                }

                Shown.Clear();
                return;
            }

            foreach (var warning in _savedCopies.Keys)
            {
                Shown.Add(warning);
            }

            if (_waiting is var (message, tone, offer))
            {
                _waiting = null;
                Show(message, tone, offer);
            }
        }
    }

    internal void Show(string message, ToastTone tone, ToastAction? offer = null)
    {
        if (_isHeld)
        {
            _waiting = (message, tone, offer);
            return;
        }

        if (_timed is { } prior)
        {
            if (prior.Content == (message, tone, offer))
            {
                prior.Restart();
                return;
            }

            Remove(prior);
        }

        _timed = new Toast(message, tone, clock, post, Remove, offer);
        Shown.Add(_timed);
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

    /// <summary>Do not name an attachment or its location after the vault is locked or closed.</summary>
    internal void KeepSavedCopiesFrom(IEnumerable<string?> unlocked)
    {
        if (_savedCopies.Count == 0)
        {
            return;
        }

        var keys = unlocked.ToHashSet(StringComparer.Ordinal);
        foreach (var copy in _savedCopies.Where(copy => !keys.Contains(copy.Value)).ToList())
        {
            Remove(copy.Key);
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
            _waiting = null;
        }

        if (_timed is { } showing && ReferenceEquals(showing.Content.Offer, offer))
        {
            Remove(showing);
        }
    }

    public void Dispose()
    {
        _waiting = null;
        if (_timed is { } timed)
        {
            Remove(timed);
        }

        foreach (var warning in _savedCopies.Keys.ToList())
        {
            Remove(warning);
        }
    }

    private void Remove(Toast toast)
    {
        toast.Dispose();
        if (ReferenceEquals(toast, _timed))
        {
            _timed = null;
        }

        _savedCopies.Remove(toast);
        Shown.Remove(toast);
    }
}
