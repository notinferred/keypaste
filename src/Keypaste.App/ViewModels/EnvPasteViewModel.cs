using Keypaste.App.Clipboard;
using Keypaste.App.Resources;
using Keypaste.App.Session;
using Keypaste.Core;

namespace Keypaste.App.ViewModels;

/// <summary>
/// The last row of a stage's variables: type <c>NAME=value</c> or paste a whole <c>.env</c>, see what saving would do,
/// by name only, then save it.
/// </summary>
/// <remarks>
/// <para>
/// <b>A value never sits in a control that publishes text (T-22).</b> What is typed goes into a
/// <see cref="SecretBuffer"/> through <see cref="Controls.MaskedInput"/>, which draws only the name before the first
/// <c>=</c> and dots for the rest, and a paste is read from the clipboard straight into a buffer and never drawn at all.
/// </para>
/// <para>
/// <b>Planning and writing are core's.</b> <see cref="EnvImport.PlanText"/> judges each line and puts every new key on
/// the stage's home item, so no item is asked for and <c>keypaste env set</c> agrees. Saving plans again against the vault
/// as it is then and writes only when that plan says what the preview showed.
/// </para>
/// </remarks>
internal sealed partial class EnvPasteViewModel : ObservableObject, ISubmittingSink, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly string _project;
    private readonly Func<string> _stage;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Action _saved;
    private readonly SecretBuffer _line = new();

    private SecretBuffer? _pending;
    private IReadOnlyList<EnvPasteRow> _shownRows = [];
    private bool _disposed;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="clipboard">Where a paste is read from.</param>
    /// <param name="project">The project, as the vault holds it.</param>
    /// <param name="stage">The stage the project shows, which a save goes to.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    /// <param name="saved">Reads the project again once a save went in.</param>
    internal EnvPasteViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        string project,
        Func<string> stage,
        Action<string?> report,
        Action<string?, ToastTone> announce,
        Action saved)
    {
        _session = session;
        _clipboard = clipboard;
        _project = project;
        _stage = stage;
        _report = report;
        _announce = announce;
        _saved = saved;

        ConfirmCommand = new RelayCommand(Confirm, () => CanSave);
        CancelCommand = new RelayCommand(Cancel, () => IsPreviewing);
        PasteCommand = new AsyncRelayCommand(PasteDotEnvAsync);
        FocusCommand = new RelayCommand(AskForFocus);
    }

    /// <summary>Add variable: gives the row the keyboard.</summary>
    internal RelayCommand FocusCommand { get; }

    /// <summary>How many characters the row holds, for its dots.</summary>
    internal int MaskedLength => _line.Length;

    /// <summary>
    /// What the row draws: a variable's name as typed while every character so far can be one, then once <c>=</c> is typed a dot
    /// for each character of the value; null, which draws only dots, as soon as a character no name holds comes before any <c>=</c>.
    /// </summary>
    /// <remarks>
    /// A name is upper-case letters, digits and <c>_</c>, starting with a letter (<see cref="EnvConvention.IsEnvNamedField"/>), so
    /// it is never a value typed in the wrong place; anything else typed is masked whole, and a value is never drawn (T-22).
    /// </remarks>
    internal string? Shown
    {
        get
        {
            var text = _line.Value;

            if (text.IsEmpty)
            {
                return null;
            }

            var equals = text.IndexOf('=');
            var name = equals < 0 ? text : text[..equals];

            if (name.IsEmpty || !EnvConvention.IsEnvNamedField(new string(name)))
            {
                return null;
            }

            return equals < 0 ? new string(name) : new string(name) + "=" + new string('•', text.Length - equals - 1);
        }
    }

    /// <summary>What became of the last paste when nothing came of it, such as a clipboard holding something no file holds; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    internal partial string Note { get; private set; } = string.Empty;

    internal bool HasNote => Note.Length > 0;

    /// <summary>Whether a preview waits for Save or Cancel.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    internal partial bool IsPreviewing { get; private set; }

    /// <summary>What saving would do, a line for each name, never a value.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvPastePreviewRow> Rows { get; private set; } = [];

    /// <summary>What the reader made of the paste and why nothing can be saved, under the rows; empty when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    internal partial string Notes { get; private set; } = string.Empty;

    internal bool HasNotes => Notes.Length > 0;

    /// <summary>The save button's words, counting what it adds and replaces, such as "Add 2 · Replace 1".</summary>
    [ObservableProperty]
    internal partial string SaveLabel { get; private set; } = string.Empty;

    /// <summary>Whether saving would write anything.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    internal partial bool CanSave { get; private set; }

    /// <summary>Asks the row's field for the keyboard; the view focuses it each time this changes.</summary>
    [ObservableProperty]
    internal partial int FocusRequests { get; private set; }

    /// <summary>Writes what the preview shows.</summary>
    internal RelayCommand ConfirmCommand { get; }

    /// <summary>Drops the preview and what was pasted.</summary>
    internal RelayCommand CancelCommand { get; }

    /// <summary>Paste .env: plans whatever the clipboard holds, from the menu, wherever the keyboard is.</summary>
    internal AsyncRelayCommand PasteCommand { get; }

    /// <summary>Whether nothing typed or pasted is held: the row's buffer zeroed and no preview's text kept.</summary>
    internal bool IsZeroed => _disposed || (_line.IsZeroed && _pending is null);

    /// <summary>What leaving would lose: a line typed or a preview not saved, or null.</summary>
    internal Func<string?> Draft => () => _line.Length > 0 || IsPreviewing ? "this paste" : null;

    /// <summary>Puts <c>KEY=</c> in the row and gives it the keyboard, for a value a stage is missing.</summary>
    internal void BeginSet(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        Cancel();
        _line.Clear();
        _line.Append(key);
        _line.Append('=');
        LineChanged();
        AskForFocus();
    }

    /// <summary>Gives the row the keyboard, as Add variable does.</summary>
    internal void AskForFocus() => FocusRequests++;

    /// <summary>Forgets everything typed, pasted and planned, as a lock or a change of stage does.</summary>
    internal void Forget()
    {
        if (_disposed)
        {
            return;
        }

        Cancel();
        _line.Clear();
        Note = string.Empty;
        LineChanged();
    }

    /// <inheritdoc/>
    public void Type(char value)
    {
        if (_disposed)
        {
            return;
        }

        Cancel();
        Note = string.Empty;
        _line.Append(value);
        LineChanged();
    }

    /// <inheritdoc/>
    public void Backspace()
    {
        if (_disposed)
        {
            return;
        }

        _line.Backspace();
        LineChanged();
    }

    /// <inheritdoc/>
    public void Clear() => Forget();

    /// <inheritdoc/>
    /// <remarks>
    /// Into a row holding <c>NAME=</c> it pastes the value, as one; otherwise it plans the whole paste, which may be a
    /// single <c>NAME=value</c> or a whole <c>.env</c>.
    /// </remarks>
    public async Task Paste()
    {
        if (_disposed)
        {
            return;
        }

        if (_line.Value.IndexOf('=') > 0)
        {
            var outcome = await _clipboard.TryPasteIntoAsync(_line).ConfigureAwait(true);
            Note = outcome == PasteOutcome.Pasted ? string.Empty : SecretField.NoteFor(outcome);
            LineChanged();
            return;
        }

        await PasteDotEnvAsync().ConfigureAwait(true);
    }

    /// <inheritdoc/>
    public Task Submit()
    {
        if (_disposed || _line.Length == 0)
        {
            return Task.CompletedTask;
        }

        var text = new SecretBuffer();
        text.Append(_line.Value);
        _line.Clear();
        LineChanged();
        Plan(text);
        return Task.CompletedTask;
    }

    /// <summary>Nothing typed or pasted outlives this.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Forget();
        _disposed = true;
        _line.Dispose();
    }

    private async Task PasteDotEnvAsync()
    {
        if (_disposed)
        {
            return;
        }

        var text = new SecretBuffer();
        var outcome = await _clipboard.TryPasteLinesIntoAsync(text).ConfigureAwait(true);

        if (_disposed || outcome != PasteOutcome.Pasted)
        {
            Note = _disposed ? string.Empty : SecretField.NoteFor(outcome);
            text.Dispose();
            return;
        }

        Note = string.Empty;
        _line.Clear();
        LineChanged();
        Plan(text);
    }

    /// <summary>Plans the text against the stage and shows the preview, keeping the text until Save or Cancel.</summary>
    private void Plan(SecretBuffer text)
    {
        Cancel();

        if (_session.Unlocked is not { } vault)
        {
            text.Dispose();
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var stage = _stage();
        var plan = EnvImport.PlanText(new EnvStore(vault), _project, stage, text.Value);

        _pending = text;
        _shownRows = plan.Rows;
        Rows = [.. plan.Rows.Select(row => EnvPastePreviewRow.Of(row, _project))];
        var refusal = plan.Refusal is { } refused ? EntryNameSanitizer.SanitizeProse(refused, 1024).Text.TrimEnd('.') + "." : string.Empty;
        Notes = string.Join(" ", new[] { refusal, EnvImportViewModel.NotesOf(plan.Notes) }.Where(note => note.Length > 0));
        SaveLabel = UseText.SaveCounts(
            plan.Rows.Count(row => row.Change == EnvPasteChange.New),
            plan.Rows.Count(row => row.Change == EnvPasteChange.Replaces));
        CanSave = plan.WritesAnything;
        IsPreviewing = true;
        _report(null);
    }

    private void Cancel()
    {
        _pending?.Dispose();
        _pending = null;
        _shownRows = [];
        Rows = [];
        Notes = string.Empty;
        SaveLabel = string.Empty;
        CanSave = false;
        IsPreviewing = false;
    }

    private void Confirm()
    {
        if (_pending is not { } text)
        {
            return;
        }

        var stage = _stage();
        var shown = _shownRows;
        string? stopped = null;

        // Planned again on the vault as it is now: a key someone else added since the preview must not be replaced unseen.
        var write = _session.Write(
            vault =>
            {
                var store = new EnvStore(vault);
                var plan = EnvImport.PlanText(store, _project, stage, text.Value);

                if (!plan.Rows.SequenceEqual(shown))
                {
                    stopped = $"{EntryNameSanitizer.Sanitize(_project).Text}/{EntryNameSanitizer.Sanitize(stage).Text} changed since this was shown, so nothing was saved. Check the list, then paste again.";
                    return false;
                }

                if (!plan.WritesAnything)
                {
                    return false;
                }

                if (!store.TryApply(plan.Write, out var rejection))
                {
                    stopped = EntryNameSanitizer.SanitizeProse(rejection, 1024).Text;
                    return false;
                }

                return true;
            },
            changed => changed);

        if (stopped is not null)
        {
            Cancel();
            _report(stopped);
            _saved();
            return;
        }

        if (write.Problem("paste it again") is { } problem && write.Outcome != WriteOutcome.NothingToSave)
        {
            _report(problem);
            return;
        }

        var added = shown.Count(row => row.Change == EnvPasteChange.New);
        var replaced = shown.Count(row => row.Change == EnvPasteChange.Replaces);
        Cancel();
        _report(null);
        _announce(UseText.Saved(added + replaced, EntryNameSanitizer.Sanitize(stage).Text), ToastTone.Success);
        _saved();
        AskForFocus();
    }

    private void LineChanged()
    {
        OnPropertyChanged(nameof(MaskedLength));
        OnPropertyChanged(nameof(Shown));
    }
}

