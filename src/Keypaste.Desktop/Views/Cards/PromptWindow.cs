using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>
/// A prompt window whose whole client area is the dialog card and its shadow: no system chrome, titled by its kind of request
/// alone, never a vault, item or agent, since other programs and the system's window lists read titles,
/// moved by dragging the card, drawn inactive while another window has focus, and answered with a denial however it
/// closes. A prompt that answers a request opens, comes forward and is activated with nothing focused, so a keystroke meant
/// for another window answers nothing; Tab's first stop is its value field when one shows, else Deny. Any other window
/// with a Deny starts on it. A claim card answers Escape with Deny wherever focus is; Return and Space press only the focused
/// button, and Return in the value field presses Allow once (<see cref="PromptViewModel.ReturnInField"/>), so with nothing
/// focused they answer nothing, and no key presses a focused allow until the prompt is armed. A key that is down before then, or was
/// pressed in another window or on another control, answers nothing until it is let go and pressed again. A click or a screen reader's invoke
/// presses an allow only once the window has had focus for <see cref="FrontDelay"/> (<see cref="HasBeenInFront"/>); one sooner
/// only brings it forward. A card that leaves the keyboard in the app in use (<see cref="LeavesKeyboard"/>) opens without it, a click
/// counts once the card has stood still for <see cref="StillDelay"/>, and no key but Escape does until the person gave it the keyboard (<see cref="TakesKeys"/>).
/// </summary>
internal abstract class PromptWindow : Window
{
    /// <summary>The transparent band around the card that its shadow is drawn in.</summary>
    private static Thickness ShadowRoom => Token.Of<Thickness>("KpCardShadowRoom");

    /// <summary>What a style selects a prompt by, since every window's style key is <see cref="Window"/>.</summary>
    internal const string Class = "prompt-window";

    private const string _inactive = "inactive";

    /// <summary>
    /// How long the window has focus before a click can press an allow: the click that activates a window, or lands on one
    /// as it appears, reaches it with or just after the activation, on every platform's ordering of the two.
    /// </summary>
    internal static readonly TimeSpan FrontDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// How long a card that leaves the keyboard where it is stands still, drawn, for the same request, before a click can press an allow:
    /// a click already on its way to the app under it answers nothing, and neither does someone clicking on as it appears.
    /// </summary>
    internal static readonly TimeSpan StillDelay = TimeSpan.FromSeconds(1);

    // When the card was last drawn anew, moved or resized, or null until it is drawn.
    private long? _stillSince;
    private int _stills;
    private bool _isPressed;

    // Whether the press under way came before the card had stood still, and whether the person gave the card the keyboard.
    private bool _isTooSoon;
    private bool _isGiven;

    // Ends the wait for the system to hand over the keyboard, and whether it ended with nobody able to say if it did.
    private ITimer? _handOver;
    private bool _isLate;

    // When the window last got focus, on the system clock, or null while it has none.
    private long? _frontSince;

    // Longer after StartOver, since a slow double click's second press lands on what the first one brought, and where another card closed by itself, whose press lands on this one.
    private TimeSpan _frontNeeded = FrontDelay;

    // Arms the card again after StartOver or once it is given the keyboard.
    private ITimer? _rearming;

    // The keys that answer and are down, each with what it was pressed on, or null for one that does nothing until it is let go.
    private readonly Dictionary<Key, object?> _down = [];

    // The keys that were down as the card came, and when it did.
    private HashSet<Key> _before = [];
    private long _cameAt;

    static PromptWindow() => HeldKeys.Track();

    protected PromptWindow()
    {
        OpensOn = ScreenItOpensOn;
        StartMove = BeginMoveDrag;
        Classes.Add(Class);

        // A security prompt keeps its layout under every culture, as ReadingDirection also holds for its text; its copy stays in English.
        FlowDirection = FlowDirection.LeftToRight;

        Opened += (_, _) =>
        {
            // A platform that cannot draw transparency would paint the shadow band black, so the
            // card fills the window instead.
            if (ActualTransparencyLevel == WindowTransparencyLevel.None)
            {
                Classes.Add("opaque");
            }

            (Content as PromptFrame)?.Hold();

            // A window that opens without focus raises no Deactivated, and a press or a bring-forward then activates it.
            Classes.Set(_inactive, !IsActive);

            // A request's prompt starts with nothing focused, so a keystroke meant for another window answers nothing and no focus ring shows.
            // Not while the keyboard stays elsewhere: keypaste's windows share one focus, and its own may be the one in use.
            if (IsActive || !LeavesKeyboard)
            {
                StartFocus();
            }

            StandStill();

            if (IsActive)
            {
                ComeInFront();
            }
        };

        // A person coming back to a prompt starts with nothing focused too, wherever focus was when they left; the window
        // restores the focus it remembers once Activated has run, so this follows it, ahead of any input.
        Activated += (_, _) =>
        {
            Classes.Set(_inactive, false);
            _isGiven &= !_isLate;
            Dispatcher.UIThread.Post(
                () =>
                {
                    // The click that gave a card the keyboard goes on to press its button, which losing the focus would undo.
                    if (!(LeavesKeyboard && _isPressed))
                    {
                        StartFocus();
                    }
                },
                DispatcherPriority.Send);
            ComeInFront();
        };
        Deactivated += (_, _) =>
        {
            Classes.Set(_inactive, true);
            _frontSince = null;
            _isGiven = false;

            // A key let go in another window sends its release there.
            _down.Clear();
            SetInFront(false);
        };

        // Before any focused control sees the key, so a focused allow never sees Return or Space before the prompt is armed.
        AddHandler(KeyDownEvent, OnClaimKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => e.Handled |= EndsPressElsewhere(e) || IgnoresKey(e) || PressesUnarmedAllow(e), RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) => e.Handled |= !IsAnswerable, RoutingStrategies.Tunnel);

