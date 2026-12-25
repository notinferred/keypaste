using System.ComponentModel;
using Keypaste.Core;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>
/// The generator's popover: a ready value and Apply, which puts it in the field the popover opened at, or Copy when opened on its
/// own. Its settings open on request: length and characters first, then More, with its strength, passphrases and the rest.
/// </summary>
/// <remarks>
/// The value lives in a <see cref="SecretField"/>, drawn from the generator straight into its buffer, and leaves it only
/// for the field of the form that keeps it, the generator history, the clearing clipboard, or the preview drawn on
/// screen. Its strength is KeePass's estimate of the value itself, the one Recommendations rates every password with, and for a
/// passphrase never more than its draw carries.
/// </remarks>
internal sealed partial class GeneratorPopoverViewModel : ObservableObject, IRevealSource, IDisposable
{

    // The bar is full at this many bits, which a default 20-character password clears.
    private const double _fullBarBits = 128;

    private readonly DesktopPreferences? _preferences;
    private GeneratorOptions? _lastValid;
    private readonly ClipboardCountdown _clipboard;
    private readonly Action _close;
    private readonly GeneratorViewModel? _choices;
    private readonly Action<SecretField>? _use;
    private readonly Action? _history;
    private readonly bool _replacesRules;
    private readonly Func<SecretField, Task<string?>> _keep;
    private bool _disposed;

    // Whether the value on screen is in the generator history already, so copying it again keeps no second entry.
    private bool _kept;

    // Counts the values shown, so a keep that ends after the value changed neither marks nor lets out the new one.
    private int _shown;

    // A copy started while visible expires if the value is hidden before the history save finishes.
    private object? _reveal;

    // The keep under way for the value shown, or null.
    private Task<bool>? _keeping;

    /// <summary>Generate password…, on its own: a value to copy, kept in the generator history when copied.</summary>
    /// <param name="clipboard">The clipboard that clears itself.</param>
    /// <param name="keep">Keeps a value in the generator history, and says what stopped it, or null once kept.</param>
    /// <param name="close">Closes the popover.</param>
    /// <param name="preferences">This device's generator options.</param>
    /// <param name="history">Opens the generator history in the popover's place.</param>
    internal GeneratorPopoverViewModel(ClipboardCountdown clipboard, Func<SecretField, Task<string?>> keep, Action close, DesktopPreferences? preferences = null, Action? history = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(keep);
        ArgumentNullException.ThrowIfNull(close);

        _clipboard = clipboard;
        _keep = keep;
        _close = close;
        _preferences = preferences;
        _history = history;
        Generator = new GeneratorViewModel();
        if (preferences?.Current.Generator is { } options)
        {
            Generator.TakeOptions(options);
        }

        Value = new SecretField(clipboard);
        Generator.PropertyChanged += OnOptionsChanged;
        Regenerate();
    }

