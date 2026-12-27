using Keypaste.Core.Ownership;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop.Prompts;

/// <summary>
/// Tells the person how a save they allowed for an agent ended, where its card was, one notice at a time and without taking the keyboard.
/// A card in front keeps its place, and the notice stands clear of it, so it is never under a press meant for the card.
/// </summary>
/// <param name="clock">What a notice that goes by itself is timed on.</param>
/// <param name="screen">The cards a notice stands clear of.</param>
/// <param name="openKeypaste">Shows keypaste's window.</param>
internal sealed class SaveNotices(TimeProvider clock, SharedPromptScreen screen, Action openKeypaste)
{
    /// <summary>How long the notice of a save that worked stays.</summary>
    internal static readonly TimeSpan SavedStays = TimeSpan.FromSeconds(4);

    // Read and written on the UI thread only.
    private readonly Queue<SaveEnd> _next = [];
    private ITimer? _going;
    private bool _followsCards;

    /// <summary>The notice on screen, or null. Read on the UI thread only.</summary>
    internal SaveNoticeWindow? Shown { get; private set; }

    /// <summary>Says how a save ended. Safe from any thread.</summary>
    /// <param name="end">How it ended.</param>
    internal void Tell(SaveEnd end) => UiThread.Post(() =>
    {
        _next.Enqueue(end);

        // One that says it worked makes way at once; one with more to say waits to be dismissed.
        if (Shown?.DataContext is not SaveNoticeViewModel { Stays: true })
        {
            ShowNext();
        }
    });

    /// <summary>Takes away what was said before a lock; a save the lock came before still says so. Called on the UI thread.</summary>
    internal void Lock()
    {
        var kept = _next.Where(end => end.Locked).ToList();
        _next.Clear();
        kept.ForEach(_next.Enqueue);

        if (Shown?.DataContext is SaveNoticeViewModel { End.Locked: false })
        {
            ShowNext();
        }
    }

    private void ShowNext()
    {
        _going?.Dispose();
        _going = null;
        var before = Shown;
        Shown = null;
        before?.Close();

        if (!_next.TryDequeue(out var end))
        {
            return;
        }

        SaveNoticeWindow? window = null;

        void Dismiss()
        {
            if (window is not null && ReferenceEquals(Shown, window))
            {
                ShowNext();
            }
        }

        SaveNoticeViewModel notice = new(end, Dismiss, openKeypaste);
        window = new SaveNoticeWindow(notice);
        window.Closed += (_, _) => Dismiss();
        window.Resized += (_, _) => Place();
        Shown = window;

        if (!_followsCards)
        {
            _followsCards = true;
            screen.Moved += (_, _) => Place();
        }

        window.Show();
        Place();

        if (!notice.Stays)
        {
            _going = clock.CreateTimer(_ => UiThread.Post(Dismiss), null, SavedStays, Timeout.InfiniteTimeSpan);
        }
    }

    private void Place()
    {
        if (Shown is { } notice)
        {
            CardPlacement.Place(notice, screen.Showing?.Window);
        }
    }
}
