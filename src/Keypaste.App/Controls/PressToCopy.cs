using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.App.Clipboard;

namespace Keypaste.App.Controls;

/// <summary>
/// A value that copies when pressed: by pointer, Enter or Space. A copy glyph shows on hover and focus, except in
/// <c>Classes="quiet"</c>, which draws the value alone, flush with its row's end. A press that copies confirms where it was
/// pressed, as Passwords does: the value gives way to a check and Copied for <see cref="CheckShownFor"/>, beside the
/// clipboard's toast and its countdown.
/// </summary>
/// <remarks>
/// <para>
/// A plain value it holds as a <see cref="SelectableTextBlock"/> can be selected as text, as KeePassXC's are: a click with
/// no selection made still copies the whole value, a drag or a double-click selects instead, and a selection copied with
/// the Copy command goes through <see cref="ClipboardProperty"/>'s countdown as every copy does. A secret is never
/// selectable text, since a selection reaches the accessibility tree and, on Linux, the primary selection, which nothing clears.
/// </para>
/// Its <see cref="Avalonia.Controls.Button.Command"/> is the row's existing copy command, so the clipboard clears as it always
/// has. Its accessible name is fixed words the caller sets, never the value, and a secret's content is a
/// <see cref="RevealedValue"/>, which publishes nothing.
/// </remarks>
internal sealed class PressToCopy : Button
{
    internal static readonly TimeSpan CheckShownFor = TimeSpan.FromSeconds(1.2);

    /// <summary>The clock <see cref="CheckShownFor"/> runs on, inherited so a test can set it on a window.</summary>
    internal static readonly AttachedProperty<TimeProvider> ClockProperty =
        AvaloniaProperty.RegisterAttached<PressToCopy, Control, TimeProvider>("Clock", TimeProvider.System, inherits: true);

    /// <summary>The room its value has, for a secret drawn at a width a reveal cannot change.</summary>
    internal static readonly DirectProperty<PressToCopy, double> ValueWidthProperty =
        AvaloniaProperty.RegisterDirect<PressToCopy, double>(nameof(ValueWidth), control => control.ValueWidth);

    /// <summary>The clipboard the press is judged by, inherited from the shell so a press shows its check only once a copy reached it.</summary>
    internal static readonly AttachedProperty<ClipboardCountdown?> ClipboardProperty =
        AvaloniaProperty.RegisterAttached<PressToCopy, Control, ClipboardCountdown?>("Clipboard", null, inherits: true);

    /// <summary>Whether the masked value it holds shows while the pointer is over it, in a window in front, and Space shows or hides it from the keyboard.</summary>
    /// <remarks>
    /// Space then reveals instead of copying, so Enter, a click and a screen reader's activation copy, and Space never does both.
    /// Leaving, by pointer or keyboard, hides the value, as every way out of a reveal does (T-25).
    /// </remarks>
    internal static readonly StyledProperty<bool> RevealsOnHoverProperty =
        AvaloniaProperty.Register<PressToCopy, bool>(nameof(RevealsOnHover));

    /// <summary>What a ⌘-click, or a Ctrl-click off macOS, runs in place of the copy, such as opening a website.</summary>
    internal static readonly StyledProperty<System.Windows.Input.ICommand?> CommandClickProperty =
        AvaloniaProperty.Register<PressToCopy, System.Windows.Input.ICommand?>(nameof(CommandClick));

    private const double _glyphAndGap = 22;

    private static readonly TimeSpan _fadeBack = TimeSpan.FromMilliseconds(250);

    private ITimer? _check;
    private ITimer? _fade;
    private double _valueWidth;
    private double _glyphRoom = _glyphAndGap;
    private bool _commandClicked;
    private bool _shownByKey;

    public PressToCopy()
    {
        Classes.Add("press-to-copy");

        if (ReducedMotion.IsAsked)
        {
            Classes.Add("instant");
        }
        AddHandler(PointerReleasedEvent, OnReleasedOverText, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(SelectableTextBlock.CopyingToClipboardEvent, OnCopyingSelection, RoutingStrategies.Bubble);
    }

    /// <summary>The label a selection copied out of the value is said as, such as Username.</summary>
    internal static readonly StyledProperty<string> SelectionLabelProperty =
        AvaloniaProperty.Register<PressToCopy, string>(nameof(SelectionLabel), "Selection");

    internal string SelectionLabel
    {
        get => GetValue(SelectionLabelProperty);
        set => SetValue(SelectionLabelProperty, value);
    }

    internal bool RevealsOnHover
    {
        get => GetValue(RevealsOnHoverProperty);
        set => SetValue(RevealsOnHoverProperty, value);
    }

    internal System.Windows.Input.ICommand? CommandClick
    {
        get => GetValue(CommandClickProperty);
        set => SetValue(CommandClickProperty, value);
    }

    /// <summary>The masked value it holds, which <see cref="RevealsOnHover"/> shows.</summary>
    private RevealedValue? Masked => this.GetVisualDescendants().OfType<RevealedValue>().FirstOrDefault(cell => cell.IsEffectivelyVisible);

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);

