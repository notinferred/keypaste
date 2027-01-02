namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>What a card adds while no agent's call waits on it: what follows an allow, and when it was asked once it is opened again from the waiting list.</summary>
internal abstract partial class PromptViewModel
{
    /// <summary>When it was asked, as "Asked 12 minutes ago"; empty the first time a card shows.</summary>
    internal string AskedAgo { get; private set; } = string.Empty;

    /// <summary>What follows an allow, as "Runs when Claude Code asks again"; empty while the agent's own call waits.</summary>
    internal string Afterwards { get; private set; } = string.Empty;

    /// <summary>Both in the one line over the answers.</summary>
    internal string WhileNobodyWaits => string.Join(" · ", new[] { AskedAgo, Afterwards }.Where(words => words.Length > 0));

    /// <summary>Whether that line shows.</summary>
    internal bool HasNobodyWaiting => WhileNobodyWaits.Length > 0 && !IsExpired;

    /// <summary>Says that no agent's call waits on the card. Called before it shows.</summary>
    /// <param name="askedAgo">When it was asked, or empty the first time it shows.</param>
    /// <param name="afterwards">What follows an allow, or empty.</param>
    internal void NobodyWaits(string askedAgo, string afterwards) => (AskedAgo, Afterwards) = (askedAgo, afterwards);

    // Said with the question as the card opens, in the one line a screen reader is told.
    private string NobodyWaitsSpoken => string.Concat(new[] { AskedAgo, Afterwards }.Where(line => line.Length > 0).Select(line => $" {line}."));
}
