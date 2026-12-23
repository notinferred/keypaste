using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// What a paste into a field does, the same in Edit and in New item. One <c>KEY=value</c> line pasted into a field with no name yet names and
/// fills it; several wait here to become a field each or stay one value. Any other text is the field's value, whole.
/// </summary>
/// <remarks>
/// A paste is read into memory that is wiped, and a plain box is given only one line that belongs in it. While the lines wait, the field's masked
/// value holds the whole paste and each line its own; all of it goes when the field does, on Cancel, a closed item or a lock.
/// </remarks>
internal sealed partial class FieldPaste : ObservableObject, IDisposable
{
    private readonly IPastedField _field;
    private readonly SecretField _masked;
    private readonly ClipboardCountdown _clipboard;
    private readonly Action<IReadOnlyList<PastedLine>> _add;

    // The lines a comment was cut from, by name.
    private IReadOnlyList<string> _cut = [];

    // Whether the person kept a paste as one value, after which none is read as lines again.
    private bool _keptWhole;

    /// <param name="field">The field pasted into.</param>
    /// <param name="masked">Its masked value, which every paste is read through.</param>
    /// <param name="clipboard">What a line's value pastes from once it is a field.</param>
    /// <param name="secrets">What hides the lines' values with the form's other secrets.</param>
    /// <param name="add">Gives each line after the first a field of its own, after this one.</param>
    internal FieldPaste(IPastedField field, SecretField masked, ClipboardCountdown clipboard, ShownSecrets secrets, Action<IReadOnlyList<PastedLine>> add)
    {
        _field = field;
        _masked = masked;
        _clipboard = clipboard;
        _add = add;
        Secrets = secrets;
        masked.Pasted += (_, _) => TakeMasked();
        PasteCommand = new AsyncRelayCommand<IBoxPaste>(box => box is null ? Task.CompletedTask : TakeInBoxAsync(box));
        AddCommand = new RelayCommand(Add);
        KeepWholeCommand = new RelayCommand(KeepWhole);
    }

    /// <summary>The lines waiting for a choice, each the field it would become; empty while none wait.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffered), nameof(Summary), nameof(AddLabel), nameof(Reading), nameof(ReadingToWrap), nameof(Spoken))]
    internal partial IReadOnlyList<PastedLine> Lines { get; private set; } = [];

    /// <summary>Whether the review shows, in the field's place.</summary>
    internal bool IsOffered => Lines.Count > 0;

    /// <summary>"3 lines pasted".</summary>
    internal string Summary => UseText.LinesPasted(Lines.Count);

    /// <summary>"Add 3 fields".</summary>
    internal string AddLabel => UseText.AddFields(Lines.Count);

    /// <summary>Which lines had text read as a comment, by name, and what to do about it, never the text; empty when none had.</summary>
    internal string Reading => _cut.Count == 0 ? string.Empty : UseText.ReadingLeftOutCommentIn(_cut);

    /// <summary><see cref="Reading"/> with its names' places to wrap.</summary>
    internal string ReadingToWrap => UseText.NameToWrap(Reading);

    /// <summary>What the review holds, as a screen reader hears it.</summary>
    internal string Spoken => _cut.Count == 0 ? Summary : UseText.StatusThen(Summary, Reading);

    /// <summary>Why Save waits, under the lines, or null.</summary>
    [ObservableProperty]
    internal partial string? Problem { get; private set; }

    /// <summary>What hides the lines' values with the form's other secrets.</summary>
    internal ShownSecrets Secrets { get; }

    /// <summary>A paste asked for in the field's plain box.</summary>
    internal AsyncRelayCommand<IBoxPaste> PasteCommand { get; }

    /// <summary>Add N fields: each line becomes a field of its own, this one the first.</summary>
    internal RelayCommand AddCommand { get; }

    /// <summary>Keep as one value: the paste stays this field's value for the person to name, hidden as a secret when any of its lines reads as one.</summary>
    internal RelayCommand KeepWholeCommand { get; }

