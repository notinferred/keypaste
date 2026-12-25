namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// The parts every card's one frame shows, top to bottom: who asks and what for in the header, a headline in the mono and a
/// meta line, the answers, the line saying what Always allow keeps, and the timer (DESIGN's approval card family).
/// </summary>
internal abstract partial class PromptViewModel
{
    /// <summary>The longest headline a card shows before it trims, so nothing a requester names moves the answers (THREATS.md T-2).</summary>
    internal const int HeadlineLength = 48;

    // Instance members because a compiled binding reads the card's model, not a type's constants.
#pragma warning disable CA1822

    /// <summary>An expired card's words as the card binds them.</summary>
    internal string ExpiredWords => ExpiredText;
#pragma warning restore CA1822

    /// <summary>Whether a paired browser asks, which the head marks with a globe rather than the agent mark.</summary>
    internal virtual bool AsksFromBrowser => false;

    /// <summary>Whether an agent asks, which alone gets the agent mark, the ring and the lilac timer.</summary>
    internal bool AsksFromAgent => !AsksFromTerminal && !AsksFromBrowser;

    /// <summary>The head's icon: a terminal's or a browser's; an agent's card draws the agent mark instead.</summary>
    internal string HeadIcon => AsksFromBrowser ? "globe" : "terminal";

    /// <summary>Who the header names: the agent as it named itself, a terminal, or the browser.</summary>
    internal virtual string Who => RequesterAgent.Length > 0 ? Agent : AsksFromTerminal ? "Terminal" : "A request";

    /// <summary>What the requester wants, after its name: "wants a secret", "wants to run a command".</summary>
    internal abstract string Wants { get; }

    /// <summary>The header: "&lt;who&gt; wants to &lt;verb&gt;".</summary>
    internal string Header => $"{Who} {Wants}";

    /// <summary>The headline in the mono: the key, command, project or site the card is about.</summary>
    internal virtual string Headline => string.Empty;

    /// <summary>Whether the card has a headline: a pairing's has its code instead.</summary>
    internal bool HasHeadline => Headline.Length > 0;

    /// <summary>The headline as drawn, cut to <see cref="HeadlineLength"/> characters.</summary>
    internal string HeadlineShown => Headline.Length > HeadlineLength ? string.Concat(Headline.AsSpan(0, HeadlineLength - 1), "…") : Headline;

    /// <summary>What an allow gives the requester, as the card's first fact ("Gives"), or empty where the card says it otherwise.</summary>
    internal virtual string Gives => string.Empty;

    /// <summary>What an allow gives without the agent's name, for when the name and the rest don't fit the fact's one line.</summary>
    internal virtual string GivesUnnamed => string.Empty;

    /// <summary>
    /// The label over the agent's words without its name, for when the name and the rest don't fit one line; a card that says what keypaste
    /// altered or cut in the words gives its own.
    /// </summary>
    internal virtual string SaysUnnamed => ApprovalViewModel.UnnamedSays(string.Empty, string.Empty);

    /// <summary>Whether the card states what an allow gives.</summary>
    internal bool HasGives => Gives.Length > 0;

    /// <summary>Whether the card keeps more facts behind Details, which its footer opens.</summary>
    internal virtual bool HasDetails => false;

    /// <summary>Whether Details is open, showing the facts the card keeps behind it.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    internal partial bool DetailsOpen { get; set; }

    /// <summary>Whether the footer offers Details: the card keeps facts behind it and hasn't expired.</summary>
    internal bool OffersDetails => HasDetails && !IsExpired;

    /// <summary>Whether the card has a footer: Details to open, or an expired card's time and Dismiss, or when a card opened again was asked.</summary>
    internal bool HasFooter => OffersDetails || IsExpired || HasAskedAgo;

    /// <summary>One quiet line under the answers saying what Always allow keeps and how long it lasts, or empty where it is not offered.</summary>
    internal virtual string AlwaysLine => string.Empty;

    internal bool HasAlwaysLine => OffersAlways && AlwaysLine.Length > 0 && !IsExpired;

    /// <summary>The always-allow line for a release, as Always allow lasts says.</summary>
    internal static string AlwaysLineFor(Keypaste.Core.Agents.AlwaysAllowLasts lasts, string agent) =>
        lasts == Keypaste.Core.Agents.AlwaysAllowLasts.UntilLocked
            ? $"Always allow stops asking for {agent} and this key until the vault locks."
            : $"Always allow stops asking for {agent} and this key until you remove it in Limits.";

    partial void OnIsExpiredChanged(bool value)
    {
        OnPropertyChanged(nameof(HasAlwaysLine));
        OnPropertyChanged(nameof(OffersDetails));
        OnPropertyChanged(nameof(HasFooter));
        OnPropertyChanged(nameof(HasAskedAgo));
        OnPropertyChanged(nameof(HasAfterwards));
    }
}
