using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

/// <summary>
/// The unlock card: a locked vault's unlock that an agent's or a terminal's request puts in the corner of the screen where
/// keypaste's menu bar or tray icon is, over whatever app is in front, without bringing keypaste's window forward. It takes the keyboard
/// with its password field focused, but takes no key for <see cref="ArmingDelay"/>, so typing already under way answers nothing, and the
/// master password goes into keypaste only, never the window that asked (THREATS.md T-7). It is a second view on the vault's own unlock form.
/// </summary>
internal sealed partial class UnlockCardWindow : PromptWindow
{
    /// <summary>How long after it takes focus the card takes no key, as every prompt card waits (THREATS.md T-2, T-11).</summary>
    internal static readonly TimeSpan ArmingDelay = TimeSpan.FromSeconds(1);

    // How far the card's edge sits from the screen's edges, and the shadow band the window draws around it.
    private const double _screenGap = 8;
    private const double _shadowBand = 24;
    private const string _arming = "arming";

    // The card's dark values, a blue-black ground under cooler text than the app's grey Dark, held over the theme tokens in Dark alone; light and high contrast keep the app's.
    private static readonly (string Key, Color Color)[] _designDark =
    [
        ("KpBgCard", Color.Parse("#0b111c")),
        ("KpBorderSubtle", Color.Parse("#17FFFFFF")),
        ("KpTextPrimary", Color.Parse("#e6ebf3")),
        ("KpTextMuted", Color.Parse("#8a96a8")),
        ("KpTextDisabled", Color.Parse("#5d6878")),
        ("KpAccent", Color.Parse("#4b93ff")),
        ("KpOnAccent", Colors.White),
        ("KpDanger", Color.Parse("#ff9b9b")),
        ("KpBgHover", Color.Parse("#0DFFFFFF")),
        ("KpInfo", Color.Parse("#b4a6ff")),
        ("CardAgentLine", Color.Parse("#38B4A6FF")),
    ];

    private readonly TimeProvider _clock;
    private UnlockViewModel? _form;
    private ITimer? _armTimer;
    private int _focusings;

    public UnlockCardWindow()
        : this(TimeProvider.System)
    {
    }

    internal UnlockCardWindow(TimeProvider clock)
    {
        _clock = clock;
        AvaloniaXamlLoader.Load(this);
        FrameCard();

        var password = PasswordField;
        password.CharacterTyped += (_, c) => _form?.Type(c);
        password.BackspacePressed += (_, _) => _form?.Backspace();
        password.ClearRequested += (_, _) => _form?.ClearPassword();
        // Return only unlocks: Touch ID and Windows Hello ask at a press of their own button alone (THREATS.md T-7).
        password.Submitted += (_, _) => _form?.UnlockCommand.Press();
        password.Pasting = () => _form?.PasteAsync() ?? Task.CompletedTask;

        Hold(true);
        FollowTheme();
        ActualThemeVariantChanged += (_, _) => FollowTheme();
        Opened += (_, _) => PlaceInCorner();
        Activated += (_, _) =>
        {
            Arm();
            Dispatcher.UIThread.Post(() => PasswordField.Focus(), DispatcherPriority.Background);
        };
        Deactivated += (_, _) => Disarm();

        // Before the field sees it, so nothing typed in the first second after the card takes focus lands in it.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) => e.Handled |= !IsArmed, RoutingStrategies.Tunnel);

        // A press on a button as the card appears, or before it has had focus a moment, only brings it forward.
        AddHandler(PointerPressedEvent, (_, e) => e.Handled |= (!IsArmed || !HasBeenInFront) && IsOnButton(e.Source), RoutingStrategies.Tunnel);

        this.FindControl<Button>("CardDismiss")!.Click += (_, _) => Close();
        this.FindControl<Button>("CardOpenKeypaste")!.Click += (_, _) => OpensWindow?.Invoke(this, EventArgs.Empty);
        DataContextChanged += (_, _) => Follow(DataContext as UnlockViewModel);
        Closed += (_, _) =>
        {
            Follow(null);
            _armTimer?.Dispose();
        };
    }

    internal UnlockCardWindow(UnlockViewModel form, TimeProvider clock)
        : this(clock) => DataContext = form;