    /// <summary>The popover a form's field opens: its own value drawn by a copy of the form's settings, which Apply hands to the field with those settings and Close leaves.</summary>
    /// <param name="clipboard">The clipboard that clears itself.</param>
    /// <param name="choices">The form's settings, which the popover starts from and Apply sets to its own.</param>
    /// <param name="target">The form's field, which stays the form's: a generated value it holds is the one the popover starts with.</param>
    /// <param name="keep">Keeps a value used or copied in the generator history, and says what stopped it, or null once kept.</param>
    /// <param name="use">Puts the value in the form's field.</param>
    /// <param name="close">Closes the popover.</param>
    /// <param name="preferences">This device's generator options.</param>
    /// <param name="saved">The item's or the field's own settings, which replace the other choices in just that mode.</param>
    /// <param name="database">Whether a new password must start without URL punctuation.</param>
    /// <param name="replaced">What the item remembers and Save replaces with the settings applied here, or null where Save leaves it.</param>
    internal GeneratorPopoverViewModel(
        ClipboardCountdown clipboard,
        GeneratorViewModel choices,
        SecretField target,
        Func<SecretField, Task<string?>> keep,
        Action<SecretField> use,
        Action close,
        DesktopPreferences? preferences = null,
        SecretRecipe? saved = null,
        bool database = false,
        SecretRecipe? replaced = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(keep);
        ArgumentNullException.ThrowIfNull(use);
        ArgumentNullException.ThrowIfNull(close);

        _clipboard = clipboard;
        _keep = keep;
        _close = close;
        _choices = choices;
        _use = use;
        Target = target;
        _replacesRules = GeneratorViewModel.HoldsRules(replaced);
        _preferences = preferences;
        Generator = new GeneratorViewModel();
        if (!target.IsGenerated && preferences?.Current.Generator is { } options)
        {
            Generator.TakeOptions(options);
        }
        else
        {
            // One form can serve several items in turn, so only a value it generated brings an item's rules along.
            Generator.TakeChoicesFrom(choices, withRules: target.IsGenerated);
        }

        // The device's separator was chosen for other passwords; one saved on the item stays, as its own choice.
        if (!target.IsGenerated && database)
        {
            Generator.LeaveOutOtherSeparatorForDatabase();
        }

        if (saved is { } recipe)
        {
            // A passphrase has no rules of its own, so the item's come first and are there again once Password is chosen.
            if (replaced is { } remembered)
            {
                Generator.TakeRecipe(remembered);
            }

            Generator.TakeRecipe(recipe);
        }
        else if (!target.IsGenerated && database)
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

        Value = new SecretField(clipboard);
        Generator.PropertyChanged += OnOptionsChanged;

        if (target is { IsGenerated: true, HasValue: true })
        {
            Value.TakeFrom(target);
            ValueMoved();
        }
        else
        {
            Regenerate();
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

    /// <summary>What a passphrase on screen has between its words, where its lines end, or null for a password.</summary>
    internal char? BreaksAfter => Value.IsPassphrase && Generator.Separator is [var separator] ? separator : null;

    /// <summary>The form's field the popover was opened at, or null on its own.</summary>
    internal SecretField? Target { get; }

    /// <summary>Whether Apply hands the value to a form's field; on its own, the popover copies it instead.</summary>
    internal bool Uses => _use is not null;

    /// <summary>Whether the popover stands alone, so Copy is its action and the history is a step away.</summary>
    internal bool StandsAlone => !Uses;

    /// <summary>Whether the settings are open. A value the settings refuse opens them, since only they can put it right.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersMore), nameof(OffersHistory))]
    internal partial bool IsSettingsOpen { get; private set; }

    /// <summary>Whether every setting is open, with the strength; a passphrase has no shorter form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersMore))]
    internal partial bool IsMoreOpen { get; private set; }

    internal bool OffersMore => IsSettingsOpen && !IsMoreOpen;

    internal bool OffersHistory => _history is not null && !IsSettingsOpen;

    /// <summary>What the settings would change, for the value on screen.</summary>
    internal string SettingsLabel => Generator.UseWords ? Strings.ChangeWordsOrSeparator : Strings.ChangeLengthOrCharacters;

    /// <summary>That applying a passphrase replaces the item's saved rules, or null where it leaves them or there are none.</summary>
    internal string? RulesNote => _replacesRules && Generator.UseWords ? Strings.ReplacesSavedRules : null;

    /// <summary>The estimate of the value on screen, or null while there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStrength), nameof(Strength), nameof(Quality), nameof(StrengthCount), nameof(StrengthTip), nameof(StrengthShare), nameof(IsWeak), nameof(IsGood), nameof(IsStrong))]
    internal partial uint? StrengthBits { get; private set; }

    internal bool HasStrength => StrengthBits is not null;

    /// <summary>The strength said in full, under the meter.</summary>
    internal string Quality => StrengthBits is null ? string.Empty : UseText.PasswordQuality(Strength);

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
        Conceal();
        Value.Dispose();
        StrengthBits = null;
        if (_lastValid is { } options)
        {
            _preferences?.KeepGenerator(options);
        }
    }

    private void OnOptionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GeneratorViewModel.UseWords))
        {
            OnPropertyChanged(nameof(SettingsLabel));
            OnPropertyChanged(nameof(RulesNote));
        }

        // Each actual setting invalidates Error once.
        if (e.PropertyName != nameof(GeneratorViewModel.Error))
        {
            return;
        }

        if (_preferences is not null && Generator.Choices is { } recipe)
        {
            _lastValid = (_lastValid ?? _preferences.Current.Generator ?? GeneratorOptions.Default).WithRecipe(recipe);
        }

        Regenerate();
    }

    // Settings the generator refuses leave nothing to hand over, so no value made with earlier ones stays usable.
    private bool CanGenerate() => Generator.Error is null;

    [RelayCommand(CanExecute = nameof(CanGenerate))]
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
            if (!IsSettingsOpen)
            {
                OpenSettings();
            }
        }

        ValueMoved();
    }

    private void ValueMoved()
    {
        Conceal();
        _kept = false;
        _keeping = null;
        _shown++;
        KeepProblem = null;
        StrengthBits = Value.EstimateBits();
        OnPropertyChanged(nameof(MaskedLength));
        OnPropertyChanged(nameof(BreaksAfter));
        Changed?.Invoke(this, EventArgs.Empty);
        RegenerateCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        UseCommand.NotifyCanExecuteChanged();
    }

    /// <summary>What stopped the value from being kept in the generator history, or null; nothing leaves the popover until it is kept.</summary>
    [ObservableProperty]
    internal partial string? KeepProblem { get; private set; }

    // A value leaves the popover only once the history holds it, and is kept once however often it leaves.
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
    }

    private bool CanUse() => _use is not null && CanGenerate();

    /// <summary>Keeps the value, then puts it in the form's field with the settings it was made by, and closes.</summary>
    [RelayCommand(CanExecute = nameof(CanUse))]
    private async Task UseAsync()
    {
        if (_disposed || _use is null || !Value.HasValue || !await KeepAsync().ConfigureAwait(true))
        {
            return;
        }

        _choices?.TakeChoicesFrom(Generator, withRules: true);
        _use(Value);
        _close();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        IsMoreOpen = Generator.UseWords;
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void OpenMore()
    {
        IsMoreOpen = true;
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void OpenHistory() => _history?.Invoke();

    [RelayCommand]
    private void Cancel() => _close();
}
