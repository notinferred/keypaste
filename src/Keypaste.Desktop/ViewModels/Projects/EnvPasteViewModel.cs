using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// The last row of a stage's variables: a Name and a Value to add one, and a paste of <c>NAME=value</c> lines or a whole
/// <c>.env</c>, which shows what saving would do, by name only, before it is saved.
/// </summary>
/// <remarks>
/// <para>
/// <b>A value never sits in a control that publishes text (T-22).</b> The Name is a variable's name, which may show. The
/// Value is a <see cref="SecretField"/> behind <see cref="Controls.MaskedInput"/>, which draws dots. A paste is read from
/// the clipboard straight into a buffer and never drawn: lines with <c>=</c> go to the preview, a lone name to the Name,
/// and anything else, which could be a secret pasted in the wrong field, to the Value.
/// </para>
/// <para>
/// <b>Planning and writing are core's.</b> A new name becomes its own item, typed as chosen or guessed (<see cref="EnvStore.Plan"/>),
/// so no item is asked for and <c>keypaste project set</c> agrees, and is saved at once. Anything else, a value replaced, an
/// item other stages read or a paste, is previewed first, each line with its type and, where another item holds its value, Link to;
/// each can be left out; saving plans again against the vault as it is then and writes only when that plan says what the preview showed.
/// </para>
/// </remarks>
internal sealed partial class EnvPasteViewModel : ObservableObject, IDisposable
{
    private bool _addRowOpen;
    private RelayCommand? _closeAddRow;

    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly string _project;
    private readonly Func<string> _stage;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Action _saved;

    internal required ProjectSetupViewModel Setup { get; init; }

    private SecretBuffer? _pendingText;
    private bool _imports;
    private (string Key, SecretBuffer Value)? _pendingVariable;
    private string _newName = string.Empty;
    private IReadOnlyList<EnvPasteRow> _shownRows = [];
    private IReadOnlyList<EnvKeyWrite> _shownKeys = [];
    private FieldType? _pendingType;
    private readonly EnvReviewChoices _choices;
    private FieldType? _chosenType;
    private FieldType? _guessFromPaste;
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

        _choices = new EnvReviewChoices(PlanAgain);
        NewValue = new SecretField(clipboard);
        NewValue.Pasted += (_, _) => GuessFromPaste();
        NewValue.PropertyChanged += (_, _) => DraftChanged();

