namespace Keypaste.Desktop.Presentation;

/// <summary>The link Share just made, drawn while its sheet is open. It opens the item by itself, so it is handed out as a secret is.</summary>
internal sealed class MadeLink(string link) : IRevealSource
{
    public int MaskedLength => link.Length;

    public string? Reveal() => link;

    public void Conceal()
    {
    }
}
