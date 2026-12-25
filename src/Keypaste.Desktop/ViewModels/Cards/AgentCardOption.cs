using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One of the keys a card lets the person pick from.</summary>
/// <param name="Row">What its row says.</param>
/// <param name="Used">When it was last used, for one of several values of one key; otherwise nothing.</param>
internal sealed record AgentCardOption(AskRow Row, string Used)
{
    /// <summary>The key.</summary>
    internal AskedKey Key => Row.Key;

    /// <summary>What it goes by.</summary>
    internal string Title => Row.Name;

    /// <summary>Where it is kept and when it was used, at the row's end.</summary>
    internal string Where => Used.Length == 0 ? Row.Place : $"{Row.Place} · {Used}";

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => Used.Length == 0 ? $"{Title}, in {Row.Place}" : $"{Title}, in {Row.Place}, {Used}";
}
