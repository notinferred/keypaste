using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.ViewModels.Vaults;

namespace Keypaste.Desktop.Views.Cards;

/// <summary>
/// The unlock card: a locked vault's unlock that a request puts in the corner of the screen where
/// keypaste's menu bar or tray icon is, over whatever app is in front, without bringing keypaste's window forward. It takes the keyboard at once,
/// so the master password goes into keypaste only, never the window that asked, but takes no key until <see cref="ArmingDelay"/> has passed
/// with none typed, so typing already under way answers nothing and no end of it is left in the box (THREATS.md T-7). Its password field is
/// disabled until then, and whenever the system has the keyboard elsewhere (<see cref="KeyboardHold"/>), so the box looks ready only while what
/// is typed lands in it. As it closes the keyboard goes back to the app the person was in. It is a second view on the vault's own unlock form.
/// </summary>
internal sealed partial class UnlockCardWindow : PromptWindow
{
    /// <summary>How long the card has the keyboard with no key typed before it takes one, as every prompt card waits (THREATS.md T-2, T-11).</summary>
    internal static readonly TimeSpan ArmingDelay = TimeSpan.FromSeconds(1);

    private const string _arming = "arming";

    private readonly TimeProvider _clock;
    private readonly KeyboardHold _hold;
    private UnlockViewModel? _form;
    private ITimer? _armTimer;
    private int _waits;
    private nint _earlier;
    private bool _asksSystem;
    private long? _shownAt;
    private long? _rowPressedAt;
    private ITimer? _firstSecond;
    private PixelPoint? _placed;

    public UnlockCardWindow()
        : this(TimeProvider.System)
    {
    }

