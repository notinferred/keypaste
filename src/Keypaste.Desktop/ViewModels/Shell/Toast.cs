namespace Keypaste.Desktop.ViewModels.Shell;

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
    private ToastAction? Offer { get; }

    internal bool HasOffer => Offer is not null;

    /// <summary>The offer's button words, or null when it offers nothing.</summary>
    internal string? OfferLabel => Offer?.Label;

    /// <summary>A second thing it offers beside the first, such as a move's Undo beside its Show, or null.</summary>
    private ToastAction? SecondOffer { get; }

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
