using System.Globalization;
using Keypaste.Core.Ownership;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One row of Waiting to unlock (GL-130): who waits, named as it names itself, what it asked, and its time left, draining.</summary>
/// <remarks>Its words were sanitized as an item's title is when the request was held (THREATS.md T-1); a row asks nothing.</remarks>
internal sealed partial class WaitingRow : ObservableObject
{
    private readonly DateTimeOffset _expires;

    internal WaitingRow(UnlockWait request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Token = request.Token;
        Requester = request.Requester;
        Asked = request.Asked;
        Vault = request.Vault;
        IsAgent = request.Kind == UnlockWaitKind.Agent;
        IsBrowser = request.Kind == UnlockWaitKind.Browser;
        _expires = request.Expires;
    }

    /// <summary>The vault it waits for.</summary>
    internal string Vault { get; }

    /// <summary>The name of the vault it waits for where the card shows another vault's form, or empty for that vault's own.</summary>
    [ObservableProperty]
    internal partial string Elsewhere { get; set; } = string.Empty;

    /// <summary>Whether an agent waits, which the unlock card marks in the agent's colour; otherwise a terminal or a browser.</summary>
    internal bool IsAgent { get; }

    /// <summary>Whether a paired browser waits, which the card marks with a globe.</summary>
    internal bool IsBrowser { get; }

    /// <summary>Whether a terminal waits, which the card marks with a terminal icon.</summary>
    internal bool IsTerminal => !IsAgent && !IsBrowser;

    /// <summary>What a screen reader says of the row on the unlock card, where the agent mark or terminal icon says who asked.</summary>
    internal string CardSpoken => string.Format(CultureInfo.CurrentCulture, IsAgent ? Resources.Strings.AgentWaitsValue : IsBrowser ? Resources.Strings.BrowserWaitsValue : Resources.Strings.TerminalWaitsValue, Requester, Asked, TimeLeft);

    /// <summary>The request's token, which keeps a row in place while its time drains.</summary>
    internal string Token { get; }

    /// <summary>Who waits, as it names itself.</summary>
    internal string Requester { get; }

    /// <summary>What it asked, as it said it.</summary>
    internal string Asked { get; }

    /// <summary>What a screen reader says of the row.</summary>
    internal string Spoken => $"{Requester}: {Asked}, {TimeLeft} left";

    /// <summary>The time left, as <c>0:42</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken), nameof(CardSpoken))]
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
        TimeLeft = string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        Left = Math.Clamp(100 * left / WaitingToUnlock.Expiry, 0, 100);
    }
}
