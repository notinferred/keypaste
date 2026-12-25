using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One of the keys a card lets the person pick from.</summary>
/// <param name="Key">The key.</param>
/// <param name="Used">When it was last used, for one of several values of one key; otherwise nothing.</param>
internal sealed record AgentCardOption(AskedKey Key, string Used)
{
    private const int _placeLength = 14;

    /// <summary>Its title, as the row says it.</summary>
    internal string Title => ShownName.Of(Key.Title);

    /// <summary>Where it is kept and when it was used, at the row's end.</summary>
    internal string Where => string.Join(" · ", ((string[])[Key.Where.Length == 0 ? string.Empty : ShownName.Of(Key.Where, Used.Length > 0 ? _placeLength : ShownName.MaximumLength), Used]).Where(part => part.Length > 0));

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => string.Join(", ", ((string[])[Title, Key.Where.Length == 0 ? string.Empty : $"in {ShownName.Of(Key.Where)}", Used]).Where(part => part.Length > 0));
}
