using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels;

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
/// saving plans again against the vault as it is then and writes only when that plan says what the preview showed.
/// </para>
/// </remarks>
internal sealed partial class EnvPasteViewModel : ObservableObject, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly string _project;
    private readonly Func<string> _stage;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Action _saved;

    private SecretBuffer? _pendingText;
    private (string Key, SecretBuffer Value)? _pendingVariable;
    private string _newName = string.Empty;
    private IReadOnlyList<EnvPasteRow> _shownRows = [];
    private IReadOnlyList<EnvKeyWrite> _shownKeys = [];
    private FieldType? _pendingType;
    private readonly HashSet<string> _linked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unlinked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FieldType> _chosen = new(StringComparer.Ordinal);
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

        NewValue = new SecretField(clipboard);
        NewValue.PropertyChanged += (_, _) => DraftChanged();

        SaveNewCommand = new AsyncRelayCommand(SaveNewAsync, () => CanSaveNew);
        CancelNewCommand = new RelayCommand(Forget, () => HasDraft);
        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, () => CanSave);
        CancelCommand = new RelayCommand(Cancel, () => IsPreviewing);
        PasteCommand = new AsyncRelayCommand(PasteDotEnvAsync);
        PasteIntoNameCommand = new AsyncRelayCommand(PasteIntoNameAsync);
        FocusCommand = new RelayCommand(AskForFocus);
    }

    /// <summary>The new variable's name as typed: capitals, digits and <c>_</c>, normalized as it is typed (<see cref="EnvNameTyping"/>).</summary>
    internal string NewName
    {
        get => _newName;
        set => SetNameAsIs(EnvNameTyping.Normalize(value ?? string.Empty));
    }

    /// <summary>The new variable's value, masked.</summary>
    internal SecretField NewValue { get; }

    /// <summary>The types the new variable can be given, guessed from its name and value first.</summary>
    internal static IReadOnlyList<VariableTypeChoice> TypeChoices { get; } =
    [
        new(null, "Guess type"),
        .. FieldTypes.All.Where(type => EnvStore.IsSettableType(type.Type, out _)).Select(type => new VariableTypeChoice(type.Type, VariableTypeChoice.Named(type.Type))),
    ];

    /// <summary>The add row's menu of <see cref="TypeChoices"/>.</summary>
    internal IReadOnlyList<VariableTypeChoice> Types { get; } = TypeChoices;

    /// <summary>The new variable's type, or Guess type.</summary>
    [ObservableProperty]
    internal partial VariableTypeChoice NewType { get; set; } = TypeChoices[0];

    /// <summary>Whether a name or a value has been entered and not saved.</summary>
    internal bool HasDraft => !_disposed && (NewName.Length > 0 || NewValue.HasValue);

    /// <summary>Whether there is a name to save: one a shell can export. A name core refuses, such as a standard field's, says why on Save, never while typing.</summary>
    internal bool CanSaveNew => !_disposed && NewName.Length > 0 && EnvConvention.IsValidKey(NewName, out _);

    /// <summary>Why the last Save did not go in, under the row; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewProblem))]
    internal partial string? NewProblem { get; private set; }

    internal bool HasNewProblem => NewProblem is not null;

    /// <summary>Save: adds the variable at once, or previews a value it replaces or an item other stages read.</summary>
    internal AsyncRelayCommand SaveNewCommand { get; }

    /// <summary>Cancel: forgets the name and the value.</summary>
    internal RelayCommand CancelNewCommand { get; }

    /// <summary>Add variable: gives the Name the keyboard.</summary>
    internal RelayCommand FocusCommand { get; }

    /// <summary>A paste into the Name: lines with <c>=</c> are previewed, a lone name is the name, anything else goes into the Value.</summary>
    internal AsyncRelayCommand PasteIntoNameCommand { get; }

    /// <summary>Asks the Name for the keyboard; the view focuses it each time this changes.</summary>
    [ObservableProperty]
    internal partial int FocusRequests { get; private set; }

    /// <summary>Asks the Value for the keyboard; the view focuses it each time this changes.</summary>
    [ObservableProperty]
    internal partial int ValueFocusRequests { get; private set; }

    /// <summary>What became of the last paste when nothing came of it, or where it went; empty otherwise.</summary>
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

    /// <summary>The preview's save button, counting what it adds and replaces, such as "Add 2 · Replace 1".</summary>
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
        NewValue.Clear();
        Note = string.Empty;
        SetNameAsIs(key);
        ValueFocusRequests++;
    }

    /// <summary>Gives the Name the keyboard, as Add variable does.</summary>
    internal void AskForFocus() => FocusRequests++;

    /// <summary>Forgets everything entered, pasted and planned, as Cancel, a lock or a change of stage does.</summary>
    internal void Forget()
    {
        if (_disposed)
        {
            return;
        }

        Cancel();
        ForgetChoices();
        NewValue.Clear();
        SetNameAsIs(string.Empty);
        NewType = TypeChoices[0];
        Note = string.Empty;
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
            DraftChanged();
        }
    }

    private async Task SaveNewAsync()
    {
        var key = NewName;
        string text;
        EnvWritePlan plan;

        // The read ends before the save, which runs off this thread and must not wait behind it.
        using (var read = _session.Read())
        {
            if (!CanSaveNew || read.Vault is not { } vault)
            {
                return;
            }

            text = NewValue.Compose();
            plan = new EnvStore(vault).Plan(_project, _stage(), [new(key, text)], types: Typed(key, NewType.Type));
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

            if (await WriteAsync(key, written, NewType.Type, plan.Keys).ConfigureAwait(true))
            {
                NewValue.Clear();
                SetNameAsIs(string.Empty);
                NewType = TypeChoices[0];
                AskForFocus();
            }

            return;
        }

        var value = new SecretBuffer();
        value.Append(text);
        var type = NewType.Type;
        Cancel();
        _pendingVariable = (key, value);
        _pendingType = type;
        _shownKeys = plan.Keys;
        Rows = [.. plan.Keys.Select(write => EnvPastePreviewRow.Of(write, _project, _stage()))];
        Notes = string.Empty;
        SaveLabel = UseText.SaveCounts(plan.Created.Count, plan.Updated.Count);
        CanSave = plan.WritesAnything;
        IsPreviewing = true;
        NewValue.Clear();
        SetNameAsIs(string.Empty);
        NewType = TypeChoices[0];
        _report(null);
    }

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
        Note = string.Empty;
        ForgetChoices();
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
            Note = _disposed ? string.Empty : SecretField.NoteFor(outcome);
            text.Dispose();
            return;
        }

        var pasted = text.Value.Trim();

        if (pasted.IndexOfAny('=', '\n') >= 0)
        {
            Note = string.Empty;
            ForgetChoices();
            Plan(text);
            return;
        }

        // Only a name already in a variable's shape shows; anything else may be a value pasted in the wrong place.
        if (EnvConvention.IsEnvNamedField(new string(pasted)))
        {
            NewName = new string(pasted);
            Note = string.Empty;
            text.Dispose();
            return;
        }

        text.Dispose();
        await NewValue.Paste().ConfigureAwait(true);
        Note = NewValue.Note.Length > 0 ? NewValue.Note : Strings.PastedIntoValue;
        ValueFocusRequests++;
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
        ForgetChoices();
        Plan(text);
    }

    /// <summary>Plans pasted text against the stage and shows the preview, keeping the text until Save or Cancel.</summary>
    private void Plan(SecretBuffer text)
    {
        Cancel();

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            text.Dispose();
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var stage = _stage();
        var plan = Planned(new EnvStore(vault), stage, text.Value);

        _pendingText = text;
        _shownRows = plan.Rows;
        Rows = [.. plan.Rows.Select(row => EnvPastePreviewRow.Of(row, _project, stage) with
        {
            ToggleLink = row.LinkTo is null ? null : new RelayCommand(() => ToggleLink(row.Key)),
            TypeMenu = TypeMenuFor(row),
        })];
        var refusal = plan.Refusal is { } refused ? EntryNameSanitizer.SanitizeProse(refused, 1024).Text.TrimEnd('.') + "." : string.Empty;
        Notes = string.Join(" ", new[] { refusal, NotesOf(plan.Notes) }.Where(note => note.Length > 0));
        SaveLabel = UseText.SaveCounts(
            plan.Rows.Count(row => row.Change == EnvPasteChange.New),
            plan.Rows.Count(row => row.Change == EnvPasteChange.Replaces));
        CanSave = plan.WritesAnything;
        IsPreviewing = true;
        _report(null);
    }

    /// <summary>
    /// Plans the paste with the person's choices: Link to starts ticked on every line another item's field holds, unless the person unticked it,
    /// and a type the person chose is written as chosen.
    /// </summary>
    private EnvPastePlan Planned(EnvStore store, string stage, ReadOnlySpan<char> text)
    {
        var plan = EnvImport.PlanText(store, _project, stage, text, _linked, _chosen);
        var offered = plan.Rows.Where(row => row.LinkTo is not null && !_linked.Contains(row.Key) && !_unlinked.Contains(row.Key)).Select(row => row.Key).ToList();

        if (offered.Count == 0)
        {
            return plan;
        }

        _linked.UnionWith(offered);
        return EnvImport.PlanText(store, _project, stage, text, _linked, _chosen);
    }

    /// <summary>
    /// The line's type menu, on the type it is given: every type a variable can be written as, and Reference only where Link to is offered, since
    /// a reference is made by linking; null for a line that keeps its own type or is refused for another reason than the type chosen.
    /// </summary>
    private FieldTypeMenu? TypeMenuFor(EnvPasteRow row)
    {
        var chosen = row.Type ?? (_chosen.TryGetValue(row.Key, out var picked) ? picked : null);

        if (chosen is not { } type || row.Key.Length == 0)
        {
            return null;
        }

        var key = row.Key;
        var linkable = row.LinkTo is not null;
        return new FieldTypeMenu(
            type,
            row.TypeGuessed,
            choice => ChooseType(key, choice),
            offered => offered == FieldType.Reference ? linkable : EnvStore.IsSettableType(offered, out _));
    }

    /// <summary>A type chosen on a preview's line: Reference links it to the field holding its value, any other copies it as that type; the paste is planned anew.</summary>
    private void ChooseType(string key, FieldType type)
    {
        if (type == FieldType.Reference)
        {
            _chosen.Remove(key);
            _unlinked.Remove(key);
            _linked.Add(key);
        }
        else
        {
            _chosen[key] = type;
            _linked.Remove(key);
            _unlinked.Add(key);
        }

        PlanAgain();
    }

    /// <summary>Link to, on a preview's line: links the variable to the field that holds its value, or copies it again, and plans the paste anew.</summary>
    private void ToggleLink(string key)
    {
        if (_linked.Remove(key))
        {
            _unlinked.Add(key);
        }
        else
        {
            _unlinked.Remove(key);
            _chosen.Remove(key);
            _linked.Add(key);
        }

        PlanAgain();
    }

    private void PlanAgain()
    {
        if (_pendingText is not { } text)
        {
            return;
        }

        // Plan takes the text over and Cancel disposes the old buffer, so it goes on in a copy.
        var copy = new SecretBuffer();
        copy.Append(text.Value);
        Plan(copy);
    }

    /// <summary>Forgets which lines the person linked, unlinked and typed, as a new paste does.</summary>
    private void ForgetChoices()
    {
        _linked.Clear();
        _unlinked.Clear();
        _chosen.Clear();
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
        HashSet<string> linked = [.. _linked];
        Dictionary<string, FieldType> chosen = new(_chosen, StringComparer.Ordinal);
        string? stopped = null;

        // Planned again on the vault as it is now: a key someone else added since the preview must not be replaced unseen.
        var write = await _session.WriteAsync(
            vault =>
            {
                var store = new EnvStore(vault);
                var plan = EnvImport.PlanText(store, _project, stage, text.Value, linked, chosen);

                if (!plan.Rows.SequenceEqual(shown))
                {
                    stopped = Changed(stage);
                    return false;
                }

                return plan.WritesAnything && Applied(store, plan.Write, ref stopped);
            },
            changed => changed).ConfigureAwait(true);

        if (Stopped(stopped) || !Wrote(write))
        {
            return;
        }

        var saved = shown.Count(row => row.Change is EnvPasteChange.New or EnvPasteChange.Replaces);
        Cancel();
        _announce(UseText.Saved(saved, EntryNameSanitizer.Sanitize(stage).Text), ToastTone.Success);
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

        var write = await _session.WriteAsync(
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
            },
            changed => changed).ConfigureAwait(true);

        if (Stopped(stopped) || !Wrote(write))
        {
            return false;
        }

        _announce(UseText.SavedVariable(EntryNameSanitizer.Sanitize(key).Text, EntryNameSanitizer.Sanitize(stage).Text), ToastTone.Success);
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

    private void DraftChanged()
    {
        OnPropertyChanged(nameof(HasDraft));
        OnPropertyChanged(nameof(CanSaveNew));
        SaveNewCommand?.NotifyCanExecuteChanged();
        CancelNewCommand?.NotifyCanExecuteChanged();
    }
}

