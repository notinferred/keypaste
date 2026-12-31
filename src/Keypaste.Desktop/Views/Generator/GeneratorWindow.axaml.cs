using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.Views.Sheets;

namespace Keypaste.Desktop.Views.Generator;

/// <summary>
/// The app's one generator, a window of its own in the middle of the screen: Return applies or copies, Escape closes, and the keyboard
/// goes back to what opened it. Over the app, the app waits behind it.
/// </summary>
/// <remarks>The preview is shown as it opens and after each new value, since a generated value is read in the clear.</remarks>
internal sealed partial class GeneratorWindow : SheetWindow
{
    private readonly GeneratorWindowViewModel? _shown;
    private readonly SelectableReveal _preview;
    private readonly ScrollViewer _valueBox;
    private Window? _app;
    private IInputElement? _returnTo;

    // Keys down as it opened, whose repeats do nothing here until they are let go.
    private HashSet<Key> _held = [];

    // The preview shows on its own as the window opens and for each new value, until it is hidden by the person or by a
    // hiding rule (focus leaving, minimizing, closing, locking); from then it shows again only by its eye.
    private bool _showsOnItsOwn = true;
    private bool _previewWasShown;

    public GeneratorWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameSheet();
        _preview = this.FindControl<SelectableReveal>("GeneratedValue")!;
        _valueBox = this.FindControl<ScrollViewer>("GeneratedValueBox")!;
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => _held.Remove(e.Key), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    internal GeneratorWindow(GeneratorWindowViewModel shown)
        : this()
    {
        _shown = shown;
        DataContext = shown;
        shown.Changed += OnValueChanged;
        shown.UseCommand.CanExecuteChanged += OnCanUseChanged;
        RevealedValue.ShownChanged += OnPreviewShownChanged;
        Opened += OpenedFirst;
    }

    private void OpenedFirst(object? sender, EventArgs e)
    {
        Opened -= OpenedFirst;
        Dispatcher.UIThread.Post(Begin, DispatcherPriority.Loaded);
    }

    /// <summary>Shows it over <paramref name="app"/>, which waits behind it, or alone.</summary>
    internal void Open(Window? app)
    {
        _app = app;
        _held = [.. HeldKeys.Now()];

        if (app is null)
        {
            Show();
            Activate();
            return;
        }

        _returnTo = app.FocusManager?.GetFocusedElement();
        _ = ShowDialog(app);
    }

    /// <summary>Shows it over the browser a page asked in, with the keyboard, which goes back there as it closes.</summary>
    internal void OpenOverBrowser(IWindowKeyboard keyboard)
    {
        var browser = keyboard.InUse() ?? 0;
        _held = [.. HeldKeys.Now()];

        // Another app the person went to meanwhile is the one they came from.
        void Note(nint app) => browser = app == 0 ? browser : app;

        Closing += (_, _) =>
        {
            if (keyboard.Holds(this))
            {
                keyboard.GiveBack(browser);
            }
        };
        keyboard.Show(this, Note);
    }

    private void Begin()
    {
        if (_shown is not { } shown || !IsVisible)
        {
            return;
        }

        _preview.BeginReveal();
        Control action = this.FindControl<Button>(shown.Uses ? "UseGenerated" : "CopyGenerated")!;

        // Impossible settings disable the action. Keep Tab inside the window where the settings can be changed.
        var target = action.IsEffectivelyEnabled ? action : this.FindControl<Slider>(shown.Generator.UseWords ? "WordsSlider" : "LengthSlider")!;

        // The keyboard's ring follows only where the keyboard opened it.
        target.Focus(_returnTo is StyledElement { Classes: var classes } && classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer);
    }

