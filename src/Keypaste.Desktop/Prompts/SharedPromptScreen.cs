using Avalonia;
using Avalonia.Input;
using Keypaste.Core.Approval;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Cards;

namespace Keypaste.Desktop.Prompts;

/// <summary>
/// The cards every open vault's channel shares, one shown at a time: the waiting line's current card, which the person
/// steps through with the arrows, so a card brought forward or asked about is the one in front of the person, whichever
/// vault asked.
/// </summary>
/// <remarks>
/// A card is shown where cards open on this system (<see cref="CardPlacement"/>), or where the person last moved one, and
/// arms again each time it is shown, a switch in the line included (DESIGN, Arming). The others stay hidden, their requests'
/// windows running from their turns as the line started them.
/// </remarks>
internal sealed class SharedPromptScreen : IPromptScreen
{
    // How soon after a card shows keypaste's own window taking the focus is the system handing it back, not the person's choice.
    private static readonly TimeSpan _focusBack = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _clock;
    private readonly List<WindowApprovalChannel.Showing> _cards = [];

    // Where the person moved the last card shown, so the next opens there; read and written on the UI thread only.
    private PixelPoint? _moved;
    private PixelPoint? _placed;
    private long _shownAt;

    // When the card in front last closed without the person, under a press they may have begun.
    private long? _closedByItselfAt;

    // The keys down when a card last came or went, read before it goes, since its window then forgets them.
    private IReadOnlyCollection<Key> _down = [];
    private long _downAt;

    // The app a card that left it the keyboard took it from, and the request the person stepped to from a card that has it.
    private nint _earlier;
    private PromptTurns.Entry? _steppedTo;

    // Requests asked on any thread whose cards the UI thread has not yet taken up.
    internal int Queued;

    /// <param name="clock">The clock the arming delay runs on.</param>
    /// <param name="turns">The one line every open vault's requests wait their turn in, or null for cards shown as they come.</param>
    internal SharedPromptScreen(TimeProvider clock, PromptTurns? turns = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        Turns = turns;

        if (turns is not null)
        {
            turns.Changed += (_, _) => UiThread.Post(Sync);
        }
    }

    /// <summary>The one line every open vault's requests wait their turn in, or null for cards shown as they come.</summary>
    internal PromptTurns? Turns { get; }

    internal CaptureWarning? CaptureWarning { get; init; }

    /// <summary>How this system says who has the keyboard, for a card's box to look ready only while it lands there.</summary>
    internal IWindowKeyboard Keyboard { get; init; } = new SystemWindowKeyboard();

    /// <summary>Whether a card leaves the keyboard in the app in use as it appears, read as each one is made.</summary>
    internal Func<bool> LeavesKeyboard { get; init; } = () => false;

    /// <summary>The keys that bring a waiting card forward from any app, or null while there are none.</summary>
    internal Func<string?> AnswerKeys { get; init; } = () => null;

    /// <summary>Raised on the UI thread once another card, or none, is in front, or the one in front is placed again.</summary>
    internal event EventHandler? Moved;

    /// <summary>The card in front of the person, or null. Read and written on the UI thread only.</summary>
    internal WindowApprovalChannel.Showing? Showing { get; private set; }

    /// <inheritdoc/>
    public bool IsAsking => Volatile.Read(ref Queued) > 0 || Showing is { Request.IsAnswered: false };

    /// <summary>Takes up a card whose window is made, and shows it if it is the line's current one. Called on the UI thread.</summary>
    internal void Add(WindowApprovalChannel.Showing card)
    {
        UiThread.VerifyAccess();
        if (CaptureWarning is { } warning)
        {
            card.Window.WatchCapture(warning);
        }

        _ = new KeyboardHold(card.Window, () => Keyboard, _clock);
        card.Request.StepLine = by =>
        {
            var hasKeyboard = card.Window.TakesKeys;

            if (Turns?.Step(by) == true && hasKeyboard)
            {
                _steppedTo = Turns.Current;
            }
        };

        if (card.Window.LeavesKeyboard)
        {
            card.Window.AsksForKeyboard = () => Keyboard.Take(card.Window);
            card.Window.HasKeyboard = () => Keyboard.Holds(card.Window) ? true : Keyboard.KeysProveIt ? null : false;

            // Read again, as a Mac can still name the app in use while the card is given the keyboard.
            card.Window.Activated += (_, _) => NoteInUse(Keyboard.InUse());
            card.Window.Closing += (_, _) => GiveBack(card.Window);
        }

        card.Window.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;

        // Placed again once its size is known, and as Details opens it taller, so a card on the bottom edge keeps its foot there.
        card.Window.Resized += (_, _) =>
        {
            if (_moved is null && ReferenceEquals(Showing, card))
            {
                Place(card);
            }
        };

        _cards.Add(card);
        Sync();
    }

    /// <summary>Lets go of <paramref name="request"/>'s card as it comes down. Called on the UI thread.</summary>
    internal void Forget(PromptViewModel request)
    {
        if (_cards.Find(card => ReferenceEquals(card.Request, request)) is not { } card)
        {
            return;
        }

        _cards.Remove(card);

        if (ReferenceEquals(Showing, card))
        {
            NoteKeysDown();
            Remember(card);
            NoteItsEnd(card);
            Showing = null;
            Moved?.Invoke(this, EventArgs.Empty);
        }

        // A card moved by the person sets where the next opens only while the line lasts.
        if (_cards.Count == 0 && Volatile.Read(ref Queued) == 0 && Turns?.Current is null)
        {
            _moved = null;
        }

        Sync();
    }