/// <summary>One name of a paste as its preview shows it: where it goes, what saving does to it, and which other stages change too. Holds no value.</summary>
/// <param name="Key">The name, as drawn, or the line it is on when it has none.</param>
/// <param name="Change">What saving does, in words.</param>
/// <param name="Also">Which other stages change with it, in words; empty when none.</param>
/// <param name="IsRefused">Whether it is not saved.</param>
internal sealed record EnvPastePreviewRow(string Key, string Change, string Also, bool IsRefused)
{
    internal bool HasAlso => Also.Length > 0;

    /// <summary>The whole reason a refused line is refused, for its tooltip; null for any other.</summary>
    internal string? Tip { get; init; }

    /// <summary>The type the line is given, such as "secret, guessed"; empty when it keeps its own.</summary>
    internal string TypeText { get; init; } = string.Empty;

    /// <summary>The type the line is given, or null when it keeps its own.</summary>
    internal FieldType? Type { get; init; }

    /// <summary>Whether <see cref="Type"/> is keypaste's guess, which its chip says until the person chooses one.</summary>
    internal bool TypeGuessed { get; init; }

    /// <summary>The line's type chip, such as "guessed Secret" or, once chosen, "Secret"; empty when it keeps its own type.</summary>
    internal string TypeChip => (Type ?? TypeMenu?.Options.FirstOrDefault(option => option.IsChosen)?.Type) is { } type
        ? TypeGuessed ? string.Format(CultureInfo.CurrentCulture, Strings.GuessedType, FieldTypeWords.Name(type)) : FieldTypeWords.Name(type)
        : string.Empty;

