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
    // The bar is full at this many bits, which a default 20-character password clears.
    private const double _fullBarBits = 128;

    private readonly Generators _generators;
    private readonly ClipboardCountdown _clipboard;
    private readonly Func<SecretField, Task<string?>> _keep;
    private readonly Action? _history;
    private readonly bool _replacesRules;
    private GeneratorUse? _use;
    private GeneratorOptions? _lastValid;
    private bool _disposed;

    // Whether the value on screen is in the generator history already, so copying it again keeps no second entry.
    private bool _kept;

    private bool _copied;

    // Counts the values shown, so a keep that ends after the value changed neither marks nor lets out the new one.
    private int _shown;

    // A copy started while visible expires if the value is hidden before the history save finishes.
    private object? _reveal;

    // The keep under way for the value shown, or null.
    private Task<bool>? _keeping;

    /// <param name="generators">The window this is shown in.</param>
    /// <param name="clipboard">The clipboard that clears itself.</param>
    /// <param name="keep">Keeps a value used or copied in the generator history, and says what stopped it, or null once kept.</param>
    /// <param name="use">Where the value goes, or null for one that is only copied.</param>
    /// <param name="history">Opens the generator history in the window's place.</param>
    internal GeneratorWindowViewModel(Generators generators, ClipboardCountdown clipboard, Func<SecretField, Task<string?>> keep, GeneratorUse? use = null, Action? history = null)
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

        Said = string.Join(' ', ((string?[])[Place is { } at ? $"{UseText.For(at.Name)}, {at.Detail}." : null, Strings.PasswordReady]).OfType<string>());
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
    [NotifyPropertyChangedFor(nameof(HasPlace))]
    internal partial GeneratorPlace? Place { get; private set; }

    internal bool HasPlace => Place is not null;

    /// <summary>Whether Apply hands the value over; with nothing to fill, it is only copied.</summary>
    internal bool Uses => _use is not null;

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

    /// <summary>What the foot says: why there is no value, why it wasn't kept, that it was copied, that applying a passphrase replaces the item's saved rules, that a page lost the window to this one, or which vault keeps it.</summary>
    internal string? Note => Problem
        ?? (_copied && _clipboard.Message is { } copied ? string.Join(". ", ((string?[])[copied, _clipboard.Countdown]).OfType<string>()) : null)
        ?? (_replacesRules && Uses && Generator.UseWords ? Strings.ReplacesSavedRules : null)
        ?? (Earlier is { } earlier ? UseText.NothingFilledOn(earlier) : null)
        ?? (KeptIn is { } vault ? UseText.UsedValuesAreKeptIn(vault) : null);

    /// <summary>The vault whose history keeps a value with no place of its own, where several are open.</summary>
    internal string? KeptIn { get; init; }

    /// <summary>What stopped a value from being made or kept, or null.</summary>
    internal string? Problem => Generator.Error ?? KeepProblem;

    internal bool HasProblem => Problem is not null;

    /// <summary>What a screen reader is told: where the value goes as the window opens, a new value, then the foot's note without its running count.</summary>
    [ObservableProperty]
    internal partial string? Said { get; private set; }

    /// <summary>The place has gone, such as an agent's request that ended: the value stays, to copy.</summary>
    /// <param name="name">What has gone.</param>
    /// <param name="why">What became of it.</param>
    /// <param name="isMachineName">Whether the name is a key's.</param>
    internal void LosePlace(string name, string why, bool isMachineName = false)
    {
        if (_disposed || _use is null)
        {
            return;
        }

        _use = null;
        Place = new GeneratorPlace("alert-triangle", name, why, isMachineName) { Lead = string.Empty, IsSite = Page is not null };
        Said = $"{name} {why}";
        OnPropertyChanged(nameof(Uses));
        OnPropertyChanged(nameof(Note));
        UseCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The estimate of the value on screen, or null while there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStrength), nameof(Strength), nameof(StrengthCount), nameof(StrengthTip), nameof(StrengthShare), nameof(IsWeak), nameof(IsGood), nameof(IsStrong))]
    internal partial uint? StrengthBits { get; private set; }

    internal bool HasStrength => StrengthBits is not null;

    /// <summary>The estimate in bits, beside the meter that says what it is of.</summary>
    internal string StrengthCount => StrengthBits is { } bits ? UseText.Bits(bits) : string.Empty;

    /// <summary>How strong the value on screen is, in one word.</summary>
    internal string Strength => Level switch
    {
        null => string.Empty,
        PasswordStrengthLevel.Strong => Strings.StrengthStrong,
        PasswordStrengthLevel.Good => Strings.StrengthGood,
        _ => Strings.StrengthWeak,
    };

    // Core's one rule, which Recommendations' weak line and the command line share.
    private PasswordStrengthLevel? Level => StrengthBits is { } bits ? PasswordStrength.LevelOf(bits) : null;

    /// <summary>The estimate in bits, said of the value rather than of the settings.</summary>
    internal string StrengthTip => StrengthBits is { } bits
        ? UseText.BitsOnThisValue(bits)
        : string.Empty;

    /// <summary>How much of the meter is filled, from 0 to 1.</summary>
    internal double StrengthShare => Math.Min(1, (StrengthBits ?? 0) / _fullBarBits);

    internal bool IsWeak => Level == PasswordStrengthLevel.Weak;

    internal bool IsGood => Level == PasswordStrengthLevel.Good;

    internal bool IsStrong => Level == PasswordStrengthLevel.Strong;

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
        Conceal();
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
        Conceal();
        _kept = false;
        _copied = false;
        _keeping = null;
        _shown++;
        KeepProblem = null;
        StrengthBits = Value.EstimateBits();
        OnPropertyChanged(nameof(MaskedLength));
        TellNote();
        Changed?.Invoke(this, EventArgs.Empty);
        MakeAnotherCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        UseCommand.NotifyCanExecuteChanged();
    }

    private void OnClipboardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_copied)
        {
            OnPropertyChanged(nameof(Note));
        }
    }

    private void TellNote()
    {
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasProblem));

        if (Problem is not null || _copied)
        {
            Said = Problem ?? _clipboard.Message;
        }
    }

    /// <summary>What stopped the value from being kept in the generator history, or null; nothing leaves the window until it is kept.</summary>
    [ObservableProperty]
    internal partial string? KeepProblem { get; private set; }

    // A value leaves the window only once the history holds it, and is kept once however often it leaves.
    private Task<bool> KeepAsync()
    {
        if (_kept)
        {
            return Task.FromResult(true);
        }

        // Copy and Use pressed while one keep is saving share it, so the history holds the value once.
        if (_keeping is null || _keeping.IsCompleted)
        {
            _keeping = KeepOnceAsync();
        }

        return _keeping;
    }

    private async Task<bool> KeepOnceAsync()
    {
        var shown = _shown;
        var problem = await _keep(Value).ConfigureAwait(true);

        if (shown != _shown)
        {
            return false;
        }

        KeepProblem = problem;
        _kept = problem is null;
        TellNote();
        return _kept && !_disposed;
    }

    /// <summary>Copies the value through the clearing clipboard, first keeping it in the generator history, since a copied value may be used anywhere.</summary>
    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task CopyAsync()
    {
        var reveal = _reveal;
        var shown = _shown;
        if (_disposed || !Value.HasValue || !await KeepAsync().ConfigureAwait(true) ||
            _disposed || shown != _shown || (reveal is not null && !ReferenceEquals(reveal, _reveal)))
        {
            return;
        }

        await _clipboard.CopyAsync(Value.Compose(), Strings.GeneratedValueName).ConfigureAwait(true);

        if (!_disposed && shown == _shown)
        {
            _copied = true;
            TellNote();
        }
    }

    private bool CanUse() => _use is not null && CanGenerate();

    /// <summary>Keeps the value, then hands it to its place with the settings it was made by, and closes.</summary>
    [RelayCommand(CanExecute = nameof(CanUse))]
    private async Task UseAsync()
    {
        if (_disposed || _generators.IsSettling || !Value.HasValue || !await KeepAsync().ConfigureAwait(true) || _use is not { } use)
        {
            return;
        }

        // Keeping the value saves the vault, and another change can arrive meanwhile, so the place is looked at again here.
        use.Choices?.TakeChoicesFrom(Generator, withRules: true);

        if (!use.Apply(Value))
        {
            LosePlace(use.Place.Name, Strings.PlaceChanged, use.Place.IsMachineName);
            return;
        }

        // A page takes the value as it next asks, and says by its end whether it did.
        if (use.Page is { } page && await page.Ended.ConfigureAwait(true) != PageGeneratorEnd.Given)
        {
            return;
        }

        _use = null;
        Cancel();
    }

    /// <summary>New value: another one, with the same settings.</summary>
    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private void MakeAnother()
    {
        Regenerate();
        Said = null;
        Said = Strings.NewPasswordReady;
    }

    [RelayCommand]
    private void OpenHistory() => _history?.Invoke();

    [RelayCommand]
    private void Cancel() => _generators.Close(this);
}
