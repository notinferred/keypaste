using System.ComponentModel;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>
/// The generator's window: a ready value, its strength and every setting. Apply puts it in the place the window names, and Copy copies it.
/// </summary>
/// <remarks>
/// The value lives in a <see cref="SecretField"/>, drawn from the generator straight into its buffer, and leaves it only
/// for the field of the form that keeps it, the generator history, the clearing clipboard, or the preview drawn on
/// screen. Its strength is KeePass's estimate of the value itself, the one Recommendations rates every password with, and for a
/// passphrase never more than its draw carries.
/// </remarks>
internal sealed partial class GeneratorWindowViewModel : ObservableObject, IRevealSource, IDisposable
{
    private readonly Generators _generators;
    private readonly ClipboardCountdown _clipboard;
    private readonly Func<SecretField, Task<KeepFailure?>> _keep;
    private readonly Action? _history;
    private readonly bool _replacesRules;
    private GeneratorUse? _use;
    private GeneratorOptions? _lastValid;
    private bool _disposed;

    private bool _copied;

    // A copy that waits for its keep ends with the value's being shown.
    private object? _reveal;

    // The last keep of the value shown, or null.
    private Keeping? _keeping;

    private sealed class Keeping
    {
        internal Task<bool> Ended { get; set; } = Task.FromResult(false);

        /// <summary>Whether the value left meanwhile, so losing it is said wherever the person is.</summary>
        internal bool HasLeft { get; set; }
    }

    /// <param name="generators">The window this is shown in.</param>
    /// <param name="clipboard">The clipboard that clears itself.</param>
    /// <param name="keep">Keeps a value used or copied in the generator history, and says what stopped it, or null once kept.</param>
    /// <param name="use">Where the value goes, or null for one that is only copied.</param>
    /// <param name="history">Opens the generator history in the window's place.</param>
    internal GeneratorWindowViewModel(Generators generators, ClipboardCountdown clipboard, Func<SecretField, Task<KeepFailure?>> keep, GeneratorUse? use = null, Action? history = null)
    {
        ArgumentNullException.ThrowIfNull(generators);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(keep);

        _generators = generators;
        _clipboard = clipboard;
        _keep = keep;
        _use = use;
        _history = history;
        _replacesRules = GeneratorViewModel.HoldsRules(use?.Replaced);
        Target = use?.Target;
        Place = use?.Place;
        IsAlone = use is null;
        Page = use?.Page;
        IsOverApp = use is not { FromCard: true } and not { Page: not null };
        Generator = new GeneratorViewModel { WhyNot = Page is null ? null : Page.Limits.WhyNot };
        Value = new SecretField(clipboard);
        Start(use, Target is { IsGenerated: true });
        Generator.PropertyChanged += OnOptionsChanged;
        clipboard.PropertyChanged += OnClipboardChanged;

        if (Target is { IsGenerated: true, HasValue: true } holding)
        {
            Value.TakeFrom(holding);
            ValueMoved();
        }
        else
        {
            Regenerate();
        }

        Said = string.Join(' ', ((string?[])[Place is { } at ? $"{UseText.For(at.Name)}, {at.Detail}." : null, Generator.UseWords ? Strings.PassphraseReady : Strings.PasswordReady]).OfType<string>());
    }