    /// <summary>What a screen reader hears for the chip, such as "Type of NODE_ENV: guessed Text".</summary>
    internal string TypeSpoken => string.Format(CultureInfo.CurrentCulture, Strings.TypeOfXIsY, Key, TypeChip);

    /// <summary>The grouped type menu the chip opens, on the line's type; null for a line whose type is not chosen here.</summary>
    internal FieldTypeMenu? TypeMenu { get; init; }

    internal bool HasTypeMenu => TypeMenu is not null;

    /// <summary>"Link to Stripe · password": the one other item's field that holds the same value; empty when none does.</summary>
    internal string LinkLabel { get; init; } = string.Empty;

    internal bool HasLink => LinkLabel.Length > 0;

    /// <summary>Whether the line is saved as a reference to that field rather than a copy.</summary>
    internal bool IsLinked { get; init; }

    /// <summary>Links the line to that field, or copies it again; null when nothing holds its value.</summary>
    internal RelayCommand? ToggleLink { get; init; }

    /// <summary>"→ field on acme-api · dev" beside the name: the item, or the project for one of its own items, and the stage its value is written to; empty for a refused line.</summary>
    internal string Destination { get; init; } = string.Empty;

    /// <summary>What a screen reader hears for the name, such as "DATABASE_URL, field on acme-api, stage dev"; the name alone for a refused line.</summary>
    internal string Spoken { get; init; } = string.Empty;

