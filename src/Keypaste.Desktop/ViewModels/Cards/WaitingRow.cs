using Keypaste.Core.Ownership;

namespace Keypaste.Desktop.ViewModels.Cards;

/// <summary>One row of Waiting to unlock (GL-130): who waits, named as it names itself, what it asked, and its time left, draining.</summary>
/// <remarks>Its words were sanitized as an item's title is when the request was held (THREATS.md T-1); a row asks nothing.</remarks>
internal sealed partial class WaitingRow : ObservableObject
{
    // How each act a bridge or the browser's relay asks for starts; whatever else an agent asks for is a thing, such as a value.
    private static readonly string[] _acts = ["change ", "run ", "save ", "unlock "];

    private readonly DateTimeOffset _expires;
    private readonly bool _forAThing;

    internal WaitingRow(UnlockWait request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Token = request.Token;
        Requester = request.Requester;
        Asked = request.Asked;
        Vault = request.Vault;
        IsAgent = request.Kind == UnlockWaitKind.Agent;
        IsBrowser = request.Kind == UnlockWaitKind.Browser;
        _forAThing = IsAgent && !_acts.Any(act => Asked.StartsWith(act, StringComparison.Ordinal));
        _expires = request.Expires;
    }

    /// <summary>The vault it waits for.</summary>
    internal string Vault { get; }

    /// <summary>The name of the vault it waits for where the card shows another vault's form, or empty for that vault's own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardElsewhere))]
    internal partial string Elsewhere { get; set; } = string.Empty;

    /// <summary>The other vault's name after the card's sentence, as <c> · Work</c>, or nothing for the card's own vault.</summary>
    internal string CardElsewhere => Elsewhere.Length > 0 ? $" · {Elsewhere}" : string.Empty;

    /// <summary>Whether an agent waits, which the unlock card marks in the agent's colour; otherwise a terminal or a browser.</summary>
    internal bool IsAgent { get; }

    /// <summary>Whether a paired browser waits, which the card marks with a globe.</summary>
    internal bool IsBrowser { get; }

    /// <summary>Whether a terminal waits, which the card marks with a terminal icon.</summary>
    internal bool IsTerminal => !IsAgent && !IsBrowser;

    /// <summary>What a screen reader says of the row on the unlock card: who asked and what, with no time left, as the card shows none.</summary>
    internal string CardSpoken => Resources.UseText.Waits(IsAgent ? Resources.Strings.AgentWaitsValue : IsBrowser ? Resources.Strings.BrowserWaitsValue : Resources.Strings.TerminalWaitsValue, Requester, Asked);

    /// <summary>The request's token, which keeps a row in place while its time drains.</summary>
    internal string Token { get; }

    /// <summary>Who waits, as it names itself.</summary>
    internal string Requester { get; }

    /// <summary>What it asked, as it said it.</summary>
    internal string Asked { get; }

    /// <summary>What a screen reader says of the row.</summary>
    internal string Spoken => $"{Requester}: {Asked}, {TimeLeft} left";

    /// <summary>
    /// The words between who waits and what it asked on the unlock screen: an agent wants a thing, such as a value, or like a browser or a
    /// terminal wants to do what it asked, which starts with its verb.
    /// </summary>
    internal string Wants => _forAThing ? Resources.Strings.AsksFor : Resources.Strings.AsksTo;

    /// <summary>The request in one sentence, as the unlock card says it: "Chrome asked to fill a login on northwind.dev."</summary>
    internal string CardSentence => Resources.UseText.Asked(_forAThing, Requester, Asked);

    /// <summary>The time left in seconds, as <c>42 s</c>; a request waits less than a minute.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken))]
    internal partial string TimeLeft { get; private set; } = string.Empty;

    /// <summary>The share of <see cref="WaitingToUnlock.Expiry"/> left, from 100 down to 0, which the row's bar drains.</summary>
    [ObservableProperty]
    internal partial double Left { get; private set; }

    /// <summary>Counts the row down to <paramref name="now"/>.</summary>
    internal void Tick(DateTimeOffset now)
    {
        var left = _expires - now;

        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        var seconds = (int)Math.Ceiling(left.TotalSeconds);
        TimeLeft = Resources.UseText.SecondsShort(seconds);
        Left = Math.Clamp(100 * left / WaitingToUnlock.Expiry, 0, 100);
    }
}