/// <summary>One name of a paste as its preview shows it: what saving does to it, and which other stages change too. Holds no value.</summary>
/// <param name="Key">The name, as drawn, or the line it is on when it has none.</param>
/// <param name="Change">What saving does, in words.</param>
/// <param name="Also">Which other stages change with it, in words; empty when none.</param>
/// <param name="IsRefused">Whether it is not saved.</param>
internal sealed record EnvPastePreviewRow(string Key, string Change, string Also, bool IsRefused)
{
    internal bool HasAlso => Also.Length > 0;

    /// <summary>The whole reason a refused line is refused, for its tooltip; null for any other.</summary>
    internal string? Tip { get; init; }

    /// <summary>How a screen of <paramref name="project"/> shows one row of a plan.</summary>
    internal static EnvPastePreviewRow Of(EnvPasteRow row, string project) => new(
        row.Key.Length > 0 ? EntryNameSanitizer.Sanitize(row.Key).Text : UseText.Line(row.Line),
        row.Change switch
        {
            EnvPasteChange.New => Strings.PasteAdds,
            EnvPasteChange.Replaces => Strings.PasteReplaces,
            EnvPasteChange.Unchanged => Strings.PasteUnchanged,
            _ => ShortReason(row),
        },
        row.AlsoIn.Count == 0 ? string.Empty : UseText.AlsoChanges([.. row.AlsoIn.Select(membership => membership.ShownFrom(project))]),
        row.Change == EnvPasteChange.Refused)
    {
        Tip = row.Change == EnvPasteChange.Refused ? EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text : null,
    };

    /// <summary>A refused line's reason in a few words where the name is what is wrong; the whole reason otherwise.</summary>
    private static string ShortReason(EnvPasteRow row)
    {
        var key = row.Key;
        var shaped = key.Length > 0 && char.IsAsciiLetterUpper(key[0]) && key.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

        return key.Length == 0 ? EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text
            : !shaped ? Strings.PasteUseCapitals
            : FieldNameRules.IsStandard(key) ? Strings.PasteStandardName
            : !EnvConvention.IsEnvNamedField(key) ? Strings.PasteReservedPrefix
            : EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text;
    }
}
