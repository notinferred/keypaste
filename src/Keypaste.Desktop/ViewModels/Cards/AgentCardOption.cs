using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One of the keys a card lets the person pick from.</summary>
/// <param name="Key">The key.</param>
internal sealed record AgentCardOption(AskedKey Key)
{
    /// <summary>Its title, as the row says it.</summary>
    internal string Title => ShownName.Of(Key.Title);

    /// <summary>Where it is kept, at the row's end.</summary>
    internal string Where => Key.Where.Length == 0 ? string.Empty : ShownName.Of(Key.Where);

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => Where.Length == 0 ? Title : $"{Title}, in {Where}";
}