        // Before the button sees the press, so a press on an allow too soon after the window got focus never presses it, and
        // one on a card without focus only brings it forward.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _isTooSoon = LeavesKeyboard && !HasStoodStill;

            if (_isTooSoon)
            {
                // Denying is safe a second after the card came, however often it was tried before.
                if (!IsOnDeny(e.Source))
                {
                    StandStill();
                }

                e.Handled = true;
                return;
            }

            _isPressed = true;
            GiveKeyboard();

            if (!HasBeenInFront && IsOnAllow(e.Source))
            {
                e.Handled = true;

                if (!IsActive)
                {
                    TakeKeyboard();
                }
            }
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => _isPressed = false, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        PositionChanged += (_, _) => StandStill();
        Resized += (_, _) => StandStill();
    }

    /// <summary>Whether the card appears without the keyboard, which it gets once it is clicked or asked for; set before it shows.</summary>
    internal bool LeavesKeyboard { get; set; }

    /// <summary>How the card asks for the keyboard, or null for the window's own way.</summary>
    internal Action? AsksForKeyboard { get; set; }

    /// <summary>Whether what is typed lands in the card, or null where the system may never say.</summary>
    internal Func<bool?>? HasKeyboard { get; set; }

    /// <summary>Whether a key may do more than deny: the card has the keyboard, and one that leaves it elsewhere got it from the person.</summary>
    internal bool TakesKeys => IsActive && IsAnswerable;

    private bool IsAnswerable => !LeavesKeyboard || _isGiven;

    /// <summary>
    /// The person clicked the card or asked for it: from a second on, its keys answer, until it loses the keyboard or another takes its place.
    /// A keyboard the system hands over later than <see cref="KeyboardHold.Settled"/> isn't the person's doing, and its keys wait for them again.
    /// </summary>
    internal void GiveKeyboard()
    {
        if (!LeavesKeyboard)
        {
            return;
        }

        var wasGiven = _isGiven;
        (_isGiven, _isLate) = (true, false);
        _handOver?.Dispose();
        _handOver = Clock.CreateTimer(_ => UiThread.Post(EndHandOver), null, KeyboardHold.Settled, Timeout.InfiniteTimeSpan);

        // One the system had put in front already isn't activated again, which would arm it.
        if (!wasGiven && IsActive && DataContext is PromptViewModel prompt)
        {
            ArmAgain(prompt);
        }
    }

    private void EndHandOver()
    {
        var has = HasKeyboard is { } asks ? asks() : IsActive;
        _isLate = has is null;
        _isGiven &= has != false;
    }

    /// <summary>Another card takes its place: its keys wait for the person again.</summary>
    internal void LeaveKeyboard() => _isGiven = false;

    private bool HasStoodStill => _stillSince is { } since && Clock.GetElapsedTime(since) >= StillDelay;

    // Counted from the card's next frame, since a stall can hold it back while clicks still go to what is under it.
    private void StandStill()
    {
        _stillSince = null;
        var still = ++_stills;

        if (LeavesKeyboard && IsVisible)
        {
            RequestAnimationFrame(_ =>
            {
                if (still == _stills)
                {
                    _stillSince = Clock.GetTimestamp();
                }
            });
        }
    }

    private void OnClaimKey(object? sender, KeyEventArgs e)
    {
        if (IsStillDown(e) || IgnoresKey(e) || PressesUnarmedAllow(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && AnswersRequest && !HasFocusedControl && FirstStop() is { } first)
        {
            first.Focus(NavigationMethod.Tab);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None || DataContext is not PromptViewModel { Requester: not null } prompt)
        {
            return;
        }

        if (e.Key == Key.Enter && IsInValueField(e.Source))
        {
            prompt.ReturnInField();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            prompt.Escape();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Whether the window has had focus for <see cref="FrontDelay"/>, or for as long as arming takes after a change of step or on a card that took another's place, so an allow, clicked or invoked, answers. A screen reader's
    /// invoke on Windows moves the focus to the button, which activates the card just before the invoke runs, so the time counts from that activation.
    /// </summary>
    /// <remarks>A card that leaves the keyboard where it is counts from <see cref="StandStill"/> instead, so one click answers it, focused or not.</remarks>
    internal bool HasBeenInFront => LeavesKeyboard ? HasStoodStill : IsActive && _frontSince is { } since && Clock.GetElapsedTime(since) >= _frontNeeded;

    /// <summary>The clock the time in front is counted by; a test gives one it moves itself.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Has an allow wait for as long as arming takes, for a card shown where another closed by itself.</summary>
    internal void TakePlaceOfAnother() => _frontNeeded = PromptViewModel.ArmingDelay;

    private void ComeInFront()
    {
        _frontSince ??= Clock.GetTimestamp();
        SetInFront(true);
    }

    private void SetInFront(bool inFront)
    {
        if (DataContext is PromptViewModel prompt)
        {
            prompt.IsInFront = inFront;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is PromptViewModel prompt)
        {
            prompt.BringToFront = () =>
            {
                // Too soon on a card that leaves the keyboard does nothing, by a screen reader as by a click.
                if (!LeavesKeyboard)
                {
                    BringForward();
                }
            };
            prompt.IsFrontNow = () => HasBeenInFront;
            prompt.LeavesKeyboard = () => LeavesKeyboard;
        }
    }

    /// <summary>Notes the keys that are down as the card takes the keyboard, which were pressed for something else.</summary>
    /// <param name="keys">The keys.</param>
    internal void ComeUnder(IEnumerable<Key> keys) => (_before, _cameAt) = ([.. keys], Clock.GetTimestamp());

    // Whether a key pressed for something else goes on here. Its release may have gone to a window that closed, so a second without it, or another key, which ends any repeat, shows that it was let go.
    private bool ComesFromBefore(Key key)
    {
        var goesOn = _before.Contains(key) && Clock.GetElapsedTime(_cameAt) < PromptViewModel.ArmingDelay;
        _before.Clear();
        return goesOn || MacMenuKeys.IsRepeat();
    }

    // Whether a key that answers repeats, or notes what it was pressed on. A space held in a field still types.
    private bool IsStillDown(KeyEventArgs e)
    {
        var goesOn = ComesFromBefore(e.Key);

        if (e.Key is not (Key.Enter or Key.Space or Key.Escape))
        {
            return false;
        }

        if (goesOn)
        {
            _down.TryAdd(e.Key, null);
        }

        if (_down.ContainsKey(e.Key))
        {
            return e.Key != Key.Space || ButtonOf(e.Source) is not null;
        }

        _down.Add(e.Key, IgnoresKey(e) || PressesUnarmedAllow(e) ? null : e.Source);
        return false;
    }

    // Space presses a button as it is let go, wherever it was pressed.
    private bool EndsPressElsewhere(KeyEventArgs e) =>
        (!_down.Remove(e.Key, out var pressed) || pressed != e.Source) && e.Key == Key.Space && ButtonOf(e.Source) is not null;

    private bool IgnoresKey(KeyEventArgs e) => !IsAnswerable && e.Key != Key.Escape;

    /// <summary>Whether a key would press the focused allow, Return or Space on it, before the prompt is armed.</summary>
    private bool PressesUnarmedAllow(KeyEventArgs e) =>
        e.Key is Key.Enter or Key.Space && DataContext is PromptViewModel { IsArmed: false } && IsOnAllow(e.Source);

    /// <summary>Whether <paramref name="source"/> is the card's value field or inside it.</summary>
    private bool IsInValueField(object? source) =>
        source is Visual visual && this.FindControl<Control>("ValueInput") is { } field && visual.GetSelfAndVisualAncestors().Contains(field);

    /// <summary>Whether <paramref name="source"/> is the Deny button or inside it.</summary>
    private bool IsOnDeny(object? source) =>
        source is Visual visual && this.FindControl<Button>("Deny") is { } deny && visual.GetSelfAndVisualAncestors().Contains(deny);

    /// <summary>Whether <paramref name="source"/> is an allow button or inside one.</summary>
    private bool IsOnAllow(object? source) =>
        DataContext is PromptViewModel prompt && ButtonOf(source) is { } button && prompt.IsAllow(button.Command);

    private static Button? ButtonOf(object? source) => (source as Visual)?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault();

    /// <summary>The working area the prompt must fit: the screen it opens on, as the platform centers it.</summary>
    internal Func<ScreenArea?> OpensOn { get; set; }

    /// <summary>Hands the press that starts a move to the platform's window manager.</summary>
    internal Action<PointerPressedEventArgs> StartMove { get; set; }

    /// <summary>The shadow band around the card as it is drawn, at the card's scale; none where the card fills the window.</summary>
    internal Thickness ShadowBand => (Content as PromptFrame)?.Band ?? default;

    /// <summary>Called once its XAML has loaded. The window's width there is the design's, shadow band included; from here the card holds it and the window follows the card's scale.</summary>
    protected void FrameCard()
    {
        if (Content is Control card)
        {
            card.Width = Width - ShadowRoom.Left - ShadowRoom.Right;
            Width = double.NaN;
            SizeToContent = SizeToContent.WidthAndHeight;
            Content = null;
            Content = new PromptFrame(card, () => OpensOn());
        }
    }

    /// <summary>The main window can be in the tray when this card is the only visible window.</summary>
    internal void WatchCapture(CaptureWarning warning)
    {
        if (Content is PromptFrame frame)
        {
            frame.AddNotice(new CaptureWarningView
            {
                DataContext = warning,
                // A card dragged to the bottom edge can have its shadow band outside the working area.
                Margin = new Thickness(0, 0, 0, ShadowRoom.Bottom),
            });
        }
    }

    private ScreenArea? ScreenItOpensOn() =>
        Screens is { ScreenCount: > 0 } screens && (screens.ScreenFromPoint(Position) ?? screens.Primary) is { } screen ? ScreenArea.Of(screen) : null;

    /// <summary>Raises the window over the others with nothing focused, as it opened.</summary>
    internal void BringForward()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ComeUnder(HeldKeys.Now());
        GiveKeyboard();
        TakeKeyboard();
        StartFocus();
    }

    /// <summary>Brings the window in front with the keyboard, as its platform gives it.</summary>
    protected virtual void TakeKeyboard()
    {
        if (AsksForKeyboard is { } ask)
        {
            ask();
        }
        else
        {
            Activate();
        }
    }

    private bool AnswersRequest => DataContext is PromptViewModel;

    private bool HasFocusedControl => FocusManager?.GetFocusedElement() is Visual focused && focused != this && this.IsVisualAncestorOf(focused);

    /// <summary>
    /// Starts the card's protections over, for a step that asks something else in the same window: nothing is focused, no press counts
    /// until the card arms again, <see cref="PromptViewModel.ArmingDelay"/> from now.
    /// </summary>
    protected void StartOver()
    {
        if (DataContext is not PromptViewModel prompt)
        {
            return;
        }

        _frontSince = IsActive ? Clock.GetTimestamp() : null;
        _frontNeeded = PromptViewModel.ArmingDelay;

        foreach (var key in _down.Keys.ToList())
        {
            _down[key] = null;
        }

        StandStill();
        ArmAgain(prompt);
    }

    private void ArmAgain(PromptViewModel prompt)
    {
        prompt.Disarm();
        var arming = prompt.Arming;
        _rearming?.Dispose();
        _rearming = Clock.CreateTimer(
            _ => UiThread.Post(() =>
            {
                if (TakesKeys)
                {
                    prompt.Arm(arming);
                }
            }),
            null,
            PromptViewModel.ArmingDelay,
            Timeout.InfiniteTimeSpan);
    }

    private void StartFocus()
    {
        if (AnswersRequest)
        {
            FocusManager?.Focus(null);
        }
        else
        {
            this.FindControl<Button>("Deny")?.Focus();
        }
    }

    /// <summary>Where Tab goes from nothing focused: the value field when it shows, else Deny.</summary>
    protected virtual Control? FirstStop() =>
        this.FindControl<Control>("ValueInput") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } field ? field : this.FindControl<Button>("Deny");

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (_isTooSoon)
        {
            return;
        }

        // A press on a prompt behind another window brings it forward and answers nothing, wherever it lands.
        if (!IsActive)
        {
            TakeKeyboard();
        }

        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !IsOnControl(e.GetPosition(this)))
        {
            StartMove(e);
        }
    }

    // A disabled button is skipped by the press's own hit test, which lands on the card behind it; a move started there leaves a window manager's grab to swallow the next press.
    private bool IsOnControl(Point point) =>
        this.InputHitTest(point, enabledElementsOnly: false) is Visual top && top.GetSelfAndVisualAncestors().Any(at => at is Button or ComboBox);

    /// <summary>However the window closes, a request still open is refused, and an expired card leaves the line.</summary>
    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is PromptViewModel prompt)
        {
            prompt.Closed();

            if (prompt.IsExpired)
            {
                prompt.Dismiss?.Invoke();
            }
        }

        _rearming?.Dispose();
        _handOver?.Dispose();
        base.OnClosed(e);
    }
}