    /// <summary>Goes up as lines start to wait, which gives Add N fields the keyboard.</summary>
    [ObservableProperty]
    internal partial int OfferRequests { get; private set; }

    /// <summary>Goes up when a choice is made, which gives the field's name the keyboard.</summary>
    [ObservableProperty]
    internal partial int NameRequests { get; private set; }

    /// <summary>Whether lines still wait, so Save must too; says under them what to choose first.</summary>
    internal bool Refuses()
    {
        // Said anew at each Save, so it scrolls back into view and is read out again.
        Problem = null;
        Problem = IsOffered ? UseText.AddOrKeepFirst(Lines.Count) : null;
        return IsOffered;
    }

    private void TakeMasked()
    {
        if (!Offer(_masked.Compose()))
        {
            _field.GuessType();
        }
    }

    private async Task TakeInBoxAsync(IBoxPaste box)
    {
        using var pasted = await _masked.ReadPlainPasteAsync().ConfigureAwait(true);

        if (pasted is null)
        {
            return;
        }

        var text = new string(pasted.Value);

        if (box.ReplacesAll && Offer(text))
        {
            return;
        }

        // One line is pasted without the line end it was copied with, as a masked box takes it.
        if (!box.TakesLines && !SecretField.HasLines(text.TrimEnd('\r', '\n')))
        {
            text = text.TrimEnd('\r', '\n');
        }

        if (box.TakesLines || !SecretField.HasLines(text))
        {
            box.Insert(text);
        }
        else if (_field.FollowsValue)
        {
            var whole = box.With(text);
            _field.Hold(whole, FieldTypeChoice.KeepingLines(_field.Reads(whole), whole));
        }
        else
        {
            _masked.Say(Strings.ThisFieldKeepsOneLine);
        }
    }

    // Whether the text is KEY=value lines for a field with no name, now taken or waiting.
    private bool Offer(string text)
    {
        if (_keptWhole || !_field.TakesEnvLines || !text.Contains('=', StringComparison.Ordinal)
            || !DotEnv.TryParse(text, out var document) || document.Variables is not { Count: > 0 } variables)
        {
            return false;
        }

        // One line is taken unasked, so it must look like a variable: a padded token or a connection string also reads as a name, an equals sign and more.
        if (variables is [var only] && (!EnvConvention.IsEnvNamedField(only.Key) || only.Value.Trim('=').Length == 0))
        {
            return false;
        }

        IReadOnlyList<PastedLine> lines = [.. variables.Select(variable => new PastedLine(variable.Key, variable.Value, _clipboard))];

        if (lines is [var one])
        {
            _field.Take(one, typing: true);
            one.Dispose();

            // Its value may be masked, so a part read as a comment is not seen to be missing.
            if (document.Notes.Any(IsCut))
            {
                _masked.Say(Strings.ReadingLeftOutComment);
            }

            return true;
        }

        _field.Hold(text, FieldType.Secret);
        Secrets.Start();
        _cut = [.. lines.Where((_, at) => document.Notes.Any(note => IsCut(note) && note.Line == variables[at].Line)).Select(line => line.DisplayName)];
        Lines = lines;
        OfferRequests++;
        return true;

        static bool IsCut(DotEnvNote note) => note.Kind == DotEnvNoteKind.InlineCommentRemoved;
    }

    private void Add()
    {
        if (!IsOffered)
        {
            return;
        }

        _add([.. Lines.Skip(1)]);
        _field.Take(Lines[0], typing: false);
        Forget();
        NameRequests++;
    }

    private void KeepWhole()
    {
        if (!IsOffered)
        {
            return;
        }

        var type = Lines.Any(line => FieldTypeChoice.Masks(line.Guessed) || FieldTypeChoice.Masks(line.Type)) ? FieldType.Secret : FieldType.Note;
        _keptWhole = true;
        Forget();
        _field.Keep(type);
        NameRequests++;
    }

    private void Forget()
    {
        var lines = Lines;
        _cut = [];
        Lines = [];
        Problem = null;

        foreach (var line in lines)
        {
            line.Dispose();
        }
    }

    public void Dispose() => Forget();
}
