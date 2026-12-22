using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A Note opened to read: its name, its lines, drawn as a revealed value is so no text control publishes them, and what closes it.</summary>
/// <param name="name">The field's name.</param>
/// <param name="text">Its lines, as the pane draws text.</param>
/// <param name="close">Closes it, dropping the lines.</param>
internal sealed class OpenedNote(string name, string text, RelayCommand close) : IRevealSource
{
    private string? _text = text;

    internal string Name { get; } = name;

    internal RelayCommand Close { get; } = close;

    public int MaskedLength => EntryFieldRow.MaskWidth;

    public string? Reveal() => _text;

    public void Conceal() => _text = null;

    /// <summary>Never the lines, so a debugger or a log shows only the name.</summary>
    public override string ToString() => Name;
}