        // A window behind another hides what it shows, so a pointer passing over it shows nothing.
        if (RevealsOnHover && TopLevel.GetTopLevel(this) is Window { IsActive: true })
        {
            Masked?.BeginReveal();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        // What Space showed stays until Space again or the keyboard leaves; what the pointer showed goes with it.
        if (RevealsOnHover && !_shownByKey)
        {
            Masked?.EndReveal();
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);

        if (RevealsOnHover)
        {
            _shownByKey = false;

            if (!IsPointerOver)
            {
                Masked?.EndReveal();
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (RevealsOnHover && e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            if (Masked is { } cell)
            {
                cell.ToggleReveal();
                _shownByKey = cell.IsRevealed;
            }

            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (RevealsOnHover && e.Key == Key.Space)
        {
            e.Handled = true;
            return;
        }

        base.OnKeyUp(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _commandClicked = CommandClick is not null && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        base.OnPointerReleased(e);
        _commandClicked = false;
    }

    // The text takes the press to select, so the button never sees a click: a release that selected nothing is one.
    private void OnReleasedOverText(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left
            && e.Source is Visual source
            && (source as SelectableTextBlock ?? source.FindAncestorOfType<SelectableTextBlock>()) is { } text
            && this.IsVisualAncestorOf(text)
            && text.SelectionStart == text.SelectionEnd
            && IsEffectivelyEnabled)
        {
            _commandClicked = CommandClick is not null && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            OnClick();
            _commandClicked = false;

            // What was copied shows selected, so the Copy command copies the same whole value again.
            text.SelectAll();
        }
    }

    private void OnCopyingSelection(object? sender, RoutedEventArgs e)
    {
        if (e.Source is SelectableTextBlock { SelectedText: { Length: > 0 } selection } && GetValue(ClipboardProperty) is { } clipboard)
        {
            e.Handled = true;
            _ = clipboard.CopyAsync(selection, SelectionLabel);
        }
    }

    public static ClipboardCountdown? GetClipboard(Control control) => control.GetValue(ClipboardProperty);

    public static void SetClipboard(Control control, ClipboardCountdown? value) => control.SetValue(ClipboardProperty, value);

    internal double ValueWidth
    {
        get => _valueWidth;
        private set => SetAndRaise(ValueWidthProperty, ref _valueWidth, value);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnApplyTemplate(e);
        _glyphRoom = e.NameScope.Find<Control>("CopyGlyph") is null ? 0 : _glyphAndGap;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ValueWidth = Math.Max(0, e.NewSize.Width - Padding.Left - Padding.Right - _glyphRoom);
    }

    protected override void OnClick()
    {
        if (_commandClicked && CommandClick is { } open)
        {
            if (open.CanExecute(null))
            {
                open.Execute(null);
            }

            return;
        }

        var clipboard = GetValue(ClipboardProperty);
        var landedBefore = clipboard?.Landings;

        base.OnClick();

        if (clipboard is not null && Command is IAsyncRelayCommand { ExecutionTask: { } copying })
        {
            _ = ShowCheckOnceCopiedAsync(copying, clipboard, landedBefore);
        }
    }

    private async Task ShowCheckOnceCopiedAsync(Task copying, ClipboardCountdown clipboard, int? landedBefore)
    {
        await Task.WhenAny(copying).ConfigureAwait(true);

        if (!copying.IsCompletedSuccessfully || clipboard.Landings == landedBefore)
        {
            return;
        }

        _fade?.Dispose();
        PseudoClasses.Set(":uncopying", false);
        PseudoClasses.Set(":copied", true);
        _check?.Dispose();
        _check = GetValue(ClockProperty).CreateTimer(
            _ => Dispatcher.UIThread.Post(EndCheck),
            null,
            CheckShownFor,
            Timeout.InfiniteTimeSpan);
    }

    // Copied stays in the tree while it fades back, then leaves it; with Reduce Motion there is no fade to wait for.
    private void EndCheck()
    {
        PseudoClasses.Set(":copied", false);

        if (Classes.Contains("instant"))
        {
            return;
        }

        PseudoClasses.Set(":uncopying", true);
        _fade?.Dispose();
        _fade = GetValue(ClockProperty).CreateTimer(
            _ => Dispatcher.UIThread.Post(() => PseudoClasses.Set(":uncopying", false)),
            null,
            _fadeBack,
            Timeout.InfiniteTimeSpan);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _check?.Dispose();
        _check = null;
        _fade?.Dispose();
        _fade = null;
        PseudoClasses.Set(":copied", false);
        PseudoClasses.Set(":uncopying", false);
        base.OnDetachedFromVisualTree(e);
    }
}
