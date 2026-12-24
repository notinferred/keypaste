using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.Views.Generator;

/// <summary>
/// The generator's popover, placed under the control that opened it: Return applies, Escape or a click outside cancels, and the
/// keyboard goes back to that control when it closes.
/// </summary>
/// <remarks>
/// It enters in 150 ms and leaves in 100 ms on the design's curves; with reduced motion it only fades.
/// The preview is shown as it opens and after each new value, since a generated value is read in the clear.
/// </remarks>
internal sealed partial class GeneratorPopover : UserControl
{

    private static readonly TimeSpan _enter = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan _leave = TimeSpan.FromMilliseconds(100);
    private static readonly SplineEasing _enterEasing = new(0, 0, 0, 1);
    private static readonly SplineEasing _leaveEasing = new(0.3, 0, 1, 1);

    private readonly Canvas _layer;
    private readonly SheetBox _card;
    private readonly SelectableReveal _preview;
    private readonly ScrollViewer _valueBox;
    private Rect _viewport;
    private IInputElement? _returnTo;
    private GeneratorPopoverViewModel? _shown;
    private IDisposable? _leaving;

    // The preview shows on its own as the popover opens and for each new value, until it is hidden by the person or by a
    // hiding rule (focus leaving, minimizing, closing, locking); from then it shows again only by its eye.
    private bool _showsOnItsOwn;
    private bool _previewWasShown;