    /// <summary>How a screen of <paramref name="project"/> shows one row of a plan into <paramref name="stage"/>.</summary>
    internal static EnvPastePreviewRow Of(EnvPasteRow row, string project, string stage) => new EnvPastePreviewRow(
        row.Key.Length > 0 ? EntryNameSanitizer.Sanitize(row.Key).Text : UseText.Line(row.Line),
        row.Change switch
        {
            EnvPasteChange.New => Strings.PasteAdds,
            EnvPasteChange.Replaces => Strings.PasteReplaces,
            EnvPasteChange.Unchanged => Strings.PasteUnchanged,
            _ => ShortReason(row),
        },
        AlsoChanges(row.AlsoIn, project),
        row.Change == EnvPasteChange.Refused)
    {
        Tip = row.Change == EnvPasteChange.Refused ? EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text : null,
        TypeText = TypeOf(row.Type, row.TypeGuessed),
        Type = row.Type,
        TypeGuessed = row.TypeGuessed,
        LinkLabel = row.LinkTo is { } link ? $"Link to {EntryNameSanitizer.Sanitize(link.Entry.Title).Text} · {EntryNameSanitizer.Sanitize(link.Field).Text}" : string.Empty,
        IsLinked = row.IsLinked,
    }.Going(row.Change != EnvPasteChange.Refused ? row.Entry : null, row.IsOwnItem, project, stage);