    internal UnlockCardWindow(TimeProvider clock)
    {
        _clock = clock;
        _hold = new KeyboardHold(this, () => Keyboard, clock);
        _hold.Changed += (_, _) => OnKeyboard();
        AvaloniaXamlLoader.Load(this);
        FrameCard();

        var password = PasswordField;
        // Return only unlocks: Touch ID and Windows Hello ask at a press of their own button, or at once for a paired browser (THREATS.md T-7, T-69).
        password.Submitted += (_, _) => _form?.UnlockCommand.Press();

        Hold(true);
        Opened += (_, _) =>
        {
            Place();
            _shownAt = _clock.GetTimestamp();
            _firstSecond = _clock.CreateTimer(_ => UiThread.Post(ShowPrompt), null, ArmingDelay, Timeout.InfiniteTimeSpan);
        };
        Resized += (_, _) => Place();
        // Read again, as a Mac can still name the app left before while the card loses the keyboard.
        Activated += (_, _) => NoteInUse();
        Deactivated += (_, _) =>
        {
            Disarm();

            // Windows Hello's own window is no app to go back to.
            if (!_asksSystem)
            {
                _earlier = Keyboard.InUse();
            }
        };
        Closing += (_, _) =>
        {
            if (_hold.Look())
            {
                Keyboard.GiveBack(_earlier);
            }
        };

        // Before the field sees it, so nothing typed before the card is ready lands in it.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) =>
        {
            if (!IsArmed)
            {
                Wait();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        AddHandler(PointerPressedEvent, OnPasswordRowPressed, RoutingStrategies.Tunnel);

        // A press on a button as the card appears, or before it has had focus a moment, only brings it forward.
        AddHandler(PointerPressedEvent, (_, e) => e.Handled |= (!IsArmed || !HasBeenInFront) && IsOnButton(e.Source), RoutingStrategies.Tunnel);
        this.FindControl<Button>("CardQuickUnlock")!.Click += (_, _) => _asksSystem = true;

        this.FindControl<Button>("CardDismiss")!.Click += (_, _) => Close();
        DataContextChanged += (_, _) => Follow(DataContext as UnlockViewModel);
        Closed += (_, _) =>
        {
            Follow(null);
            _armTimer?.Dispose();
            _firstSecond?.Dispose();
        };
    }

    internal UnlockCardWindow(UnlockViewModel form, TimeProvider clock)
        : this(clock) => DataContext = form;

    /// <summary>Whether every request the card was for left unanswered, so it says "Expired, nothing was given" until dismissed.</summary>
    internal bool IsExpired { get; private set; }

    /// <summary>Whether the card takes keys: it has had the keyboard for <see cref="ArmingDelay"/> with none typed.</summary>
    internal bool IsArmed { get; private set; }

    /// <summary>How the card takes the keyboard on this system, and gives it back.</summary>
    internal IWindowKeyboard Keyboard { get; init; } = new SystemWindowKeyboard();

    /// <summary>Shows the card over the app in use, remembered to be given the keyboard back, or the one <paramref name="replaced"/> remembered.</summary>
    /// <param name="replaced">The card this one takes the place of, still up so the keyboard passes from one to the other.</param>
    internal void ShowOver(UnlockCardWindow? replaced = null)
    {
        _earlier = Keyboard.InUse() is var inUse and not 0 ? inUse : replaced?._earlier ?? 0;
        Keyboard.Show(this, NoteInUse);
    }

    /// <summary>Asks Touch ID or Windows Hello with no press on the card, for a request that was the person's own click in their paired browser.</summary>
    internal void AskSystemAtOnce()
    {
        if (_form is { AsksQuickUnlockAtOnce: true } form)
        {
            _asksSystem = true;
            form.AskQuickUnlockAtOnce();
        }
    }

    protected override void TakeKeyboard() => Keyboard.Take(this);

    private MaskedInput PasswordField => this.FindControl<MaskedInput>("Password")!;

    // Placed again as its size changes, so a card on the bottom edge keeps its foot there, until the person moves it.
    private void Place()
    {
        if (_placed is not { } placed || placed == Position)
        {
            CardPlacement.Place(this);
            _placed = Position;
        }
    }

    // The app a press on the card, or the system, takes the keyboard from; keypaste's own or none tells nothing.
    private void NoteInUse()
    {
        if (!_asksSystem && Keyboard.InUse() is var inUse and not 0)
        {
            _earlier = inUse;
        }
    }

    private bool IsPastFirstSecond => _shownAt is { } shown && _clock.GetElapsedTime(shown) >= ArmingDelay;

    private void OnKeyboard()
    {
        ShowPrompt();

        if (!_hold.IsHeld)
        {
            return;
        }

        // An X11 window manager gives the keyboard only after the press that asks for it.
        if (_rowPressedAt is { } pressed && _clock.GetElapsedTime(pressed) < ArmingDelay)
        {
            Arm();
        }
        else
        {
            Wait();
        }
    }

    // Past the card's first second a press on the password's row is the person choosing the card, so what they type next is meant for it (THREATS.md T-7).
    private void OnPasswordRowPressed(object? sender, PointerPressedEventArgs e)
    {
        var row = this.FindControl<Control>("CardPasswordRow")!;

        if (IsArmed || !IsPastFirstSecond || !row.IsEffectivelyVisible || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || !new Rect(row.Bounds.Size).Contains(e.GetPosition(row)))
        {
            return;
        }

        e.Handled = true;
        _rowPressedAt = _clock.GetTimestamp();

        if (_hold.LookOften())
        {
            Arm();
        }
        else
        {
            TakeKeyboard();
        }
    }

    // Once the first second is over and the system still keeps the keyboard elsewhere, the line over the box says to click first.
    private void ShowPrompt()
    {
        if (_form is { } form)
        {
            form.CardAwaitsClick = IsPastFirstSecond && !_hold.IsHeld && !_asksSystem;
        }
    }

    // Counted again from every key that comes too soon, so typing under way is left out to its end, one held up by a stall included.
    private void Wait()
    {
        if (IsArmed)
        {
            return;
        }

        _armTimer?.Dispose();
        var wait = ++_waits;
        _armTimer = _clock.CreateTimer(_ => UiThread.PostAfterInput(() => Armed(wait)), null, ArmingDelay, Timeout.InfiniteTimeSpan);
    }

    // A second counted from an earlier key or focus arms nothing.
    private void Armed(int wait)
    {
        if (wait != _waits || _armTimer is null)
        {
            return;
        }

        _armTimer.Dispose();
        _armTimer = null;

        if (_hold.Look())
        {
            Arm();
        }
    }

    private void Arm()
    {
        if (IsArmed)
        {
            return;
        }

        _armTimer?.Dispose();
        _armTimer = null;
        _rowPressedAt = null;
        IsArmed = true;
        Hold(false);
        PasswordField.Focus();
    }

    // Each time the card gains focus again it waits its second again.
    private void Disarm()
    {
        _armTimer?.Dispose();
        _armTimer = null;
        _rowPressedAt = null;
        IsArmed = false;
        Hold(true);
    }

    // Held, the card's field and buttons are disabled, so the box looks as it is and neither a click nor a screen reader's invoke presses a button before the card has armed.
    private void Hold(bool held)
    {
        this.FindControl<Border>("Card")!.Classes.Set(_arming, held);

        foreach (var name in (string[])["CardPasswordRow", "CardQuickUnlock", "CardUnlock", "CardDismiss"])
        {
            this.FindControl<Control>(name)!.IsEnabled = !held;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!IsArmed)
        {
            Wait();
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Escape || (IsExpired && e.Key == Key.Enter)) && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Close();
        }
    }

    private static bool IsOnButton(object? source) =>
        source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<Button>().Any();

    private void Follow(UnlockViewModel? form)
    {
        if (_form is not null)
        {
            _form.PropertyChanged -= OnFormChanged;
            _form.CardAwaitsClick = false;
        }

        _form = form;

        if (_form is not null)
        {
            _form.PropertyChanged += OnFormChanged;
            ShowWho(_form);
        }
    }

    // Rows leaving because the vault opened close the card; rows leaving unanswered leave it saying so, and a new request brings it back.
    private void OnFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UnlockViewModel.Busy) && _asksSystem && _form is { Busy: false, IsVaultUnlocked: false })
        {
            _asksSystem = false;

            // The system's own prompt had the keyboard, and refused there the person types the password next, unless they went to another app.
            if (Keyboard.InUse() is var inUse && (inUse == 0 || inUse == _earlier))
            {
                TakeKeyboard();
            }

            ShowPrompt();
        }

        if (e.PropertyName != nameof(UnlockViewModel.HasWaitingAnywhere) || _form is not { } form)
        {
            return;
        }

        if (form.HasWaitingAnywhere)
        {
            ShowWho(form);
            ShowExpired(false);
        }
        else if (form.IsVaultUnlocked)
        {
            Close();
        }
        else
        {
            ShowExpired(true);
        }
    }

    // An agent among the requests gives the card the agent ring, as an agent's approval card has; terminals and browsers keep the plain one, and an expired card keeps the ring it had.
    private void ShowWho(UnlockViewModel form) =>
        this.FindControl<Border>("Card")!.Classes.Set("agent", form.WaitingAnywhere.Any(row => row.IsAgent));

    private void ShowExpired(bool expired)
    {
        if (IsExpired == expired)
        {
            return;
        }

        IsExpired = expired;
        this.FindControl<Control>("Live")!.IsVisible = !expired;
        this.FindControl<Control>("ExpiredPanel")!.IsVisible = expired;
        Announcer.SetSays(this.FindControl<Control>("ExpiredText")!, expired ? Keypaste.Desktop.Resources.Strings.ExpiredNothingWasGiven : null);
    }
}
