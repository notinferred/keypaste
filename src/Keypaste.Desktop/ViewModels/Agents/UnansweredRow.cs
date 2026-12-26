using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One line of Waiting for you: what is asked, who asks and how long ago. Its names were sanitized for its card; it holds no value.</summary>
internal sealed partial class UnansweredRow : ObservableObject
{
    private readonly Action? _bringForward;

    /// <param name="request">The request.</param>
    /// <param name="now">The time its age is counted to.</param>
    /// <param name="bringForward">Brings the card on screen forward, for a press while this one's is up.</param>
    internal UnansweredRow(UnansweredRequest request, DateTimeOffset now, Action? bringForward = null)
    {
        Request = request;
        _bringForward = bringForward;
        Words = WaitingWords.Asks(request.Question.Question.Ask);
        Asks = Word.Join(Words);
        Mark = WaitingWords.Mark(request.Question.Question.Ask);
        Who = WaitingWords.Who(request.Question.Question.Ask);
        OpenCommand = new AsyncRelayCommand(OpenAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        Tick(now);
    }

    internal UnansweredRequest Request { get; }

    /// <summary>Whether its card is up again, where the waiting line counts it.</summary>
    internal bool IsUp { get; private set; }

    /// <summary>What it asks, its names apart.</summary>
    internal IReadOnlyList<Word> Words { get; }

    /// <summary>The mark of the tool that asks, or null for the plain icon.</summary>
    internal string? Mark { get; }

    /// <summary>What it asks, in one line.</summary>
    internal string Asks { get; }

    /// <summary>Who asks, named as the Agents page names it.</summary>
    internal string Who { get; }

    /// <summary>The line under it: who, the vault where several are open, and how long ago.</summary>
    [ObservableProperty]
    internal partial string Line { get; private set; } = string.Empty;

    /// <summary>What a screen reader says of the row, once.</summary>
    [ObservableProperty]
    internal partial string Spoken { get; private set; } = string.Empty;

    /// <summary>Shows its card again, or brings it forward while it is up.</summary>
    internal AsyncRelayCommand OpenCommand { get; }

    private async Task OpenAsync()
    {
        if (IsUp)
        {
            _bringForward?.Invoke();
            return;
        }

        IsUp = true;

        try
        {
            await Request.OpenAsync();
        }
        finally
        {
            IsUp = false;
        }
    }

    /// <summary>Counts how long ago it was asked, to <paramref name="now"/>.</summary>
    internal void Tick(DateTimeOffset now)
    {
        var from = Request.Vault is { } vault ? $"{Who} · {vault}" : Who;
        Line = $"{from} · {WaitingWords.Age(now - Request.Question.Asked)}";
        Spoken = $"{Asks}, {from}, {UseText.AgoInWords(Request.Question.Asked, now)}";
    }
}
