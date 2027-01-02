using System.Collections.ObjectModel;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One line of Waiting for you for several requests of one tool that had no card, since the person denied or left enough of its cards. It opens to each, which is answered by itself.</summary>
internal sealed partial class WaitingGroup : ObservableObject
{
    /// <param name="source">The vault's gate and who asks there, which every request in it shares.</param>
    internal WaitingGroup(object source)
    {
        Source = source;
        TurnCommand = new RelayCommand(() => IsOpen = !IsOpen);
    }

    /// <summary>What a request has to share to be in it.</summary>
    internal object Source { get; }

    /// <summary>Its requests, the oldest first.</summary>
    internal ObservableCollection<UnansweredRow> Rows { get; } = [];

    /// <summary>Whether its requests show under it.</summary>
    [ObservableProperty]
    internal partial bool IsOpen { get; private set; }

    /// <summary>The mark of the tool that asks, or null where they have none in common.</summary>
    [ObservableProperty]
    internal partial string? Mark { get; private set; }

    /// <summary>How many different requests it holds, in words.</summary>
    [ObservableProperty]
    internal partial string Asks { get; private set; } = string.Empty;

    /// <summary>Who asks, and the vault where several are open.</summary>
    [ObservableProperty]
    internal partial string From { get; private set; } = string.Empty;

    /// <summary>When one of them was last asked.</summary>
    [ObservableProperty]
    internal partial string When { get; private set; } = string.Empty;

    /// <summary>What a screen reader says of the line, once; whether it is open is the button's to say.</summary>
    [ObservableProperty]
    internal partial string Spoken { get; private set; } = string.Empty;

    /// <summary>Shows its requests, or hides them.</summary>
    internal RelayCommand TurnCommand { get; }

    /// <summary>What the requests without a card share that go on one line.</summary>
    internal static object SourceOf(UnansweredRequest request) => (request.Gate, request.Question.Caller);

    /// <summary>Words the line by its rows, as of <paramref name="now"/>.</summary>
    internal void Tick(DateTimeOffset now)
    {
        var last = Rows.Max(row => row.Request.Question.LastAttempted);
        var names = Rows.Select(row => row.From).Distinct(StringComparer.Ordinal).ToList();
        var vault = Rows[0].Request.Vault;
        Mark = Rows.Select(row => row.Mark).Distinct(StringComparer.Ordinal).ToList() is [{ } shared] ? shared : null;
        Asks = WaitingWords.Different(Rows.Count);
        From = names is [var only] ? only : vault is null ? WaitingWords.NotConnected : $"{WaitingWords.NotConnected} · {vault}";
        When = $"last {WaitingWords.Age(last, now)}";
        Spoken = $"{Asks}, {From}, last {Resources.UseText.AgoInWords(last, now)}";
    }
}
