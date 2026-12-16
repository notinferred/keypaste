using System.Globalization;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>What a tour card's picture shows: an example of a screen the idea lives on.</summary>
internal enum TourPicture
{
    Items,
    Project,
    Prompt,
    Unlock,
}

/// <summary>How the person left the tour.</summary>
internal enum TourEnd
{
    Skipped,
    Done,
}

/// <summary>One card of the tour: an idea, the words for it, a last line saying where to find it or none, and the screen it is pictured on.</summary>
internal sealed record TourCard(string Title, string Text, string? Hint, TourPicture Picture);

/// <summary>One of the page dots under a card, the current one drawn longer.</summary>
internal sealed record TourDot(bool IsCurrent);

/// <summary>
/// The tour: four ideas, an item, agents asking first, a project and locking, that the person pages through with Back and Next
/// and leaves with Skip, Escape or the last Next: as first run's second step, or from Help › Take the tour.
/// </summary>
internal sealed partial class TourViewModel : ObservableObject
{
    private readonly Action<TourEnd> _ended;
    private readonly Action? _backOut;
    private bool _over;

    /// <param name="ended">Takes the tour away, once, saying how it was left.</param>
    /// <param name="backOut">In first run, where Back on the first card goes; from Help there is no step before it.</param>
    internal TourViewModel(Action<TourEnd> ended, Action? backOut = null)
    {
        ArgumentNullException.ThrowIfNull(ended);
        _ended = ended;
        _backOut = backOut;
    }

    /// <summary>The four cards, in the order the tour shows them.</summary>
    internal static IReadOnlyList<TourCard> Cards =>
    [
        new(Strings.TourItemTitle, Strings.TourItemText, null, TourPicture.Items),
        new(Strings.TourAgentTitle, Strings.TourAgentText, Strings.TourAgentHint, TourPicture.Prompt),
        new(Strings.TourProjectTitle, Strings.TourProjectText, null, TourPicture.Project),
        new(Strings.TourLockTitle, Strings.TourLockText, ShortcutText.LockHint, TourPicture.Unlock),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Card), nameof(Step), nameof(Heard), nameof(IsFirst), nameof(IsLast), nameof(NextLabel), nameof(Dots))]
    [NotifyPropertyChangedFor(nameof(ShowsItems), nameof(ShowsProject), nameof(ShowsPrompt), nameof(ShowsUnlock), nameof(HasHint))]
    [NotifyPropertyChangedFor(nameof(ShowsBack))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    internal partial int Index { get; private set; }

    internal TourCard Card => Cards[Index];

    internal bool HasHint => Card.Hint is not null;

    /// <summary>Where the card is in the tour, such as "1 of 4".</summary>
    internal string Step => string.Create(CultureInfo.CurrentCulture, $"{Index + 1} of {Cards.Count}");

    /// <summary>What a screen reader says of the card as it comes into view: its step, then its title.</summary>
    internal string Heard => $"{Step}, {Card.Title}";

    internal bool IsFirst => Index == 0;

    internal bool IsLast => Index == Cards.Count - 1;

    /// <summary>Next, and Done on the last card where nothing follows the tour.</summary>
    internal string NextLabel => IsLast && _backOut is null ? Strings.Done : Strings.Next;

    /// <summary>Whether Back shows: after the first card, and on it in first run, where it returns to the welcome.</summary>
    internal bool ShowsBack => CanGoBack;

    /// <summary>Shows the last card, as Back from the step after the tour does.</summary>
    internal void ToLast() => Index = Cards.Count - 1;

    internal IReadOnlyList<TourDot> Dots => [.. Cards.Select((_, at) => new TourDot(at == Index))];

    internal bool ShowsItems => Card.Picture == TourPicture.Items;

    internal bool ShowsProject => Card.Picture == TourPicture.Project;

    internal bool ShowsPrompt => Card.Picture == TourPicture.Prompt;

    internal bool ShowsUnlock => Card.Picture == TourPicture.Unlock;

    /// <summary>The next card, or Done on the last.</summary>
    [RelayCommand]
    private void Next()
    {
        if (IsLast)
        {
            End(TourEnd.Done);
            return;
        }

        Index++;
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        if (IsFirst)
        {
            _backOut?.Invoke();
            return;
        }

        Index--;
    }

    private bool CanGoBack => !IsFirst || _backOut is not null;

    /// <summary>Skip tour, and Escape: ends it on any card.</summary>
    [RelayCommand]
    private void Skip() => End(TourEnd.Skipped);

    private void End(TourEnd end)
    {
        if (_over)
        {
            return;
        }

        _over = true;
        _ended(end);
    }
}