    public GeneratorPopover()
    {
        AvaloniaXamlLoader.Load(this);
        _layer = this.FindControl<Canvas>("PopoverLayer")!;
        _card = this.FindControl<SheetBox>("GeneratorCard")!;
        _preview = this.FindControl<SelectableReveal>("GeneratedValue")!;
        _valueBox = this.FindControl<ScrollViewer>("GeneratedValueBox")!;

        // The card takes only an open generator, never the shell's context it would inherit before one opens.
        _card.DataContext = null;
        _layer.PointerPressed += OnPressedOutside;
        _card.PointerPressed += (_, e) => e.Handled = true;
        _card.SizeChanged += (_, _) => Place();
        // At high zoom the shell can be wider than the visible part of its window.
        _layer.EffectiveViewportChanged += (_, e) =>
        {
            _viewport = e.EffectiveViewport;
            Place();
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        var length = this.FindControl<Slider>("LengthSlider")!;
        var words = this.FindControl<Slider>("WordsSlider")!;
        length.ValueChanged += (_, e) => TakeSlider(length, e, generator => generator.Length, (generator, value) => generator.Length = value);
        words.ValueChanged += (_, e) => TakeSlider(words, e, generator => generator.WordCount, (generator, value) => generator.WordCount = value);
    }

    /// <summary>Whether the popover stands under its anchor rather than above it; a test seam for where it was placed.</summary>
    internal bool OpensDownward { get; private set; } = true;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is GeneratorPopoverViewModel opened)
        {
            Open(opened);
        }
        else if (_shown is { } closed)
        {
            Close(closed);
        }
    }

    private void Open(GeneratorPopoverViewModel opened)
    {
        StopLeaving();

        if (_shown is { } previous)
        {
            previous.Changed -= OnValueChanged;
        }

        _shown = opened;
        _card.DataContext = opened;
        opened.Changed += OnValueChanged;
        _showsOnItsOwn = true;
        _previewWasShown = false;
        RevealedValue.ShownChanged -= OnPreviewShownChanged;
        RevealedValue.ShownChanged += OnPreviewShownChanged;
        _returnTo ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        // The keyboard's ring follows into the popover only when the keyboard opened it, as the drawings show it opened by the pointer.
        var byKeyboard = _returnTo is StyledElement { Classes: var classes } && classes.Contains(":focus-visible");
        IsVisible = true;
        _layer.IsHitTestVisible = true;
        Enter();
        Dispatcher.UIThread.Post(
            () =>
            {
                if (!ReferenceEquals(_shown, opened))
                {
                    return;
                }

                Place();
                _preview.BeginReveal();
                Control action = this.FindControl<Button>(opened.Uses ? "UseGenerated" : "CopyGenerated")!;
                // Impossible settings disable the action. Keep Tab inside the popover where the settings can be changed.
                var target = action.IsEffectivelyEnabled ? action : FirstSetting(opened);
                target.Focus(byKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer);
                RowKeys.WaitForHeld(target);
            },
            DispatcherPriority.Loaded);
    }

    private void Close(GeneratorPopoverViewModel closed)
    {
        closed.Changed -= OnValueChanged;
        RevealedValue.ShownChanged -= OnPreviewShownChanged;
        _shown = null;
        _preview.EndReveal();
        ResetPreview();
        _layer.IsHitTestVisible = false;

        if (_returnTo is Control { IsEffectivelyVisible: true } returnTo)
        {
            returnTo.Focus(NavigationMethod.Tab);
            RowKeys.WaitForHeld(returnTo);
        }

        _returnTo = null;
        Leave();
    }

    private Slider FirstSetting(GeneratorPopoverViewModel shown) => this.FindControl<Slider>(shown.Generator.UseWords ? "WordsSlider" : "LengthSlider")!;

    // The pressed link goes as the settings open, so the keyboard moves to the first of what it opened.
    private void OnSettingsLink(object? sender, RoutedEventArgs e)
    {
        var shown = _shown;
        var how = sender is Button link && link.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (shown is not null && ReferenceEquals(shown, _shown))
                {
                    Control target = shown is { IsMoreOpen: true, Generator.UseWords: false } ? this.FindControl<RadioButton>("PasswordKind")! : FirstSetting(shown);
                    target.Focus(how);
                    RowKeys.WaitForHeld(target);
                }
            },
            DispatcherPriority.Loaded);
    }

    private void OnValueChanged(object? sender, EventArgs e)
    {
        ResetPreview();
        Dispatcher.UIThread.Post(
            () =>
            {
                if (ReferenceEquals(sender, _shown) && _showsOnItsOwn && !_preview.IsRevealed)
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

    private void Enter()
    {
        _card.Transitions = null;
        _card.Opacity = 0;
        _card.RenderTransform = ReducedMotion.IsAsked ? null : TransformOperations.Parse(FormattableString.Invariant($"translateY({-Token.Of<double>("KpEnterRise")}px)"));
        _card.Transitions = Moving(_enter, _enterEasing);
        _card.Opacity = 1;

        if (!ReducedMotion.IsAsked)
        {
            _card.RenderTransform = TransformOperations.Identity;
        }
    }

    private void Leave()
    {
        _card.Transitions = Moving(_leave, _leaveEasing);
        _card.Opacity = 0;
        _leaving = DispatcherTimer.RunOnce(
            () =>
            {
                _leaving = null;

                if (_shown is null)
                {
                    IsVisible = false;
                    _card.DataContext = null;
                }
            },
            _leave);
    }

    private void StopLeaving()
    {
        _leaving?.Dispose();
        _leaving = null;
    }

    // Reduced motion keeps the fade and drops the movement.
    private static Transitions Moving(TimeSpan duration, Easing easing)
    {
        var transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = easing } };

        if (!ReducedMotion.IsAsked)
        {
            transitions.Add(new TransformOperationsTransition { Property = RenderTransformProperty, Duration = duration, Easing = easing });
        }

        return transitions;
    }

    /// <summary>Under the control that opened it, its right edge with the control's, kept inside the window; above it when there is no room below.</summary>
    private void Place()
    {
        if (!IsVisible || _layer.Bounds.Width <= 0)
        {
            return;
        }

        var gap = Token.Of<double>("KpGeneratorPopoverGap");
        var edge = Token.Of<double>("KpGeneratorPopoverEdge");
        var bounds = new Rect(_layer.Bounds.Size);
        var view = _viewport.Width > 0 ? bounds.Intersect(_viewport) : bounds;
        _card.MaxWidth = Math.Max(0, view.Width - (2 * edge));
        _card.MaxHeight = Math.Max(0, view.Height - (2 * edge));
        var size = _card.Bounds.Size;
        var anchor = AnchorBounds();
        double left;
        double top;

        if (anchor is { } at)
        {
            left = at.Right - size.Width;
            OpensDownward = at.Bottom + gap + size.Height <= view.Bottom - edge || at.Top - gap - size.Height < view.Top + edge;
            top = OpensDownward ? at.Bottom + gap : at.Top - gap - size.Height;
        }
        else
        {
            OpensDownward = true;
            left = view.Center.X - (size.Width / 2);
            top = view.Top + Token.Of<double>("KpGeneratorPopoverTop");
        }

        Canvas.SetLeft(_card, Math.Clamp(left, view.Left + edge, Math.Max(view.Left + edge, view.Right - size.Width - edge)));
        Canvas.SetTop(_card, Math.Clamp(top, view.Top + edge, Math.Max(view.Top + edge, view.Bottom - size.Height - edge)));
    }

    // The control that opened it, or the field row it sits in, or for Generate password… from a menu, the title bar's New it came from.
    private Rect? AnchorBounds()
    {
        var window = TopLevel.GetTopLevel(this);
        Visual? anchor = _returnTo is Visual focused && focused != this && TopLevel.GetTopLevel(focused) == window ? focused : null;

        if (anchor is null && window is { } root)
        {
            anchor = root.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "NewButton" && button.IsEffectivelyVisible);
        }

        // A field's generator hangs from the field's row, its right edge with the row's, as A16 draws it.
        anchor = anchor?.FindAncestorOfType<FieldRow>(includeSelf: true) ?? anchor;

        if (anchor?.TranslatePoint(default, _layer) is not { } origin)
        {
            return null;
        }

        return new Rect(origin, anchor.Bounds.Size);
    }

    private void OnPressedOutside(object? sender, PointerPressedEventArgs e)
    {
        if (_shown is { } shown)
        {
            shown.CancelCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _shown is not { } shown)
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
            }
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            shown.CancelCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.Source is not Button && e.Source is not ToggleButton)
        {
            // Return applies the value, so the form around the popover never confirms with the value still in it.
            if (shown.Uses && shown.UseCommand.CanExecute(null))
            {
                shown.UseCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    // The slider shows the setting one way and writes it back only when moved, so its shorter range never clamps the number.
    private void TakeSlider(Slider slider, RangeBaseValueChangedEventArgs e, Func<GeneratorViewModel, int> read, Action<GeneratorViewModel, int> write)
    {
        if (_shown is null || slider.DataContext is not GeneratorViewModel generator)
        {
            return;
        }

        var value = (int)Math.Round(e.NewValue);

        // A number past the slider's end is the number box's; the slider resting at its end must not pull it back.
        if (value != read(generator) && !(value >= slider.Maximum && read(generator) >= slider.Maximum))
        {
            write(generator, value);
        }
    }
}
