using System.Collections.ObjectModel;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>What the toast band is saying: one toast, the newest replacing the one before, and while a dialog is up the newest waits for it to close.</summary>
internal sealed class ToastStack(TimeProvider clock, Action<Action> post) : IDisposable
{
    private static readonly TimeSpan _shortest = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan _perCharacter = TimeSpan.FromMilliseconds(60);
    private (string Message, ToastTone Tone, ToastAction? Offer, ToastAction? Second)? _waiting;
    private bool _isHeld;

    /// <summary>Raised when a toast shows or goes.</summary>
    internal event Action? ShownChanged;

    internal ObservableCollection<Toast> Shown { get; } = [];

    /// <summary>Whether a toast is on screen.</summary>
    internal bool IsShowing => Shown.Count > 0;

    internal static TimeSpan DurationOf(string message) => TimeSpan.FromTicks(Math.Max(_shortest.Ticks, _perCharacter.Ticks * message.Length));

    /// <summary>Whether a dialog is up, so a toast waits rather than lying over it, the one showing as the dialog opens included.</summary>
    /// <remarks>Toasts sit at the window's foot, where a dialog's answers are, so one already showing waits too and comes back once the dialog closes.</remarks>
    internal bool IsHeld
    {
        get => _isHeld;
        set
        {
            if (value && !_isHeld && Shown.LastOrDefault() is { } showing)
            {
                _waiting ??= showing.Content;

                foreach (var toast in Shown.ToList())
                {
                    Remove(toast);
                }
            }

            _isHeld = value;

            if (!value && _waiting is var (message, tone, offer, second))
            {
                _waiting = null;
                Show(message, tone, offer, second);
            }
        }
    }

    internal void Show(string message, ToastTone tone, ToastAction? offer = null, ToastAction? second = null)
    {
        if (_isHeld)
        {
            _waiting = (message, tone, offer, second);
            return;
        }

        if (Shown.FirstOrDefault(toast => toast.Content == (message, tone, offer, second)) is { } same)
        {
            same.Restart();
            return;
        }

        foreach (var older in Shown.ToList())
        {
            Remove(older);
        }

        Shown.Add(new Toast(message, tone, clock, post, Remove, offer, second));
        ShownChanged?.Invoke();
    }

    /// <summary>Withdraws an offer when its vault locks, including a notice waiting behind a dialog.</summary>
    internal void Withdraw(ToastAction offer)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (ReferenceEquals(_waiting?.Offer, offer))
        {
            _waiting = null;
        }

        if (Shown.FirstOrDefault(toast => ReferenceEquals(toast.Content.Offer, offer)) is { } showing)
        {
            Remove(showing);
        }
    }

    public void Dispose()
    {
        foreach (var toast in Shown.ToList())
        {
            Remove(toast);
        }
    }

    private void Remove(Toast toast)
    {
        toast.Dispose();
        if (Shown.Remove(toast))
        {
            ShownChanged?.Invoke();
        }
    }
}
