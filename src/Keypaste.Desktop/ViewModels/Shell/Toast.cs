namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>A floating report with an optional action. Timed reports pause while pointed at or focused.</summary>
/// <remarks>Never put a secret in it. The report is plain text on screen.</remarks>
internal sealed class Toast : IDisposable
{
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly Action<Toast> _remove;
    private readonly bool _stays;
    private ITimer? _timer;
    private int _generation;
    private bool _held;
    private bool _disposed;

    internal Toast(string message, ToastTone tone, TimeProvider clock, Action<Action> post, Action<Toast> remove, ToastAction? offer = null, bool stays = false)
    {
        Message = message;
        Tone = tone;
        Offer = offer;
        _clock = clock;
        _post = post;
        _remove = remove;
        _stays = stays;
        CloseCommand = new RelayCommand(() => _remove(this));
        ActCommand = new RelayCommand(Act, () => offer is not null && !_disposed);
        Restart();
    }

    internal string Message { get; }

    internal ToastTone Tone { get; }

    private ToastAction? Offer { get; }

    internal bool HasOffer => Offer is not null;

    internal string? OfferLabel => Offer?.Label;

    internal (string Message, ToastTone Tone, ToastAction? Offer) Content => (Message, Tone, Offer);

    internal RelayCommand ActCommand { get; }

    internal bool IsSuccess => Tone == ToastTone.Success;

    internal bool IsInformation => Tone == ToastTone.Information;

    internal bool IsWarning => Tone == ToastTone.Warning;

    internal RelayCommand CloseCommand { get; }

    internal void Hold()
    {
        _held = true;
        _timer?.Dispose();
    }

    internal void Release()
    {
        _held = false;
        Restart();
    }

    internal void Restart()
    {
        _timer?.Dispose();
        if (!_stays && !_held && !_disposed)
        {
            // A timer can have posted its callback before a hover or a repeat restarted the interval.
            var generation = ++_generation;
            _timer = _clock.CreateTimer(_ => _post(() => Expire(generation)), null, ToastStack.DurationOf(Message), Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
    }

    private void Act()
    {
        if (!_disposed && Offer is { } offer)
        {
            _remove(this);
            offer.Run();
        }
    }

    private void Expire(int generation)
    {
        if (!_disposed && !_held && generation == _generation)
        {
            _remove(this);
        }
    }
}