    private void Start(GeneratorUse? use, bool holdsGenerated)
    {
        if (!holdsGenerated && _generators.Preferences?.Current.Generator is { } options)
        {
            Generator.TakeOptions(options);
        }
        else if (use?.Choices is { } choices)
        {
            // One form can serve several items in turn, so only a value it generated brings an item's rules along.
            Generator.TakeChoicesFrom(choices, withRules: holdsGenerated);
        }

        var forDatabase = !holdsGenerated && use is { Database: true };

        // The device's separator was chosen for other passwords; one saved on the item stays, as its own choice.
        if (forDatabase)
        {
            Generator.LeaveOutOtherSeparatorForDatabase();
        }

        if (use?.Saved is { } recipe)
        {
            // A passphrase has no rules of its own, so the item's come first and are there again once Password is chosen.
            if (use.Replaced is { } remembered)
            {
                Generator.TakeRecipe(remembered);
            }

            Generator.TakeRecipe(recipe);
        }
        else if (forDatabase)
        {
            Generator.UseWords = false;
            Generator.LeaveOutSymbolsForDatabase();
            // A symbols-only device recipe leaves no alphabet once the database rule applies.
            if (Generator.Recipe is null)
            {
                Generator.TakeRecipe(SecretRecipe.For(PasswordRecipe.Default));
                Generator.LeaveOutSymbolsForDatabase();
            }
        }
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public bool ChangesByHand => true;

    internal GeneratorViewModel Generator { get; }

    internal SecretField Value { get; }

    /// <summary>Whether there is a value on screen; the settings may have refused to make one.</summary>
    internal bool HasValue => Value.HasValue;

    /// <summary>The form's field the window was opened at, or null where there is none.</summary>
    internal SecretField? Target { get; }

    /// <summary>Where the value goes, or null with nothing to fill.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlace), nameof(Detail))]
    internal partial GeneratorPlace? Place { get; private set; }

    internal bool HasPlace => Place is not null;

    /// <summary>The line under the title: what the value is there, or which vault keeps one with no place of its own.</summary>
    internal string? Detail => Place?.Detail ?? (KeptIn is { } vault ? UseText.UsedValuesAreKeptIn(vault) : null);

    /// <summary>Whether Apply hands the value over; with nothing to fill, it is only copied.</summary>
    internal bool Uses => _use is not null;

    /// <summary>What closing without the value is called.</summary>
    internal string CloseWord => Uses ? Strings.Cancel : Strings.Close;

    /// <summary>Whether it was opened with no place to fill, which it stays; one whose place has gone isn't it.</summary>
    internal bool IsAlone { get; }

    /// <summary>Whether the app asked, so its window waits behind this one.</summary>
    internal bool IsOverApp { get; }

    /// <summary>Whether what is pressed now may have been meant for what the person was in before.</summary>
    internal bool IsSettling => _generators.IsSettling;

    /// <summary>The page that waits for the value, so the window stands over its browser, or null.</summary>
    internal PageGenerator? Page { get; }

    /// <summary>The place that lost the window to this one, where nothing was filled, or null.</summary>
    internal string? Earlier { get; init; }

    /// <summary>Gives the keyboard back to whoever asked, once the window has closed.</summary>
    internal Action? Closed { get; init; }

    internal bool OffersHistory => _history is not null;

    /// <summary>
    /// What the foot says in place of the strength: why there is no value, that it wasn't kept, that it was copied, what became of its place, that applying a
    /// passphrase replaces the item's saved rules, or that a page lost the window to this one.
    /// </summary>
    internal string? Note => Problem
        ?? (_copied && _clipboard.Message is { } copied ? string.Join(". ", ((string?[])[copied, _clipboard.Countdown]).OfType<string>()) : null)
        ?? _lost
        ?? (_replacesRules && Uses && Generator.UseWords ? Strings.ReplacesSavedRules : null)
        ?? (Earlier is { } earlier ? UseText.NothingFilledOn(earlier) : null);

    /// <summary>What the value is called.</summary>
    internal string ValueName => Generator.UseWords ? Strings.GeneratedPassphraseName : Strings.GeneratedValueName;

    /// <summary>What the value is called after "Reveal" or "Hide".</summary>
    internal string ValueObject => Generator.UseWords ? Strings.ThePassphraseAsAnObject : Strings.ThePasswordAsAnObject;

    internal bool HasNote => Note is not null;

    /// <summary>The vault whose history keeps a value with no place of its own, where several are open.</summary>
    internal string? KeptIn { get; init; }

    /// <summary>What stopped a value from being made or kept, or null.</summary>
    internal string? Problem => Generator.Error ?? KeepProblem;

    internal bool HasProblem => Problem is not null;

    /// <summary>What a screen reader is told: where the value goes as the window opens, a new value, then the foot's note without its running count.</summary>
    [ObservableProperty]
    internal partial string? Said { get; private set; }

    // What became of the place, once it has gone.
    private string? _lost;

    /// <summary>The place has gone, such as an agent's request that ended: the value stays, to copy.</summary>
    /// <param name="name">What has gone.</param>
    /// <param name="why">What became of it.</param>
    internal void LosePlace(string name, string why)
    {
        if (_disposed || _use is null)
        {
            return;
        }

        _use = null;
        Place = null;
        Said = _lost = $"{name} {why}";
        OnPropertyChanged(nameof(Uses));
        OnPropertyChanged(nameof(CloseWord));
        TellNoteMoved();
        UseCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The estimate of the value on screen, or null while there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Strength), nameof(StrengthTip))]
    internal partial uint? StrengthBits { get; private set; }

    /// <summary>How strong the value on screen is, in one word.</summary>
    internal string Strength => (StrengthBits is { } bits ? PasswordStrength.LevelOf(bits) : (PasswordStrengthLevel?)null) switch
    {
        null => string.Empty,
        PasswordStrengthLevel.Strong => Strings.StrengthStrong,
        PasswordStrengthLevel.Good => Strings.StrengthGood,
        _ => Strings.StrengthWeak,
    };

    /// <summary>The word whose room the foot keeps while a long value has no strength yet, so nothing beside it moves; it is never drawn.</summary>
    [ObservableProperty]
    internal partial string StrengthRoom { get; private set; } = string.Empty;

    /// <summary>The estimate in bits, said of the value rather than of the settings.</summary>
    internal string StrengthTip => StrengthBits is { } bits
        ? UseText.BitsOnThisValue(bits)
        : string.Empty;

    /// <summary>What a passphrase's lines end after, so no word is cut in two, or null for a password, whose lines are full.</summary>
    internal char? BreaksAfter { get; private set; }

    /// <inheritdoc/>
    public int MaskedLength => Value.MaskedLength;

    /// <inheritdoc/>
    public string? Reveal()
    {
        if (_disposed || !Value.HasValue)
        {
            return null;
        }

        _reveal ??= new object();
        return Value.Compose();
    }

    /// <inheritdoc/>
    public void Conceal() => _reveal = null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Generator.PropertyChanged -= OnOptionsChanged;
        _clipboard.PropertyChanged -= OnClipboardChanged;
        Value.Dispose();
        StrengthBits = null;
        if (_lastValid is { } options)
        {
            _generators.Preferences?.KeepGenerator(options);
        }

        _use?.Dropped?.Invoke();
    }

    private void OnOptionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Each actual setting invalidates Error once.
        if (e.PropertyName != nameof(GeneratorViewModel.Error))
        {
            return;
        }

        // A page's rules are its own, so what is changed from them is no choice for the next password.
        if (Page?.Limits.Start is null && _generators.Preferences is { } preferences && Generator.Choices is { } recipe)
        {
            _lastValid = (_lastValid ?? preferences.Current.Generator ?? GeneratorOptions.Default).WithRecipe(recipe);
        }

        Regenerate();
    }

    // Settings the generator refuses leave nothing to hand over, so no value made with earlier ones stays usable.
    private bool CanGenerate() => Generator.Error is null;

    private void Regenerate()
    {
        if (_disposed)
        {
            return;
        }

        if (Generator.Recipe is { } recipe)
        {
            Value.Generate(recipe);
        }
        else
        {
            Value.Clear();
        }

        ValueMoved();
    }

    private void ValueMoved()
    {
        _copied = false;
        _keeping = null;
        KeepProblem = null;
        Estimate();
        BreaksAfter = Generator is { UseWords: true, Separator: [var separator] } ? separator : null;
        OnPropertyChanged(nameof(MaskedLength));
        OnPropertyChanged(nameof(BreaksAfter));
        OnPropertyChanged(nameof(ValueName));
        OnPropertyChanged(nameof(ValueObject));
        TellNote();
        Changed?.Invoke(this, EventArgs.Empty);
        MakeAnotherCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        UseCommand.NotifyCanExecuteChanged();
    }

    // KeePass's estimate takes up to half a second for a long value, so only one this short is estimated as the slider moves.
    private const int _estimatedAtOnce = 64;

    // The value a long estimate is of, by a mark of its own.
    private object _estimated = new();

    private bool _isEstimating;

    private void Estimate()
    {
        _estimated = new object();

        if (Value.MaskedLength <= _estimatedAtOnce)
        {
            StrengthBits = Value.EstimateBits();
        }
        else
        {
            StrengthRoom = Strength.Length > 0 ? Strength : StrengthRoom;
            StrengthBits = null;

            if (!_isEstimating)
            {
                _ = EstimateLongAsync();
            }
        }
    }

    // One at a time off the window's thread, each of the value then on screen, until the value it was of is still there.
    private async Task EstimateLongAsync()
    {
        _isEstimating = true;

        try
        {
            while (!_disposed && Value.MaskedLength > _estimatedAtOnce)
            {
                var estimated = _estimated;
                using var copy = Value.Copied();
                var bits = await Task.Run(() => PasswordStrength.EstimateBits(copy.Value)).ConfigureAwait(true);

                if (!_disposed && ReferenceEquals(estimated, _estimated))
                {
                    StrengthBits = Value.Rated(bits);
                    return;
                }
            }
        }
        finally
        {
            _isEstimating = false;
        }
    }

    private void OnClipboardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_copied)
        {
            TellNoteMoved();
        }
    }

    private void TellNoteMoved()
    {
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
    }

    private void TellNote()
    {
        TellNoteMoved();
        OnPropertyChanged(nameof(HasProblem));

        if (Problem is not null || _copied)
        {
            Said = Problem ?? _clipboard.Message;
        }
    }

    /// <summary>What stopped the value from being kept in the generator history, or null.</summary>
    [ObservableProperty]
    internal partial string? KeepProblem { get; private set; }

    // Each value is kept once however often it leaves: a press while it is being kept, or after, shares that keep, and one that failed is tried again.
    private Keeping Keep()
    {
        if (_keeping is not { } current || current.Ended is { IsCompleted: true } and not { IsCompletedSuccessfully: true, Result: true })
        {
            _keeping = current = new Keeping { HasLeft = _keeping is { HasLeft: true } };
            current.Ended = KeepAsync(current);
        }

        return current;
    }

    // Refused as it was asked, by a vault that locked an instant ago, so nothing may leave that nobody would keep.
    private static bool WasRefused(Keeping keeping) => keeping.Ended is { IsCompletedSuccessfully: true, Result: false };

    // The value's bytes are copied before this first waits, so the window can clear its own at once.
    private async Task<bool> KeepAsync(Keeping keeping)
    {
        var failure = await _keep(Value).ConfigureAwait(true);

        if (_disposed || !ReferenceEquals(keeping, _keeping))
        {
            if (failure is not null && keeping.HasLeft)
            {
                _generators.SayNotKept(failure);
            }

            return failure is null;
        }

        KeepProblem = failure is null || keeping.HasLeft ? failure?.Problem : $"{failure.Problem} {Strings.GeneratedValueNotGiven}";
        TellNote();
        return failure is null;
    }

    /// <summary>
    /// Copies the value through the clearing clipboard, and keeps it in the generator history, since a copied value may be used anywhere: at once, but only once it is
    /// kept while a page or an agent's request waits for it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGenerate), AllowConcurrentExecutions = true)]
    private async Task CopyAsync()
    {
        if (_disposed || !Value.HasValue)
        {
            return;
        }

        var waits = _use is { WaitsForKeep: true };
        var reveal = _reveal;
        var keeping = Keep();

        // The person can hide the value, change it or close the window while the vault saves.
        if (waits && (!await keeping.Ended.ConfigureAwait(true) || _disposed || !ReferenceEquals(keeping, _keeping) || (reveal is not null && !ReferenceEquals(reveal, _reveal))))
        {
            return;
        }

        if (WasRefused(keeping))
        {
            return;
        }

        keeping.HasLeft = true;
        await _clipboard.CopyAsync(Value.Compose(), ValueName).ConfigureAwait(true);

        if (!_disposed && ReferenceEquals(keeping, _keeping))
        {
            _copied = true;
            TellNote();
        }

        await keeping.Ended.ConfigureAwait(true);
    }

    private bool CanUse() => _use is not null && CanGenerate();

    /// <summary>Hands the value to its place with the settings it was made by, keeps it and closes; a page or an agent's request gets it only once it is kept.</summary>
    [RelayCommand(CanExecute = nameof(CanUse))]
    private async Task UseAsync()
    {
        if (_disposed || _generators.IsSettling || !Value.HasValue || _use is not { } use)
        {
            return;
        }

        var keeping = Keep();

        // The place can go, and the value change, while the vault saves.
        if (use.WaitsForKeep && (!await keeping.Ended.ConfigureAwait(true) || _disposed || !ReferenceEquals(keeping, _keeping) || !ReferenceEquals(use, _use)))
        {
            return;
        }

        if (WasRefused(keeping))
        {
            return;
        }

        keeping.HasLeft = true;
        use.Choices?.TakeChoicesFrom(Generator, withRules: true);

        if (!use.Apply(Value))
        {
            LosePlace(use.Place.Name, Strings.PlaceChanged);
            return;
        }

        // A page takes the value as it next asks, and says by its end whether it did.
        if (use.Page is { } page && await page.Ended.ConfigureAwait(true) != PageGeneratorEnd.Given)
        {
            return;
        }

        _use = null;
        Cancel();
        await keeping.Ended.ConfigureAwait(true);
    }

    /// <summary>New value: another one, with the same settings.</summary>
    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private void MakeAnother()
    {
        Regenerate();
        Said = null;
        Said = Generator.UseWords ? Strings.NewPassphraseReady : Strings.NewPasswordReady;
    }

    [RelayCommand]
    private void OpenHistory() => _history?.Invoke();

    [RelayCommand]
    private void Cancel() => _generators.Close(this);
}