        SaveNewCommand = new AsyncRelayCommand(SaveNewAsync, () => CanSaveNew);
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, () => CanSave);
        CancelCommand = new RelayCommand(Cancel, () => IsPreviewing);
        PasteCommand = session.Changes.Command(PasteDotEnvAsync);
        PasteIntoNameCommand = new AsyncRelayCommand(PasteIntoNameAsync);
        FocusCommand = session.Changes.Command(AskForFocus);
    }

    /// <summary>The new variable's name as typed: capitals, digits and <c>_</c>, normalized as it is typed (<see cref="EnvNameTyping"/>).</summary>
    internal string NewName
    {
        get => _newName;
        set => SetNameAsIs(EnvNameTyping.Normalize(value ?? string.Empty));
    }

    /// <summary>The new variable's value, masked.</summary>
    internal SecretField NewValue { get; }

    /// <summary>The new variable's type chip: the type its name, or a pasted value's shape, guesses until the person chooses one.</summary>
    /// <remarks>A typed value is not read as it is typed, since each reading would leave another copy of it in memory.</remarks>
    internal FieldTypeChip NewType =>
        new(
            NewName.Length > 0 ? NewName : Strings.NewVariable,
            _chosenType ?? GuessedType,
            _chosenType is null,
            new FieldTypeMenu(_chosenType ?? GuessedType, _chosenType is null, ChooseNewType, type => EnvStore.IsSettableType(type, out _), FieldTypeChip.HidesVariable));

    private FieldType GuessedType => _guessFromPaste ?? FieldTypeGuesser.Guess(NewName, string.Empty, isProtected: false);

    /// <summary>What the row says under itself: how to add several at once, then, for a type that is hidden, that what is typed starts hidden.</summary>
    internal string NewHelp => NewValue.HasValue && NewType.TypeStartsHidden ? Strings.StartsHiddenOnceYouLeaveTheRow : Strings.PasteLinesToAddSeveral;

    /// <summary>Whether a name or a value has been entered and not saved.</summary>
    internal bool HasDraft => !_disposed && (NewName.Length > 0 || NewValue.HasValue);

    internal bool ShowsNewHelp => ShowsAddRow && !HasNewProblem;

    /// <summary>Whether there is a name to save: one a shell can export. A name core refuses, such as a standard field's, says why on Save, never while typing.</summary>
    internal bool CanSaveNew => !_disposed && NewName.Length > 0 && EnvConvention.IsValidKey(NewName, out _);

    /// <summary>Why the last Save did not go in, under the row; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewProblem), nameof(ShowsNewHelp))]
    internal partial string? NewProblem { get; private set; }

    internal bool HasNewProblem => NewProblem is not null;

    /// <summary>Save: adds the variable at once, or previews a value it replaces or an item other stages read.</summary>
    internal AsyncRelayCommand SaveNewCommand { get; }

    /// <summary>Add variable: gives the Name the keyboard.</summary>
    internal RelayCommand FocusCommand { get; }

    /// <summary>A paste into the Name: lines with <c>=</c> are previewed, a lone name is the name, anything else goes into the Value.</summary>
    internal AsyncRelayCommand PasteIntoNameCommand { get; }

    /// <summary>Gives the Name the keyboard.</summary>
    [ObservableProperty]
    internal partial FocusRequest? NameFocusRequest { get; private set; }

    /// <summary>Gives the Value the keyboard.</summary>
    [ObservableProperty]
    internal partial FocusRequest? ValueFocusRequest { get; private set; }

    /// <summary>Whether the add row shows: opened by Add a variable, a missing name's value or a paste into it, and while it holds a draft.</summary>
    internal bool ShowsAddRow => _addRowOpen || HasDraft;

    /// <summary>Escape in the add row: forgets what it holds and folds it back to Add a variable.</summary>
    internal RelayCommand CloseAddRowCommand => _closeAddRow ??= new RelayCommand(() =>
    {
        Forget();
        ShowAddRow(false);
    });

    /// <summary>Whether a preview waits for Save or Cancel.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    internal partial bool IsPreviewing { get; private set; }

    /// <summary>What saving would do, a line for each name, never a value.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvPastePreviewRow> Rows { get; private set; } = [];

    /// <summary>The lines that draw <see cref="Rows"/>, which stay while a choice changes them.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvReviewLine> Lines { get; private set; } = [];

    /// <summary>The review's heading, naming the stage: "Paste into dev".</summary>
    [ObservableProperty]
    internal partial string ReviewTitle { get; private set; } = string.Empty;

    /// <summary>The line under it, naming the project the stage is in and that nothing is saved yet.</summary>
    [ObservableProperty]
    internal partial string ReviewSub { get; private set; } = string.Empty;

    /// <summary>What the reader made of the paste and why nothing can be saved, under the rows; empty when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    internal partial string Notes { get; private set; } = string.Empty;

    internal bool HasNotes => Notes.Length > 0;

    /// <summary>The preview's save button, counting what it adds and replaces, such as "Add 2, replace 1".</summary>
    [ObservableProperty]
    internal partial string SaveLabel { get; private set; } = string.Empty;

    /// <summary>Whether saving the preview would write anything.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    internal partial bool CanSave { get; private set; }

    /// <summary>Writes what the preview shows.</summary>
    internal AsyncRelayCommand ConfirmCommand { get; }

    /// <summary>Drops the preview and what it holds.</summary>
    internal RelayCommand CancelCommand { get; }

    /// <summary>Paste .env: plans whatever the clipboard holds, from the menu or a paste anywhere in the list.</summary>
    internal AsyncRelayCommand PasteCommand { get; }

    /// <summary>Whether nothing typed or pasted is held: the Value's buffer zeroed and no preview's text kept.</summary>
    internal bool IsZeroed => _disposed || (NewValue.IsZeroed && _pendingText is null && _pendingVariable is null);

    /// <summary>What leaving would lose: a variable entered or a preview not saved, or null.</summary>
    internal Func<string?> Draft => () => HasDraft || IsPreviewing ? "this new variable" : null;

    /// <summary>Puts a name a stage is missing in the Name and gives the Value the keyboard.</summary>
    internal void BeginSet(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        Cancel();
        ClearRow();
        SetNameAsIs(key);
        ValueFocusRequest = new FocusRequest();
    }

    /// <summary>Gives the Name the keyboard, as Add variable does.</summary>
    internal void AskForFocus() => NameFocusRequest = new FocusRequest();

    /// <summary>Forgets everything entered, pasted and planned, as Cancel, a lock or a change of stage does.</summary>
    internal void Forget()
    {
        if (_disposed)
        {
            return;
        }

        Cancel();
        _choices.Forget();
        ClearRow();
        NewProblem = null;
        DraftChanged();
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
        NewValue.Dispose();
        DraftChanged();
    }

    /// <summary>A name a stage already holds keeps its case: only what is typed is normalized.</summary>
    private void SetNameAsIs(string key)
    {
        if (SetProperty(ref _newName, key, nameof(NewName)))
        {
            NewProblem = null;
            NewTypeChanged();
            DraftChanged();
        }
    }

    private async Task SaveNewAsync()
    {
        var key = NewName;
        string text;
        FieldType? type;
        EnvWritePlan plan;

        // The read ends before the save, which runs off this thread and must not wait behind it.
        using (var read = _session.Read())
        {
            if (!CanSaveNew || read.Vault is not { } vault)
            {
                return;
            }

            text = NewValue.Compose();
            type = TypeToSave(key, text);
            plan = new EnvStore(vault).Plan(_project, _stage(), [new(key, text)], types: Typed(key, type));
        }

        if (plan.Refusal is { } refused)
        {
            NewProblem = EntryNameSanitizer.SanitizeProse(refused, 1024).Text.TrimEnd('.') + ".";
            return;
        }

        // A new name on the stage's own item changes nothing else, so it goes in at once; anything more is shown first.
        if (plan.AddsOneNameAlone)
        {
            using SecretBuffer written = new();
            written.Append(text);

            if (await WriteAsync(key, written, type, plan.Keys).ConfigureAwait(true))
            {
                ClearRow();
                AskForFocus();
            }

            return;
        }

        // The row keeps what was typed until the review saves it, so Cancel comes back to it.
        var value = new SecretBuffer();
        value.Append(text);
        Cancel();
        _pendingVariable = (key, value);
        _pendingType = type;
        _shownKeys = plan.Keys;
        ShowVariable(leftOut: false);
        ShowReview(UseText.ReplaceIn(ShownStage(_stage())), UseText.IntoProjectUntilReplaced(EntryNameSanitizer.Sanitize(_project).Text));
    }

    /// <summary>The one row of a typed variable's review, which its tick can leave out.</summary>
    private void ShowVariable(bool leftOut)
    {
        Rows =
        [
            .. _shownKeys.Select(write => EnvPastePreviewRow.Of(write, _project, _stage()) is { IsTicked: true } row
                ? row with { IsTicked = !leftOut, Toggle = new RelayCommand(() => ShowVariable(!leftOut)) }
                : EnvPastePreviewRow.Of(write, _project, _stage())),
        ];
        CanSave = Rows.Any(row => row.IsTicked);
        SaveLabel = UseText.SaveCounts(0, CanSave ? 1 : 0);
    }

    /// <summary>The type a typed variable is saved as: the one chosen; null for core's guess, unless that would show in the clear what the row said starts hidden.</summary>
    private FieldType? TypeToSave(string key, string value)
    {
        if (_chosenType is not null)
        {
            return _chosenType;
        }

        var shown = GuessedType;
        return FieldTypeChip.HidesVariable(shown) && !FieldTypeChip.HidesVariable(FieldTypeGuesser.Guess(key, value, isProtected: false)) ? shown : null;
    }

    private void ChooseNewType(FieldType type)
    {
        _chosenType = type;
        NewTypeChanged();
    }

    private void GuessFromPaste()
    {
        if (NewValue.HasValue)
        {
            _guessFromPaste = FieldTypeGuesser.Guess(NewName, NewValue.Compose(), isProtected: false);
            NewTypeChanged();
        }
    }

    private void NewTypeChanged()
    {
        OnPropertyChanged(nameof(NewType));
        OnPropertyChanged(nameof(NewHelp));
    }

    private void ClearRow()
    {
        NewValue.Clear();
        SetNameAsIs(string.Empty);
        _chosenType = null;
        _guessFromPaste = null;
        NewTypeChanged();
    }

    private void ShowReview(string title, string sub)
    {
        ReviewTitle = title;
        ReviewSub = sub;
        IsPreviewing = true;
        _report(null);
    }

    private static string ShownStage(string stage) => EntryNameSanitizer.Sanitize(stage).Text;

    /// <summary>The one type a variable is given, by its name, or null to guess.</summary>
    private static Dictionary<string, FieldType>? Typed(string key, FieldType? type) =>
        type is { } named ? new(StringComparer.Ordinal) { [key] = named } : null;

    /// <summary>Import as variables: previews the <c>.env</c> text an item holds, its notes or a <c>.env</c> attachment, as a paste of it is previewed.</summary>
    /// <param name="item">The item.</param>
    /// <param name="vault">The vault the item is in, which must be this project's.</param>
    internal void ImportFrom(EntryName item, AppVaultSession vault)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(vault);

        if (_disposed)
        {
            return;
        }

        if (!ReferenceEquals(vault, _session))
        {
            _report($"{EntryNameSanitizer.Sanitize(item.Title).Text} is in another vault than {EntryNameSanitizer.Sanitize(_project).Text}. Open a project of its own vault, then import it.");
            return;
        }

        string? held;

        using (var read = _session.Read())
        {
            if (read.Vault is not { } open)
            {
                _report("The vault is locked. Unlock it, then try again.");
                return;
            }

            if (!EnvImport.TryTextOf(open, item, out held, out _))
            {
                _report($"{EntryNameSanitizer.Sanitize(item.Title).Text} holds no .env text in its notes or a .env attachment.");
                return;
            }
        }

        var text = new SecretBuffer();
        text.Append(held);
        _choices.Forget();
        _imports = true;
        Plan(text);
    }

    private async Task PasteIntoNameAsync()
    {
        if (_disposed)
        {
            return;
        }

        var text = new SecretBuffer();
        var outcome = await _clipboard.TryPasteLinesIntoAsync(text).ConfigureAwait(true);

        if (_disposed || outcome != PasteOutcome.Pasted)
        {
            text.Dispose();

            if (!_disposed)
            {
                TellPaste(outcome);
            }

            return;
        }

        var pasted = text.Value.Trim();

        if (pasted.IndexOfAny('=', '\n') >= 0)
        {
            _choices.Forget();
            _imports = false;
            Plan(text);
            return;
        }

        // Only a name already in a variable's shape shows; anything else may be a value pasted in the wrong place.
        if (EnvConvention.IsEnvNamedField(new string(pasted)))
        {
            NewName = new string(pasted);
            text.Dispose();
            return;
        }

        text.Dispose();
        await NewValue.Paste().ConfigureAwait(true);
        _announce(NewValue.Note.Length > 0 ? NewValue.Note : Strings.PastedIntoValue, NewValue.Note.Length > 0 ? ToastTone.Warning : ToastTone.Information);
        ValueFocusRequest = new FocusRequest();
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
            text.Dispose();

            if (!_disposed)
            {
                TellPaste(outcome);
            }

            return;
        }

        _choices.Forget();
        _imports = false;
        Plan(text);
    }

    /// <summary>Says in the floating notice why a paste brought nothing in.</summary>
    private void TellPaste(PasteOutcome outcome) =>
        _announce(SecretField.NoteFor(outcome), outcome == PasteOutcome.Empty ? ToastTone.Information : ToastTone.Warning);

    /// <summary>Plans pasted text against the stage and shows the preview, keeping the text until Save or Cancel.</summary>
    private void Plan(SecretBuffer text)
    {
        // The text already in review is planned again in place, after a choice on one of its lines.
        if (!ReferenceEquals(text, _pendingText))
        {
            Cancel();
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Cancel();
            text.Dispose();
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var stage = _stage();
        var plan = Planned(new EnvStore(vault), stage, text.Value);

        _pendingText = text;
        _shownRows = plan.Rows;
        Rows = _choices.Rows(plan.Rows, _project, stage);
        var refusal = plan.Refusal is { } refused ? EntryNameSanitizer.SanitizeProse(refused, 1024).Text.TrimEnd('.') + "." : string.Empty;
        Notes = string.Join(" ", new[] { refusal, NotesOf(plan.Notes) }.Where(note => note.Length > 0));
        SaveLabel = UseText.SaveCounts(
            plan.Rows.Count(row => row.Change == EnvPasteChange.New && !row.IsLeftOut),
            plan.Rows.Count(row => row.Change == EnvPasteChange.Replaces && !row.IsLeftOut));
        CanSave = plan.WritesAnything;
        ShowReview(
            _imports ? UseText.ImportInto(ShownStage(stage)) : UseText.PasteInto(ShownStage(stage)),
            UseText.IntoProjectUntilAdded(EntryNameSanitizer.Sanitize(_project).Text));
    }

    /// <summary>Plans the text with the person's choices, Link to starting ticked on every line another item's field holds.</summary>
    private EnvPastePlan Planned(EnvStore store, string stage, ReadOnlySpan<char> text)
    {
        var plan = EnvImport.PlanText(store, _project, stage, text, _choices.Now);
        return _choices.LinkOffered(plan.Rows) ? EnvImport.PlanText(store, _project, stage, text, _choices.Now) : plan;
    }

    private void PlanAgain()
    {
        if (_pendingText is { } text)
        {
            Plan(text);
        }
    }

    private void Cancel()
    {
        _pendingText?.Dispose();
        _pendingText = null;
        _pendingVariable?.Value.Dispose();
        _pendingVariable = null;
        _pendingType = null;
        _shownRows = [];
        _shownKeys = [];
        Rows = [];
        Notes = string.Empty;
        ReviewTitle = string.Empty;
        ReviewSub = string.Empty;
        SaveLabel = string.Empty;
        CanSave = false;
        IsPreviewing = false;
    }

    private async Task ConfirmAsync()
    {
        if (_pendingVariable is { } variable)
        {
            if (await WriteAsync(variable.Key, variable.Value, _pendingType, _shownKeys).ConfigureAwait(true))
            {
                Cancel();
                ClearRow();
                AskForFocus();
            }

            return;
        }

        if (_pendingText is not { } text)
        {
            return;
        }

        var stage = _stage();
        var shown = _shownRows;
        var choices = _choices.Now;
        string? stopped = null;

        // Planned again on the vault as it is now: a key someone else added since the preview must not be replaced unseen.
        var save = Setup.PrepareSave();
        var write = await save.WriteAsync(
            vault =>
            {
                var store = new EnvStore(vault);
                var plan = EnvImport.PlanText(store, _project, stage, text.Value, choices);

                if (!plan.Rows.SequenceEqual(shown))
                {
                    stopped = Changed(stage);
                    return false;
                }

                return plan.WritesAnything && Applied(store, plan.Write, ref stopped);
            }).ConfigureAwait(true);

        if (Stopped(stopped) || !Wrote(write))
        {
            return;
        }

        var saved = shown.Count(row => !row.IsLeftOut && row.Change is (EnvPasteChange.New or EnvPasteChange.Replaces));
        Cancel();
        _announce(UseText.Saved(saved, EntryNameSanitizer.Sanitize(stage).Text), ToastTone.Success);
        await Setup.SavedAsync(save).ConfigureAwait(true);
        _saved();
        AskForFocus();
    }

    /// <summary>Writes one variable, planned again on the vault as it is now and only if that plan is the one shown or judged.</summary>
    private async Task<bool> WriteAsync(string key, SecretBuffer value, FieldType? type, IReadOnlyList<EnvKeyWrite> shown)
    {
        var stage = _stage();
        string? stopped = null;

        // Copied here, so a Cancel while the save runs off this thread cannot clear what it reads.
        var project = _project;
        using SecretBuffer held = new();
        held.Append(value.Value);

        var save = Setup.PrepareSave();
        var write = await save.WriteAsync(
            vault =>
            {
                var store = new EnvStore(vault);
                var plan = store.Plan(project, stage, [new(key, new string(held.Value))], types: Typed(key, type));

                if (!plan.Matches(shown) || plan.Refusal is not null)
                {
                    stopped = Changed(stage);
                    return false;
                }

                return plan.WritesAnything && Applied(store, plan, ref stopped);
            }).ConfigureAwait(true);

        if (Stopped(stopped) || !Wrote(write))
        {
            return false;
        }

        _announce(UseText.SavedVariable(EntryNameSanitizer.Sanitize(key).Text, EntryNameSanitizer.Sanitize(stage).Text), ToastTone.Success);
        await Setup.SavedAsync(save).ConfigureAwait(true);
        _saved();
        return true;
    }

    private string Changed(string stage) =>
        $"{EntryNameSanitizer.Sanitize(_project).Text}/{EntryNameSanitizer.Sanitize(stage).Text} changed since this was shown, so nothing was saved. Check the list, then try again.";

    private static bool Applied(EnvStore store, EnvWritePlan plan, ref string? stopped)
    {
        if (store.TryApply(plan, out var rejection))
        {
            return true;
        }

        stopped = EntryNameSanitizer.SanitizeProse(rejection, 1024).Text;
        return false;
    }

    /// <summary>Shows why a save stopped, drops what it held and reads the stage again; false when nothing stopped it.</summary>
    private bool Stopped(string? stopped)
    {
        if (stopped is null)
        {
            return false;
        }

        Cancel();
        _report(stopped);
        _saved();
        return true;
    }

    /// <summary>Whether the write went in or had nothing to save; otherwise says what to do.</summary>
    private bool Wrote(WriteResult<bool> write)
    {
        if (write.Problem("save it again") is { } problem && write.Outcome != WriteOutcome.NothingToSave)
        {
            _report(problem);
            return false;
        }

        _report(null);
        return true;
    }

    /// <summary>What reading a <c>.env</c> interpreted, as a preview says it under its names.</summary>
    internal static string NotesOf(IReadOnlyList<DotEnvNote> read)
    {
        var comments = string.Join(", ", read.Where(n => n.Kind == DotEnvNoteKind.InlineCommentRemoved).Select(n => n.Key));
        var literal = string.Join(", ", read.Where(n => n.Kind == DotEnvNoteKind.LiteralInterpolation).Select(n => n.Key));
        List<string> notes = [];

        if (comments.Length > 0)
        {
            notes.Add($"A trailing ' #' comment was removed from {comments}; quote the value if the '#' was part of it.");
        }

        if (literal.Length > 0)
        {
            notes.Add($"Values are stored exactly as written; ${{...}} is not expanded in {literal}.");
        }

        return DisplayTextSanitizer.Sanitize(string.Join(" ", notes), 2048).Text;
    }

    partial void OnRowsChanged(IReadOnlyList<EnvPastePreviewRow> value) => Lines = EnvReviewLine.Showing(value, Lines);

    partial void OnNameFocusRequestChanged(FocusRequest? value) => ShowAddRow(true);

    partial void OnValueFocusRequestChanged(FocusRequest? value) => ShowAddRow(true);

    private void ShowAddRow(bool open)
    {
        if (_addRowOpen != open)
        {
            _addRowOpen = open;
            OnPropertyChanged(nameof(ShowsAddRow));
            OnPropertyChanged(nameof(ShowsNewHelp));
        }
    }

    private void DraftChanged()
    {
        OnPropertyChanged(nameof(HasDraft));
        OnPropertyChanged(nameof(ShowsAddRow));
        OnPropertyChanged(nameof(ShowsNewHelp));
        OnPropertyChanged(nameof(CanSaveNew));
        OnPropertyChanged(nameof(NewHelp));
        SaveNewCommand?.NotifyCanExecuteChanged();
    }
}