    /// <inheritdoc/>
    /// <remarks>The allows arm again <see cref="PromptViewModel.ArmingDelay"/> later.</remarks>
    public bool BringForward()
    {
        UiThread.VerifyAccess();

        if (Showing is not { } showing || showing.Request.IsAnswered)
        {
            return false;
        }

        showing.Request.Disarm();
        showing.Window.BringForward();
        _ = ArmAsync(showing.Request, showing.Window, showing.Withdrawn);
        return true;
    }

    /// <summary>Arms the card a second from now, unless it has been disarmed since or has not got focus, when its activation arms it a second after that.</summary>
    internal async Task ArmAsync(PromptViewModel request, PromptWindow window, CancellationToken cancellationToken)
    {
        var arming = request.Arming;

        try
        {
            await Task.Delay(PromptViewModel.ArmingDelay, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        UiThread.Post(() =>
        {
            if (window.TakesKeys)
            {
                request.Arm(arming);
            }
        });
    }

    private void NoteKeysDown()
    {
        if (HeldKeys.Now() is { Count: > 0 } down)
        {
            (_down, _downAt) = (down, _clock.GetTimestamp());
        }
    }

    private void NoteItsEnd(WindowApprovalChannel.Showing card)
    {
        // One that stayed up saying it ended goes at the person's own press.
        if (card.Request is { WasWithdrawn: true, IsExpired: false })
        {
            _closedByItselfAt = _clock.GetTimestamp();
        }
    }

    // Shows the line's current card and hides the rest, each saying its place; a card with no place in a line shows as it comes.
    private void Sync()
    {
        NoteKeysDown();
        var current = Turns?.Current;
        var front = _cards.Find(card => card.Entry is null || ReferenceEquals(card.Entry, current))
            ?? (current is null ? _cards.FirstOrDefault() : null);

        List<WindowApprovalChannel.Showing> gone = [];

        foreach (var card in _cards)
        {
            if (card.Entry is { } entry && Turns is { } line)
            {
                var (place, count) = line.PlaceOf(entry);
                card.Request.InLine(place, count);

                // An expired card whose place a lock took away comes down.
                if (place == 0 && card.Request.IsExpired)
                {
                    gone.Add(card);
                }
            }
        }

        if (gone.Count > 0)
        {
            foreach (var card in gone)
            {
                card.Request.Dismiss?.Invoke();
            }

            return;
        }

        if (Showing is { } shown && !ReferenceEquals(shown, front))
        {
            Remember(shown);
            NoteItsEnd(shown);
            shown.Request.Disarm();

            if (shown.Window.LeavesKeyboard && _steppedTo is null)
            {
                GiveBack(shown.Window);
            }

            shown.Window.LeaveKeyboard();
            shown.Window.Hide();
            Showing = null;
        }

        if (front is null || ReferenceEquals(Showing, front))
        {
            return;
        }

        Showing = front;
        front.Request.Disarm();

        if (_closedByItselfAt is { } closed && _clock.GetElapsedTime(closed) < PromptViewModel.ArmingDelay)
        {
            front.Request.TakePlaceOfAnother(_clock);
            front.Window.TakePlaceOfAnother();
        }

        // Its time in front is counted by the clock that arms it, so an allow and a key answer by one time.
        front.Window.Clock = _clock;
        Place(front);
        front.Window.ComeUnder(_clock.GetElapsedTime(_downAt) < PromptViewModel.ArmingDelay ? _down : []);

        // What the person asked for themselves has the keyboard, once: a card from the list, or the one they stepped to.
        var isAskedFor = front.IsAskedFor || (front.Entry is { } shownEntry && ReferenceEquals(shownEntry, _steppedTo));
        front.IsAskedFor = false;
        _steppedTo = null;

        if (front.Window.LeavesKeyboard)
        {
            NoteInUse(Keyboard.InUse());
            Keyboard.ShowAside(front.Window, app => NoteInUse(app));

            if (isAskedFor)
            {
                front.Window.GiveKeyboard();
                Keyboard.Take(front.Window);
            }
        }
        else
        {
            front.Window.Show();
            front.Window.Activate();
        }

        _ = ArmAsync(front.Request, front.Window, front.Withdrawn);
        _shownAt = _clock.GetTimestamp();
    }

    /// <summary>
    /// Gives the card just shown the focus back from keypaste's own window, still disarmed, when that window takes it as the
    /// card appears, as it does when a Touch ID or Windows Hello sheet that unlocked the vault for the request closes. A card that leaves the
    /// keyboard where it is leaves it there too.
    /// Called on the UI thread as keypaste's window gains focus.
    /// </summary>
    /// <returns>Whether the card took the focus.</returns>
    internal bool ReclaimFocus()
    {
        if (Showing is not { Window.LeavesKeyboard: false } card || card.Request.IsAnswered || card.Window.IsActive || _clock.GetElapsedTime(_shownAt) > _focusBack)
        {
            return false;
        }

        card.Request.Disarm();
        card.Window.Activate();
        return true;
    }

    // keypaste's own window, or none that can be told, is no app to go back to.
    private void NoteInUse(nint? inUse)
    {
        if (inUse is { } app and not 0)
        {
            _earlier = app;
        }
    }

    private void GiveBack(PromptWindow card)
    {
        if (Keyboard.Holds(card))
        {
            Keyboard.GiveBack(_earlier);
        }
    }

    private void Place(WindowApprovalChannel.Showing card)
    {
        if (_moved is { } moved)
        {
            card.Window.Position = moved;
        }
        else
        {
            CardPlacement.Place(card.Window);
        }

        _placed = card.Window.Position;
        Moved?.Invoke(this, EventArgs.Empty);
    }

    // A card the person dragged away from where it opened sets where the next opens.
    private void Remember(WindowApprovalChannel.Showing card)
    {
        if (_placed is { } placed && card.Window.Position != placed)
        {
            _moved = card.Window.Position;
        }
    }
}