    /// <summary>How a screen of <paramref name="project"/> shows one key of a variable's write into <paramref name="stage"/>.</summary>
    internal static EnvPastePreviewRow Of(EnvKeyWrite write, string project, string stage) => new EnvPastePreviewRow(
        EntryNameSanitizer.Sanitize(write.Key).Text,
        write.Change switch
        {
            EnvWriteChange.New => Strings.PasteAdds,
            EnvWriteChange.Replaces => Strings.PasteReplaces,
            _ => Strings.PasteUnchanged,
        },
        AlsoChanges(write.AlsoIn, project),
        false)
    {
        TypeText = TypeOf(write.Type, write.TypeGuessed),
    }.Going(write.Entry, write.IsOwnItem, project, stage);

    /// <summary>A type as a line names it, such as "secret, guessed"; empty for none.</summary>
    private static string TypeOf(FieldType? type, bool guessed) =>
        type is { } typed ? FieldTypes.Word(typed) + (guessed ? ", guessed" : string.Empty) : string.Empty;

    /// <summary>This row naming where it goes: <paramref name="entry"/> and <paramref name="stage"/>, or the name alone when nothing is written.</summary>
    /// <remarks>
    /// A project's own items are named by the project, since their titles, such as <c>.env</c>, read as the file being imported; whether
    /// an item is one is the plan's, read from its groups' own names, so a group whose one name is <c>env/&lt;project&gt;</c> is not.
    /// </remarks>
    private EnvPastePreviewRow Going(EntryName? entry, bool ownItem, string project, string stage)
    {
        if (entry is null)
        {
            return this with { Spoken = Key };
        }

        var item = EntryNameSanitizer.Sanitize(ownItem ? project : entry.Title).Text;
        var shownStage = EntryNameSanitizer.Sanitize(stage).Text;
        return this with { Destination = UseText.FieldOn(item, shownStage), Spoken = UseText.SpokenFieldOn(Key, item, shownStage) };
    }

    private static string AlsoChanges(IReadOnlyList<ProjectMembership> also, string project) =>
        also.Count == 0 ? string.Empty : UseText.AlsoChanges([.. also.Select(membership => membership.ShownFrom(project))]);

    /// <summary>A refused line's reason in a few words where the name is what is wrong; the whole reason otherwise.</summary>
    private static string ShortReason(EnvPasteRow row)
    {
        var key = row.Key;

        return key.Length == 0 ? EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text
            : FieldNameRules.IsStandard(key) ? Strings.PasteStandardName
            : !EnvConvention.IsAnyVariableName(key) ? Strings.PasteReservedPrefix
            : EntryNameSanitizer.SanitizeProse(row.Reason, 1024).Text;
    }
}

/// <summary>One type the add row offers for a new variable.</summary>
/// <param name="Type">The type, or null to guess it from the name and value.</param>
/// <param name="Label">How the menu names it.</param>
internal sealed record VariableTypeChoice(FieldType? Type, string Label)
{
    /// <summary>A type as the menu names it: its word with a capital, such as "One-time code".</summary>
    internal static string Named(FieldType type) => FieldTypes.Word(type) is var word && word.Length > 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word;

    /// <inheritdoc/>
    public override string ToString() => Label;
}