    /// <summary>Raised once the person presses Open keypaste, for a vault that needs what only the window's form gives.</summary>
    internal event EventHandler? OpensWindow;

    /// <summary>Whether every request the card was for left unanswered, so it says "Expired, nothing was given" until dismissed.</summary>
    internal bool IsExpired { get; private set; }

    /// <summary>Whether the card takes keys: it has had focus for <see cref="ArmingDelay"/>.</summary>
    internal bool IsArmed { get; private set; }

    /// <summary>Which corner the card goes to: the one where each system puts keypaste's icon, the menu bar's or top bar's at the top right, the tray's at the bottom right.</summary>
    internal static CardCorner CornerFor(bool windows) => windows ? CardCorner.BottomRight : CardCorner.TopRight;

    /// <summary>Where the window goes so the card's edge sits <c>8</c> px in from the side of <paramref name="area"/> and from the tray's edge at <paramref name="corner"/>; at the top the shadow band stays below the menu bar, which macOS keeps windows under.</summary>
    /// <param name="area">The screen's working area, in its pixels.</param>
    /// <param name="size">The window's size, shadow band included, in the screen's pixels.</param>
    /// <param name="scaling">The screen's pixels per device-independent pixel.</param>
    /// <param name="corner">The corner to sit in.</param>
    internal static PixelPoint PositionIn(PixelRect area, PixelSize size, double scaling, CardCorner corner)
    {
        var inset = (int)Math.Round((_shadowBand - _screenGap) * scaling);
        var x = area.Right - size.Width + inset;
        var y = corner == CardCorner.BottomRight ? area.Bottom - size.Height + inset : area.Y;
        return new PixelPoint(Math.Max(area.X, x), Math.Max(area.Y, y));
    }

    // In Dark the card takes its own values; in any other theme, high contrast's dark included, the app's tokens, and the agent ring is the app's agent-like KpInfo.
    private void FollowTheme()
    {
        var designs = ActualThemeVariant == ThemeVariant.Dark;

        foreach (var (key, color) in _designDark)
        {
            Resources.Remove(key);

            if (designs)
            {
                Resources[key] = new SolidColorBrush(color);
            }
        }

        if (!designs && this.TryFindResource("KpInfo", ActualThemeVariant, out var info) && info is ISolidColorBrush agent)
        {
            Resources["CardAgentLine"] = new SolidColorBrush(agent.Color);
        }
    }

    private MaskedInput PasswordField => this.FindControl<MaskedInput>("Password")!;

    private void PlaceInCorner()
    {
        if (Screens?.Primary is not { } screen)
        {
            return;
        }

        var size = PixelSize.FromSize(ClientSize, screen.Scaling);
        Position = PositionIn(screen.WorkingArea, size, screen.Scaling, CornerFor(OperatingSystem.IsWindows()));
    }

    private void Arm()
    {
        if (IsArmed || _armTimer is not null)
        {
            return;
        }

        Hold(true);
        var focusing = ++_focusings;
        _armTimer = _clock.CreateTimer(_ => UiThread.Post(() => Armed(focusing)), null, ArmingDelay, Timeout.InfiniteTimeSpan);
    }

    // A second counted from an earlier focus, since lost, arms nothing.
    private void Armed(int focusing)
    {
        if (focusing != _focusings || _armTimer is null)
        {
            return;
        }

        _armTimer.Dispose();
        _armTimer = null;
        IsArmed = true;
        Hold(false);
    }

    // Each time the card gains focus again it waits its second again.
    private void Disarm()
    {
        _armTimer?.Dispose();
        _armTimer = null;
        IsArmed = false;
        Hold(true);
    }

    // Held, the card's buttons are disabled, so neither a click nor a screen reader's invoke presses one before the card has armed.
    private void Hold(bool held)
    {
        this.FindControl<Border>("Card")!.Classes.Set(_arming, held);

        foreach (var name in (string[])["CardAnswers", "CardOpenKeypaste", "CardDismiss"])
        {
            this.FindControl<Control>(name)!.IsEnabled = !held;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!IsArmed)
        {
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

/// <summary>The corner of the screen the unlock card sits in.</summary>
internal enum CardCorner
{
    /// <summary>Under the menu bar or the top bar's status area: macOS and Linux.</summary>
    TopRight,

    /// <summary>Above the tray: Windows.</summary>
    BottomRight,
}
