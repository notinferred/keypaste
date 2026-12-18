using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A Note opened to read: its name, its lines, drawn as a revealed value is so no text control publishes them, and what closes it.</summary>
/// <param name="Name">The field's name.</param>
/// <param name="Text">Its lines, as the pane draws text.</param>
/// <param name="Close">Closes it, dropping the lines.</param>
internal sealed record OpenedNote(string Name, string Text, RelayCommand Close) : IRevealSource
{
    public int MaskedLength => EntryFieldRow.MaskWidth;

    public string? Reveal() => Text;

    public void Conceal()
    {
    }

    /// <summary>Never the lines, so a debugger or a log shows only the name.</summary>
    public override string ToString() => Name;
}
