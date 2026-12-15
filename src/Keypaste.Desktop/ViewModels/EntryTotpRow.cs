using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels;

/// <summary>
/// A one-time code in the entry pane, the item's own or a field typed One-time code: its current code, shown, with the time left on it as a
/// bar and in seconds, and a way to copy it (DESIGN, Field row: One-time code shows its current code and hides its setup key).
/// </summary>
/// <remarks>
/// <para>
/// <b>The seed is never a property of this object.</b> The code is computed from the open vault once per period, and the spec holding the
/// seed is zeroed before that returns. The countdown is worked out from the period alone, so the other ticks read nothing from the vault.
/// </para>
/// <para>
/// The code shows, as the founder chose for the type (2026-12-14, #1): it is what the person types into a site, and it is good only until
/// its period ends.
/// </para>
/// </remarks>
internal sealed partial class EntryTotpRow : ObservableObject, IRevealSource, IDisposable, ICountsCopies
{
    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(1);

    private readonly EntryDetailViewModel _owner;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _period;
    private readonly ITimer _timer;
    private readonly Func<string?> _read;
    private readonly string _label;
    private long _step;

    /// <param name="owner">The pane.</param>
    /// <param name="clock">The clock codes are computed at.</param>
    /// <param name="post">Runs a tick on the window's thread.</param>
    /// <param name="digits">How many digits a code has.</param>
    /// <param name="period">How long a code lasts.</param>
    /// <param name="read">Computes the current code from the open vault, or null once what went wrong was reported; the item's own TOTP when null.</param>
    /// <param name="label">What a copy lands under: the field's name, or the item's TOTP.</param>
    internal EntryTotpRow(EntryDetailViewModel owner, TimeProvider clock, Action<Action> post, int digits, TimeSpan period, Func<string?>? read = null, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(post);

        _owner = owner;
        _clock = clock;
        _period = period;
        _read = read ?? owner.ReadTotpCode;
        _label = label ?? Resources.Strings.TOTP;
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
    internal string Countdown => Invariant($"{SecondsLeft} s");

    /// <summary>How much of the code's period is left, from 1 to 0, for its bar.</summary>
    internal double Left => _period.TotalSeconds <= 0 ? 0 : Math.Clamp(SecondsLeft / _period.TotalSeconds, 0, 1);

    /// <summary>The current code, in groups of three as a person reads it out, such as <c>482 913</c>; empty when it can't be computed.</summary>
    [ObservableProperty]
    internal partial string Code { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public string? Reveal() => _read();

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
        OnPropertyChanged(nameof(Left));

        if (step == _step)
        {
            return;
        }

        _step = step;
        Code = Grouped(_read());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies the current code, with the clipboard's clearing countdown.</summary>
    [RelayCommand]
    private async Task CopyAsync()
    {
        if (_read() is { } code)
        {
            await _owner.CopyCountedAsync(() => _owner.Clipboard.CopyAsync(code, _label)).ConfigureAwait(true);
        }
    }

    /// <summary>A code split in the middle, or in threes when long, as authenticator apps show one.</summary>
    internal static string Grouped(string? code) => code switch
    {
        null => string.Empty,
        { Length: 6 or 8 } => string.Concat(code.AsSpan(0, code.Length / 2), " ", code.AsSpan(code.Length / 2)),
        _ => code,
    };

    /// <inheritdoc/>
    public Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy) => _owner.CopyCountedAsync(clipboard, copy);
}
