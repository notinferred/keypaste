using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels;

/// <summary>
/// An item's TOTP in the entry pane: a mask as wide as its code, the seconds until the next code, and a way
/// to see or copy the current one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Neither the code nor the seed is a property of this object.</b> <see cref="Reveal"/> and Copy compute
/// the code from the open vault at the moment it is asked for, as <see cref="EntryFieldRow"/> reads a value,
/// and the spec holding the seed is zeroed before either returns. The countdown is worked out from the
/// period alone, so a tick reads nothing from the vault; the tick that finds a new period raises
/// <see cref="Changed"/>, so a reveal in progress reads the new code from the vault in its turn.
/// </para>
/// <para>
/// The code is masked until revealed, as the password is: while it is current it is a credential, and a
/// screen share or a recording would carry it.
/// </para>
/// </remarks>
internal sealed partial class EntryTotpRow : ObservableObject, IRevealSource, IDisposable, ICountsCopies
{
    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(1);

    private readonly EntryDetailViewModel _owner;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _period;
    private readonly ITimer _timer;
    private long _step;

    internal EntryTotpRow(EntryDetailViewModel owner, TimeProvider clock, Action<Action> post, int digits, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(post);

        _owner = owner;
        _clock = clock;
        _period = period;
        MaskedLength = digits;

        Tick();
        _timer = clock.CreateTimer(_ => post(Tick), null, _tick, _tick);
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public int MaskedLength { get; }

    /// <summary>Whole seconds until the next code, read from the clock rather than counted down.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Countdown))]
    internal partial int SecondsLeft { get; private set; }

    /// <summary>The countdown as the pane draws it.</summary>
    internal string Countdown => Invariant($"{SecondsLeft}s");

    /// <inheritdoc/>
    public string? Reveal() => _owner.ReadTotpCode();

    /// <inheritdoc/>
    /// <remarks>The code was only ever the control's; there is nothing here to give back.</remarks>
    public void Conceal()
    {
    }

    /// <summary>Stops the countdown.</summary>
    public void Dispose() => _timer.Dispose();

    private void Tick()
    {
        var now = _clock.GetUtcNow();
        var step = (now - DateTimeOffset.UnixEpoch).Ticks / _period.Ticks;

        SecondsLeft = (int)Math.Ceiling(TotpSpec.Remaining(_period, now).TotalSeconds);

        if (step == _step)
        {
            return;
        }

        _step = step;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies the current code, with the clipboard's clearing countdown.</summary>
    [RelayCommand]
    private async Task CopyAsync()
    {
        if (_owner.ReadTotpCode() is { } code)
        {
            await _owner.CopyCountedAsync(() => _owner.Clipboard.CopyAsync(code, Resources.Strings.TOTP)).ConfigureAwait(true);
        }
    }

    /// <inheritdoc/>
    public Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy) => _owner.CopyCountedAsync(clipboard, copy);
}
