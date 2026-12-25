namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One of the two values of a key a card asks to switch.</summary>
/// <param name="Label">Which it is.</param>
/// <param name="Used">When it was last used.</param>
internal sealed record AgentCardVersion(string Label, string Used)
{
    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => $"{Label}: {Used}";
}
