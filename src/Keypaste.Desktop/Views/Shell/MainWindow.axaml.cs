using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Vaults;

namespace Keypaste.Desktop.Views.Shell;

internal sealed partial class MainWindow : Window
{
    internal static readonly StyledProperty<AppUpdates?> UpdatesProperty =
        AvaloniaProperty.Register<MainWindow, AppUpdates?>(nameof(Updates));

    internal AppUpdates? Updates => GetValue(UpdatesProperty);

    internal void ShowUpdates(AppUpdates updates) => SetValue(UpdatesProperty, updates);

    /// <summary>Every open window of keypaste's, this one and any prompt or card among them.</summary>
    internal Func<IReadOnlyList<Window>> AppWindows { get; init; } = () => [];

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);

        var body = (Control)Content!;
        Content = null;
        Content = new ZoomFrame(body);
        BoxMenu.OpenOnControlReturn(this);

        var strip = this.FindControl<Border>("DragStrip")!;
        var root = this.FindControl<ContentControl>("Root")!;
        _root = root;

        // The shell's own titlebar is the drag area while it shows; a strip over it would take its
        // clicks.
        var leaving = this.FindControl<ContentControl>("Leaving")!;
        var updateNotice = this.FindControl<UpdateNoticeView>("UpdateNoticeHost")!;
        root.PropertyChanged += (_, change) =>
        {
            if (change.Property == ContentControl.ContentProperty)
            {
                // Live text belongs to the window. A lock replaces the shell underneath it.
                if (change.OldValue is ShellView)
                {
                    Announcer.Clear(this);
                }

                strip.IsVisible = change.NewValue is not ShellView;
                updateNotice.IsVisible = change.NewValue is not ShellView;
                ShowVibrancy();

                // A screen still fading is let go once another change comes, such as a lock right after the unlock.
                leaving.Content = null;

                // Posted, as the screen is still the root's child until its content has finished changing; skipped if another change came first.
                if (CrossFadesUnlock && change.OldValue is UnlockView unlocked && change.NewValue is { } replacement)
                {
                    Dispatcher.UIThread.Post(
                        () =>
                        {
                            if (ReferenceEquals(root.Content, replacement))
                            {
                                FadeOut(leaving, unlocked);
                            }
                        },
                        DispatcherPriority.Send);
                }
            }
        };

        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        this.FindControl<Button>("FirstCloseDone")!.Click += (_, _) => AnswerFirstClose(this.FindControl<RadioButton>("KeepRunning")!.IsChecked == true);
        AddHandler(
            KeyDownEvent,
            (_, e) =>
            {
                if (e.Key == Key.Escape && AsksFirstClose)
                {
                    e.Handled = true;
                    AnswerFirstClose(null);
                }
            },
            RoutingStrategies.Tunnel);

        _ = new TitleBarZoom(this);
        _macButtons = MacWindowButtons.Of(this);
        ApplyZoom();
        InterfaceZoom.Changed += ApplyZoom;
        Closed += (_, _) =>
        {
            _closed = true;
            InterfaceZoom.Changed -= ApplyZoom;
            _macButtons?.Forget();
        };

        Opened += (_, _) =>
        {
            ApplyZoom();
            TakeFrame();
            NoteBounds();
        };

        // Posted, because a platform can report the new size of a maximize before its new state; a window closed by then has no screen to ask.
        PositionChanged += (_, _) => Dispatcher.UIThread.Post(
            () =>
            {
                if (!_closed)
                {
                    HoldMinimum();
                    NoteBounds();
                    SayRoomMade();
                }
            },
            DispatcherPriority.Background);
        Resized += (_, _) => Dispatcher.UIThread.Post(
            () =>
            {
                if (!_closed)
                {
                    TakeFrame();
                    NoteBounds();
                    SayRoomMade();
                }
            },
            DispatcherPriority.Background);
    }

    /// <summary>
    /// Cross-fades the unlock screen into what replaced it in 220 ms: the screen is drawn over it once more and fades out. Only opacity changes,
    /// which Reduce motion keeps, so the fade runs there too.
    /// </summary>
    private void FadeOut(ContentControl leaving, UnlockView screen)
    {
        leaving.Transitions = null;
        leaving.Opacity = 1;
        leaving.Content = screen;
        leaving.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = _unlockFade, Easing = new SplineEasing(0, 0, 0, 1) }];
        leaving.Opacity = 0;

        // Let go of the screen once the fade has run, unless another has taken its place meanwhile.
        _fadeRelease?.Dispose();
        _fadeRelease = Clock.CreateTimer(
            _ => UiThread.Post(() =>
            {
                if (ReferenceEquals(leaving.Content, screen))
                {
                    leaving.Content = null;
                }
            }),
            null,
            _unlockFade + TimeSpan.FromMilliseconds(30),
            Timeout.InfiniteTimeSpan);
    }

    // Held so the timer lives until it fires.
    private ITimer? _fadeRelease;

    /// <summary>The clock the unlock screen's fade is let go by; a test gives one it moves itself.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Asks macOS for its vibrancy behind the rail and the sidebar, unless the person reduced transparency, which also takes the banner away; elsewhere the window stays solid.</summary>
    internal void AskForVibrancy(bool reduceTransparency)
    {
        var wanted = OperatingSystem.IsMacOS() && !reduceTransparency;
        TransparencyLevelHint = wanted ? [WindowTransparencyLevel.AcrylicBlur] : [WindowTransparencyLevel.None];
        this.FindControl<WindowBackdrop>("Backdrop")!.IsVisible = !reduceTransparency;
        ShowVibrancy();
    }

    private static readonly TimeSpan _unlockFade = TimeSpan.FromMilliseconds(220);

    /// <summary>Whether leaving the unlock screen cross-fades; drawn tests turn it off, as their frames have no clock to finish a fade by.</summary>
    internal static bool CrossFadesUnlock { get; set; } = true;

    // Null while the base window is constructed, before the content is loaded.
    private readonly ContentControl? _root;

    // Only the shell lets the system show through, under its rail and sidebar; every other screen and the window stay solid.
    private void ShowVibrancy()
    {
        if (_root is not { } root)
        {
            return;
        }

        var vibrant = ActualTransparencyLevel != WindowTransparencyLevel.None && root.Content is ShellView;

        if (vibrant)
        {
            Background = Avalonia.Media.Brushes.Transparent;
        }
        else
        {
            this[!BackgroundProperty] = this.GetResourceObservable("KpWindow").ToBinding();
        }

    }

    /// <summary>Opens the window as it was left, on the screen it was on or brought back onto one, before it shows.</summary>
    /// <param name="saved">The layout <c>app.toml</c> keeps.</param>
    /// <param name="fillsOnceActive">Whether a maximized or full screen window waits at its own size until it is used, since Windows gives one it shows that way the keyboard.</param>
    internal void Restore(WindowLayout saved, bool fillsOnceActive = false)
    {
        ArgumentNullException.ThrowIfNull(saved);

        if (Screens is not { ScreenCount: > 0 } screens)
        {
            return;
        }

        var placed = WindowPlacement.Fit(saved, new Size(MinWidth, MinHeight), Areas(screens));

        Place(placed);
        _normal = (placed.Position, placed.Size);

        if (fillsOnceActive && saved.Mode != WindowMode.Normal)
        {
            _modeOnceActive = saved.Mode;
            Activated += FillNow;
        }
        else
        {
            WindowState = StateOf(saved.Mode);
        }
    }

    private void FillNow(object? sender, EventArgs e)
    {
        Activated -= FillNow;

        if (_modeOnceActive is { } mode)
        {
            _modeOnceActive = null;
            WindowState = StateOf(mode);
        }
    }

    private static WindowState StateOf(WindowMode mode) => mode switch
    {
        WindowMode.Maximized => WindowState.Maximized,
        WindowMode.FullScreen => WindowState.FullScreen,
        _ => WindowState.Normal,
    };

    /// <summary>Opens a window that was never placed in the middle of its screen, no larger than the screen has room for, before it shows.</summary>
    internal void PlaceFirst()
    {
        if (Screens is { ScreenCount: > 0 } screens && (screens.ScreenFromPoint(Position) ?? screens.Primary) is { } screen)
        {
            Place(WindowPlacement.Centre(new Size(Width, Height), new Size(MinWidth, MinHeight), ScreenArea.Of(screen)));
        }
    }

    // The main screen first, where a window on no screen comes back to.
    private List<ScreenArea> Areas(Screens screens) =>
        [.. screens.All.OrderByDescending(screen => screen.IsPrimary).Select(screen => ScreenArea.Of(screen).Within(_frame))];

    private void Place((PixelPoint Position, Size Size) placed)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = placed.Position;
        Width = placed.Size.Width;
        Height = placed.Size.Height;
    }

    // A system says what it draws around a window only once it shows, on Linux a moment after.
    private void TakeFrame()
    {
        if (_frame == default && FrameSize is { } whole)
        {
            HoldFrame(new Size(Math.Max(0, whole.Width - ClientSize.Width), Math.Max(0, whole.Height - ClientSize.Height)));
        }
    }

    /// <summary>Makes room on the screen for the <paramref name="frame"/> the system draws around the window, such as Linux's title bar.</summary>
    internal void HoldFrame(Size frame)
    {
        _frame = frame;

        if (frame != default && WindowState == WindowState.Normal && Screens is { ScreenCount: > 0 } screens)
        {
            var minimum = HoldMinimum();

            // Its own bounds, since a window leaving full screen can still be as large as the screen.
            var (position, size) = _normal ?? (Position, new Size(Width, Height));
            var now = new WindowLayout(position.X, position.Y, (int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), WindowMode.Normal, false);
            var placed = WindowPlacement.Fit(now, minimum, Areas(screens));

            if (placed != (position, new Size(now.Width, now.Height)))
            {
                _madeRoom = placed;
                Place(placed);
            }
        }
    }

    /// <summary>Raised once the window stands where it went to make room for the system's frame, which no person chose.</summary>
    internal event EventHandler? MadeRoom;

    private void SayRoomMade()
    {
        if (_madeRoom is { } asked && WindowPlacement.Stands(asked, Position, ClientSize))
        {
            _madeRoom = null;
            MadeRoom?.Invoke(this, EventArgs.Empty);
        }
    }

    private Size _frame;
    private WindowMode? _modeOnceActive;
    private (PixelPoint Position, Size Size)? _madeRoom;

    /// <summary>How the window stands, at its own bounds under any maximize, or null before it has ever had bounds.</summary>
    /// <param name="sidebarHidden">Whether the sidebar is hidden, which the shell holds.</param>
    /// <param name="tableSorts">Each table's order, which the shell holds.</param>
    internal WindowLayout? Layout(bool sidebarHidden, string? tableSorts = null)
    {
        NoteBounds();

        return _normal is not var (position, size)
            ? null
            : new WindowLayout(position.X, position.Y, (int)Math.Round(size.Width), (int)Math.Round(size.Height), _modeOnceActive ?? _mode, sidebarHidden, InterfaceZoom.Percent, tableSorts);
    }

    private ScreenArea? ScreenInUse() =>
        Screens is { ScreenCount: > 0 } screens && (screens.ScreenFromWindow(this) ?? screens.Primary) is { } screen ? ScreenArea.Of(screen).Within(_frame) : null;

    private Size HoldMinimum()
    {
        var minimum = WindowPlacement.Minimum(InterfaceZoom.Factor, ScreenInUse());
        MinWidth = minimum.Width;
        MinHeight = minimum.Height;
        return minimum;
    }

    /// <summary>Takes the zoom: the titlebar and the minimum scale with it, and a window it left too small grows, staying on its screen.</summary>
    private void ApplyZoom()
    {
        ExtendClientAreaTitleBarHeightHint = WindowChrome.TitleBarHeight * InterfaceZoom.Factor;
        PlaceMenuButton();
        CentreMacButtons();
        var minimum = HoldMinimum();

        if (WindowState != WindowState.Normal || (Width >= minimum.Width && Height >= minimum.Height))
        {
            return;
        }

        if (IsVisible && ScreenInUse() is { } screen)
        {
            var now = new WindowLayout(Position.X, Position.Y, (int)Math.Ceiling(Width), (int)Math.Ceiling(Height), WindowMode.Normal, false);
            Position = WindowPlacement.Fit(now, minimum, [screen]).Position;
        }

        Width = Math.Max(Width, minimum.Width);
        Height = Math.Max(Height, minimum.Height);
    }

    private void PlaceMenuButton() =>
        this.FindControl<Button>("MenuButton")!.Margin = WindowChrome.MenuButtonMargin(InterfaceZoom.Factor, IsExtendedIntoWindowDecorations);

    private void CentreMacButtons() =>
        _macButtons?.Centre(WindowChrome.TitleBarRoom * InterfaceZoom.Factor, WindowChrome.BarPad, FlowDirection);

    /// <summary>Drops what a hidden or minimized window no longer shows: Avalonia stops drawing it, and its list of what it draws would hold that until it shows again.</summary>
    internal void LetGoOfWhatLeft()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            return;
        }

        foreach (var visual in this.GetSelfAndVisualDescendants())
        {
            if (ElementComposition.GetElementVisual(visual) is not CompositionContainerVisual { Children.Count: > 0 } drawn)
            {
                continue;
            }

            var shown = visual.GetVisualChildren().Select(ElementComposition.GetElementVisual).Append(ElementComposition.GetElementChildVisual(visual)).ToHashSet();

            foreach (var left in drawn.Children.Where(child => !shown.Contains(child)).ToList())
            {
                drawn.Children.Remove(left);
            }
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // A screen that left just before the window went is still in its drawings.
        if (_root is not null && (change.Property == IsVisibleProperty || change.Property == WindowStateProperty))
        {
            LetGoOfWhatLeft();
        }

        // Full screen gives the buttons back to macOS, and leaving it takes them again.
        if (change.Property == FlowDirectionProperty || change.Property == WindowStateProperty)
        {
            CentreMacButtons();
        }

        if (_root is not null && change.Property == IsExtendedIntoWindowDecorationsProperty)
        {
            PlaceMenuButton();
        }

        if (change.Property == ActualTransparencyLevelProperty)
        {
            ShowVibrancy();
        }

        // A minimized window is still one that fills its screen, or not, when it comes back.
        if (change.Property == WindowStateProperty)
        {
            _mode = WindowState switch
            {
                WindowState.Maximized => WindowMode.Maximized,
                WindowState.FullScreen => WindowMode.FullScreen,
                WindowState.Normal => WindowMode.Normal,
                _ => _mode,
            };
        }
    }

    // Only a shown window at its own size has bounds worth keeping: Windows moves a minimized one to -32000.
    private void NoteBounds()
    {
        if (IsVisible && WindowState == WindowState.Normal)
        {
            _normal = (Position, ClientSize);
        }
    }

    /// <summary>
    /// What the Edit menu acts on: the control that had focus before the menu button or one of its items took it.
    /// </summary>
    internal IInputElement? EditTarget =>
        _beforeMenu is Visual visual && GetTopLevel(visual) == this ? _beforeMenu : FocusManager?.GetFocusedElement();

    private Action<bool>? _firstCloseAnswered;

    /// <summary>Whether the first-close sheet is asking.</summary>
    internal bool AsksFirstClose => this.FindControl<Border>("FirstClose")!.IsVisible;

    /// <summary>
    /// Asks, over whatever the window shows, whether closing keeps keypaste running in the menu bar or tray: Keep running or Quit when closed,
    /// <paramref name="keepRunning"/> chosen first. Done answers; Escape leaves the window open and asks again at the next close.
    /// </summary>
    internal void AskFirstClose(bool keepRunning, Action<bool> answered)
    {
        ArgumentNullException.ThrowIfNull(answered);

        var tray = DrawnSystem.IsMac;
        this.FindControl<TextBlock>("FirstCloseTitle")!.Text = tray ? Keypaste.Desktop.Resources.Strings.FirstCloseTitleMac : Keypaste.Desktop.Resources.Strings.FirstCloseTitleTray;
        this.FindControl<TextBlock>("FirstCloseLine")!.Text = tray ? Keypaste.Desktop.Resources.Strings.FirstCloseLineMac : Keypaste.Desktop.Resources.Strings.FirstCloseLineTray;
        this.FindControl<RadioButton>("KeepRunning")!.IsChecked = keepRunning;
        this.FindControl<RadioButton>("QuitWhenClosed")!.IsChecked = !keepRunning;
        _firstCloseAnswered = answered;
        this.FindControl<Border>("FirstClose")!.IsVisible = true;
        Dispatcher.UIThread.Post(() => this.FindControl<Button>("FirstCloseDone")!.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
    }

    private void AnswerFirstClose(bool? keepRunning)
    {
        var answered = _firstCloseAnswered;
        _firstCloseAnswered = null;
        this.FindControl<Border>("FirstClose")!.IsVisible = false;

        if (keepRunning is { } keep)
        {
            answered?.Invoke(keep);
        }
    }

    /// <summary>Shows the menu button, which only Windows and Linux use, with the menus it opens.</summary>
    internal void UseMenuButton(MenuFlyout menus)
    {
        ArgumentNullException.ThrowIfNull(menus);

        var button = this.FindControl<Button>("MenuButton")!;
        button.Flyout = menus;
        button.IsVisible = true;
    }

    private IInputElement? _beforeMenu;
    private (PixelPoint Position, Size Size)? _normal;
    private WindowMode _mode;
    private bool _closed;
    private readonly MacWindowButtons? _macButtons;

    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is Visual visual && !IsMenu(visual))
        {
            _beforeMenu = visual as IInputElement;
        }
    }

    private bool IsMenu(Visual visual) =>
        visual == this.FindControl<Button>("MenuButton") || visual.FindAncestorOfType<MenuItem>(includeSelf: true) is not null;
}
