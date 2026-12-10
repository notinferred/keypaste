using System.Collections.ObjectModel;

namespace Keypaste.Desktop.ViewModels;

internal enum ToastTone
{
    Success,
    Information,
    Warning,
}

/// <summary>One message in the corner, which times out unless the pointer is on it.</summary>
/// <remarks>Never put a secret in it: a toast is a line of plain text on screen.</remarks>
internal sealed class Toast : IDisposable
{
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly Action<Toast> _remove;
    private ITimer? _timer;
    private bool _held;

    internal Toast(string message, ToastTone tone, TimeProvider clock, Action<Action> post, Action<Toast> remove, ToastAction? offer = null, ToastAction? second = null)
    {
        Message = message;
        Tone = tone;
        Offer = offer;
        SecondOffer = second;
        _clock = clock;
        _post = post;
        _remove = remove;
        CloseCommand = new RelayCommand(() => _remove(this));
        ActCommand = new RelayCommand(() => Act(Offer), () => offer is not null);
        ActSecondCommand = new RelayCommand(() => Act(SecondOffer), () => second is not null);
        Restart();
    }

    internal string Message { get; }

    internal ToastTone Tone { get; }

    /// <summary>What the toast offers to do, or null for a toast that only says something.</summary>
    internal ToastAction? Offer { get; }

    internal bool HasOffer => Offer is not null;

    /// <summary>The offer's button words, or null when it offers nothing.</summary>
    internal string? OfferLabel => Offer?.Label;

    /// <summary>A second thing it offers beside the first, such as a move's Undo beside its Show, or null.</summary>
    internal ToastAction? SecondOffer { get; }

    internal bool HasSecondOffer => SecondOffer is not null;

    /// <summary>The second offer's button words, or null when there is none.</summary>
    internal string? SecondOfferLabel => SecondOffer?.Label;

    /// <summary>What the toast says and offers, as it was shown.</summary>
    internal (string Message, ToastTone Tone, ToastAction? Offer, ToastAction? Second) Content => (Message, Tone, Offer, SecondOffer);

    /// <summary>Does what the toast offers and takes the toast away.</summary>
    internal RelayCommand ActCommand { get; }

    /// <summary>Does the second thing the toast offers and takes the toast away.</summary>
    internal RelayCommand ActSecondCommand { get; }

    internal bool IsSuccess => Tone == ToastTone.Success;

    internal bool IsInformation => Tone == ToastTone.Information;

    internal bool IsWarning => Tone == ToastTone.Warning;

    internal RelayCommand CloseCommand { get; }

    /// <summary>The pointer came onto it, so its time stops.</summary>
    internal void Hold()
    {
        _held = true;
        _timer?.Dispose();
    }

    /// <summary>The pointer left, so it stays for its whole time again.</summary>
    internal void Release()
    {
        _held = false;
        Restart();
    }

    internal void Restart()
    {
        _timer?.Dispose();

        if (!_held)
        {
            _timer = _clock.CreateTimer(_ => _post(Expire), null, ToastStack.DurationOf(Message), Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose() => _timer?.Dispose();

    private void Act(ToastAction? offer)
    {
        _remove(this);
        offer?.Run();
    }

    private void Expire()
    {
        if (!_held)
        {
            _remove(this);
        }
    }
}

/// <summary>What a toast offers to do: its button's words, and what pressing it runs.</summary>
/// <param name="Label">The button's words.</param>
/// <param name="Run">What pressing it does.</param>
internal sealed record ToastAction(string Label, Action Run);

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
