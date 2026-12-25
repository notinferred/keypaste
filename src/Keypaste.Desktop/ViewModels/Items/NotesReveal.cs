using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Hidden notes as their eye reads them, while shown.</summary>
/// <param name="read">Reads the notes as they are drawn.</param>
internal sealed class NotesReveal(Func<string> read) : IRevealSource
{
    /// <inheritdoc/>
    public int MaskedLength => EntryFieldRow.MaskWidth;

    /// <inheritdoc/>
    public string? Reveal() => read();

    /// <inheritdoc/>
    public void Conceal()
    {
    }
}
