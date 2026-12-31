using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// A one-time code in the entry pane, the item's own or a field typed One-time code: its current code, shown, with the time left on it as a
/// ring, and a way to copy it, which a click on its row runs too (DESIGN, Field types: One-time code shows its current code and hides its setup key).
/// </summary>
/// <remarks>
/// <para>
/// <b>The seed is never a property of this object.</b> The code is computed from the open vault once per period, and the spec holding the
/// seed is zeroed before that returns. The countdown is worked out from the period alone, so the other ticks read nothing from the vault.
/// </para>
/// <para>
/// The code shows: it is what the person types into a site, and it is good only until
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
    private readonly CopySource? _fieldSource;
    private long _step;
    private bool _disposed;

    /// <param name="owner">The pane.</param>
    /// <param name="clock">The clock codes are computed at.</param>
    /// <param name="post">Runs a tick on the window's thread.</param>
    /// <param name="digits">How many digits a code has.</param>
    /// <param name="period">How long a code lasts.</param>
    /// <param name="read">Computes the current code from the open vault, or null once what went wrong was reported; the item's own TOTP when null.</param>
    /// <param name="label">What a copy lands under: the field's name, or the item's TOTP.</param>
    /// <param name="fieldSource">The named field's copy marker, or null for the item's own code.</param>
    internal EntryTotpRow(
        EntryDetailViewModel owner,
        TimeProvider clock,
        Action<Action> post,
        int digits,
        TimeSpan period,
        Func<string?>? read = null,
        string? label = null,
        CopySource? fieldSource = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(post);

        _owner = owner;
        _clock = clock;
        _period = period;
        IsItemsOwn = read is null;
        AgentsGet = IsItemsOwn ? owner.AgentsGetLine(Model.CredentialFields.Totp, Model.FieldType.OneTimeCode, null) : null;
        _read = read ?? owner.ReadTotpCode;
        _label = label ?? Resources.Strings.TOTP;
        _fieldSource = fieldSource;
        MaskedLength = digits;
        CopyCommand = EntryDetailViewModel.CreateCopyCommand(CopyAsync);

        Tick();
        _timer = clock.CreateTimer(_ => post(Tick), null, _tick, _tick);
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public int MaskedLength { get; }

    /// <summary>What a copy lands under and the row is read by: the field's name, or the item's TOTP.</summary>
    internal string Label => _label;

    /// <summary>Whether it is the item's own one-time code, which the copy shortcut copies, rather than a field's.</summary>
    internal bool IsItemsOwn { get; }

    /// <summary>The copy button's tip: the shortcut for the item's own code, else what any field's copy says.</summary>
    internal string CopyTip => IsItemsOwn ? Platform.ShortcutText.CopyOneTimeCode : Resources.Strings.CopyTheValueTheClipboardClearsItself;

    /// <summary>
    /// For the item's own code, what a loosened rule lets agents get, its setup key, said under its row; null while they get only the current
    /// code, which goes unsaid. A field's row says it as every Special type's row does.
    /// </summary>
    internal string? AgentsGet { get; }

    /// <summary>Whole seconds until the next code, read from the clock rather than counted down.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Countdown))]
    internal partial int SecondsLeft { get; private set; }

    /// <summary>The time left in words, as the ring is read and its tip says.</summary>
    internal string Countdown => UseText.NextCodeIn(UseText.SecondsShort(SecondsLeft));

    /// <summary>How much of the code's period is left, from 1 to 0, for its ring.</summary>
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

    /// <summary>Stops the countdown and lets go of the last code.</summary>
    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        Code = string.Empty;
    }

    private void Tick()
    {
        // The timer's last tick can still be waiting for the window's thread.
        if (_disposed)
        {
            return;
        }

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
    internal AsyncRelayCommand<Action<bool>> CopyCommand { get; }

    private Task<bool> CopyAsync() => _read() is { } code
        ? _owner.CopyCountedAsync(() => _owner.Clipboard.CopyAsync(code, _label, CopySource))
        : Task.FromResult(false);

    /// <summary>A code split in the middle, or in threes when long, as authenticator apps show one.</summary>
    internal static string Grouped(string? code) => code switch
    {
        null => string.Empty,
        { Length: 6 or 8 } => string.Concat(code.AsSpan(0, code.Length / 2), " ", code.AsSpan(code.Length / 2)),
        _ => code,
    };

    /// <inheritdoc/>
    public CopySource CopySource => _fieldSource ?? _owner.CodeField.CopySource;

    /// <inheritdoc/>
    public Task<bool> CopyCountedAsync(Func<Task<bool>> copy) => _owner.CopyCountedAsync(copy);
}
