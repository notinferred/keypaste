using Keypaste.Core.Approval;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>A terminal's edit to the held vault, in front of the person at this desktop, answered once.</summary>
internal sealed class TerminalEditViewModel : PromptViewModel
{
    /// <summary>Who the card says is asking: a terminal, which keypaste cannot check.</summary>
    internal static readonly RequesterIdentity Terminal = new("A terminal", null);

    internal TerminalEditViewModel(TerminalEditPrompt prompt)
        : base(Terminal)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        Command = prompt.Command;
        Item = prompt.Item;
        Question = $"Let a terminal change {prompt.Item}?";
        Changes = prompt.Changes;
        DeletesForGood = prompt.DeletesForGood;
    }

    /// <inheritdoc/>
    internal override bool AsksFromTerminal => true;

    internal string Command { get; }

    internal string Item { get; }

    /// <summary>The question, which names the item or environment once.</summary>
    internal string Question { get; }

    /// <inheritdoc/>
    protected override string Asks => $"{Question} {Command}";

    internal IReadOnlyList<string> Changes { get; }

    internal bool DeletesForGood { get; }

    internal string AllowLabel => DeletesForGood ? "Delete for good" : "Change";

    /// <summary>Where the request came from, which never proves the person asked, and what to check, on one line.</summary>
    internal string Warning { get; } = "Any program you run could have sent this. Allow only a change you made.";

    /// <inheritdoc/>
    internal override string Wants => "wants to change a value";

    /// <inheritdoc/>
    internal override string Who => "Terminal";

    /// <inheritdoc/>
    internal override bool HasDetails => true;

    /// <inheritdoc/>
    internal override string Headline => Item;
}
