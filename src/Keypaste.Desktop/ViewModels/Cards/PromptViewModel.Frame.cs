namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>
/// The parts every card's one frame shows, top to bottom: who asks and what for in the header, a headline in the mono and a
/// meta line, the answers and the timer (DESIGN's approval card family).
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

    /// <summary>The mark of the AI tool an agent's card is about, or null for one keypaste doesn't know.</summary>
    internal virtual string? Mark => null;

    /// <summary>What an agent's card says of the tool after its name.</summary>
    internal virtual string HeadMaker => string.Empty;

    /// <summary>Whether the card's head had room for only a part of the agent's name, set by the head. It stays so, since Details then keeps the whole name.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    internal partial bool CutsName { get; private set; }

    /// <summary>The same as the head tells it at each layout, where only a yes counts.</summary>
    internal bool HeadCutsName
    {
        set => CutsName |= value;
    }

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

    /// <summary>Whether the card keeps more facts behind Details, which its footer opens.</summary>
    internal virtual bool HasDetails => false;

    /// <summary>Whether Details is open, showing the facts the card keeps behind it.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    internal partial bool DetailsOpen { get; set; }

    /// <summary>Whether the footer offers Details: the card keeps facts behind it and hasn't expired.</summary>
    internal bool OffersDetails => HasDetails && !IsExpired;

    /// <summary>Whether the card has a footer: Details to open, or an expired card's time and Dismiss, or when a card opened again was asked.</summary>
    internal bool HasFooter => OffersDetails || IsExpired || HasAskedAgo;

    partial void OnIsExpiredChanged(bool value)
    {
        OnPropertyChanged(nameof(OffersDetails));
        OnPropertyChanged(nameof(HasFooter));
        OnPropertyChanged(nameof(HasAskedAgo));
        OnPropertyChanged(nameof(HasAfterwards));
    }
}
