using System.Buffers;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What a paste into a text box of one line does: one line goes in, and several are refused with a note, since the box would keep only the first.</summary>
internal sealed class OneLinePaste : ObservableObject, IDisposable
{
    // What a text box of one line cuts a paste at.
    private static readonly SearchValues<char> _lineEnds = SearchValues.Create("\r\n\v\f\u0085\u2028\u2029");

    private readonly SecretField _read;

    internal OneLinePaste(ClipboardCountdown clipboard)
    {
        _read = new SecretField(clipboard);
        _read.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(SecretField.Note))
            {
                OnPropertyChanged(nameof(Note));
            }
        };
        PasteCommand = new AsyncRelayCommand<IBoxPaste>(box => box is null ? Task.CompletedTask : TakeAsync(box));
    }

    /// <summary>A paste asked for in the box.</summary>
    internal AsyncRelayCommand<IBoxPaste> PasteCommand { get; }

    /// <summary>Why the last paste put nothing in the box, or empty.</summary>
    internal string Note => _read.Note;

    /// <summary>Takes the note back, once the box holds something else.</summary>
    internal void Forget() => _read.Say(string.Empty);

    /// <summary>Pastes one line without the line end it was copied with, as a masked box takes it.</summary>
    /// <returns>Whether it was one line; several are left out.</returns>
    internal static bool Insert(IBoxPaste box, string text)
    {
        var line = text[..(text.AsSpan().LastIndexOfAnyExcept(_lineEnds) + 1)];

        if (line.AsSpan().ContainsAny(_lineEnds))
        {
            return false;
        }

        box.Insert(line);
        return true;
    }

    private async Task TakeAsync(IBoxPaste box)
    {
        using var pasted = await _read.ReadPlainPasteAsync().ConfigureAwait(true);

        if (pasted is not null && !Insert(box, new string(pasted.Value)))
        {
            _read.Say(Strings.ThisFieldKeepsOneLine);
        }
    }

    public void Dispose() => _read.Dispose();
}