    // Read before the window lets the keyboard go, which forgets them.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _held.UnionWith(HeldKeys.In(this));
        base.OnClosing(e);
    }

    // Avalonia hides it with the window it stands over and never brings it back, so it ends there and lets its value go.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty && change.NewValue is false)
        {
            Dispatcher.UIThread.Post(() => _shown?.CancelCommand.Execute(null));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        if (_shown is not { } shown)
        {
            return;
        }

        shown.Changed -= OnValueChanged;
        RevealedValue.ShownChanged -= OnPreviewShownChanged;
        _preview.EndReveal();
        shown.CancelCommand.Execute(null);

        if (_app is null)
        {
            shown.Closed?.Invoke();
            return;
        }

        // An app put away is not brought back by it.
        if (_app is not { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            return;
        }

        _app.Activate();

        if (_returnTo is Control { IsEffectivelyVisible: true } returnTo)
        {
            returnTo.Focus(NavigationMethod.Tab);

            foreach (var key in _held)
            {
                RowKeys.WaitForRelease(returnTo, key);
            }
        }
    }

    // Apply goes with its place, so the keyboard it held moves to Copy.
    private void OnCanUseChanged(object? sender, EventArgs e)
    {
        if (_shown is { Uses: false, IsAlone: false } && FocusManager?.GetFocusedElement() is null or Button { Name: "UseGenerated" })
        {
            this.FindControl<Button>("CopyGenerated")!.Focus(NavigationMethod.Tab);
        }
    }

    private void OnValueChanged(object? sender, EventArgs e)
    {
        ResetPreview();
        Dispatcher.UIThread.Post(
            () =>
            {
                if (IsVisible && _showsOnItsOwn && !_preview.IsRevealed)
                {
                    _preview.BeginReveal();
                }
            },
            DispatcherPriority.Background);
    }

    private void ResetPreview()
    {
        _preview.Reset();
        _valueBox.Offset = default;
    }

    // A shown preview that ends while it still has a value was hidden on purpose, unless its time passed; one that ends because settings were refused had nothing to show.
    private void OnPreviewShownChanged()
    {
        ResetPreview();
        if (_preview.IsRevealed)
        {
            _previewWasShown = true;
            return;
        }

        if (_previewWasShown && _shown is { } shown)
        {
            _previewWasShown = false;

            if (shown.HasValue && !_preview.TimedOut)
            {
                _showsOnItsOwn = false;
            }
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // A key held since the browser says nothing of it here but its repeats, so one seen this early waits to be let go.
        if (_shown is { IsSettling: true } && e.Key is Key.Enter or Key.Space)
        {
            _held.Add(e.Key);
        }

        if (_held.Contains(e.Key))
        {
            e.Handled = true;
            return;
        }

        if (e.Handled || _shown is not { } shown)
        {
            return;
        }

        // An open menu takes its own keys, and Return on a closed one opens it.
        var menu = (e.Source as ILogical)?.FindLogicalAncestorOfType<ComboBox>(includeSelf: true);

        if (menu is { IsDropDownOpen: true })
        {
            return;
        }

        // Settings keep their text shortcuts. A selection in the preview never limits what Copy takes.
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Source is not TextBox)
        {
            switch (e.Key)
            {
                case Key.A:
                    if (_preview.IsRevealed && _preview.Focus(NavigationMethod.Tab))
                    {
                        _preview.SelectAll();
                    }

                    e.Handled = true;
                    break;
                case Key.C:
                    if (shown.CopyCommand.CanExecute(null))
                    {
                        shown.CopyCommand.Execute(null);
                    }

                    e.Handled = true;
                    break;
                case Key.X:
                    e.Handled = true;
                    break;
                case Key.W:
                    shown.CancelCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        // Noted first, since what they do can close the window before this press has gone through it.
        var uses = e.Key == Key.Enter && menu is null && e.Source is not Button;

        if (uses || e.Key == Key.Escape)
        {
            _held.Add(e.Key);
        }

        if (e.Key == Key.Escape)
        {
            shown.CancelCommand.Execute(null);
            e.Handled = true;
        }
        else if (uses)
        {
            var action = shown.Uses ? shown.UseCommand : shown.CopyCommand;

            if (action.CanExecute(null))
            {
                action.Execute(null);
            }

            e.Handled = true;
        }
    }
}
