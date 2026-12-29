namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A value a cell can take from a list.</summary>
/// <param name="Value">The value.</param>
/// <param name="From">When it was replaced, or the item that holds it.</param>
/// <param name="Use">Puts it in the cell, unsaved.</param>
/// <param name="Shows">Whether it can be shown, which a setup key, a private key and a passkey never are.</param>
internal sealed record ValueChoice(string Value, string From, Action Use, bool Shows)
{
    /// <inheritdoc/>
    public override string ToString() => "a value to choose";
}
