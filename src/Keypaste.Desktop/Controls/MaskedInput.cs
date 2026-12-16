using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A password field that holds no password.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists instead of <c>TextBox</c> with a <c>PasswordChar</c>.</b> Avalonia's
/// <c>TextBoxAutomationPeer</c> implements <c>IValueProvider</c> and returns <c>Owner.Text</c>, masked
/// only while <c>PasswordChar</c> is set and the password is not revealed, and <c>TextBox</c> does not
/// override <c>OnCreateAutomationPeer</c> to suppress it. <c>Avalonia.FreeDesktop.AtSpi</c> is in this app's
/// dependency closure and AT-SPI is a session-bus service, so a master password typed into a
/// <c>TextBox</c> is readable by another process on the machine. <c>TextBox</c> also keeps an
/// undo stack whose states each hold a <c>string</c>, which is a retained history of partial
/// passwords that cannot be zeroed.
/// </para>
/// <para>
/// <b>This control is stateless about the secret.</b> It raises one event per keystroke and never
/// accumulates. The characters go into a <see cref="Core.SecretBuffer"/> owned by the view model,
/// which is <see cref="IDisposable"/> and disposed on every path out of the unlock screen. Keeping
/// the buffer out of the visual tree is what makes the automation problem go away rather than be
/// mitigated: there is nothing here for a peer to expose, and
/// <see cref="OnCreateAutomationPeer"/> hands back a plain control peer with no value pattern.
/// </para>
/// <para>
/// <b>The honest limit.</b> <see cref="TextInputEventArgs.Text"/> is a <c>string</c>, one character
/// long when typed and the whole password in one piece when pasted — measured, not assumed. Neither
/// can be zeroed. That is narrower than a field that holds the entire password for its lifetime, and
/// it is not nothing; SECURITY.md says so rather than implying the GUI matches
/// <c>ConsoleSecretPrompt</c>.
/// </para>
/// <para>
/// <b>Its eye.</b> Every hidden input has an eye inside its end (DESIGN Interaction 9). It shows the value through a
/// <see cref="RevealedValue"/> asking <see cref="RevealSource"/>, or a sink's own entered characters, only while
/// shown, so the control still holds nothing and publishes nothing; where a row draws the eye in its slot instead,
/// <see cref="ShowsEye"/> is off and that eye asks the same source.
/// </para>
/// </remarks>
internal sealed class MaskedInput : TemplatedControl
{
    public MaskedInput()
    {
        FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;

        // Interaction 25: a hidden field's menu, with no Cut or Copy while it is masked.
        var paste = new MenuItem { Header = Strings.Paste };
        paste.Click += (_, _) => Paste();
        ContextMenu = new ContextMenu
        {
            Items =
            {
                new MenuItem { Header = Strings.Cut, IsEnabled = false },
                new MenuItem { Header = Strings.Copy, IsEnabled = false },
                paste,
            },
        };
        ContextMenu.Opening += (_, _) => paste.IsEnabled = CanPaste;
    }

    /// <summary>What the eye shows, read only while shown; the sink's entered characters when unset.</summary>
    internal static readonly StyledProperty<IRevealSource?> RevealSourceProperty =
        AvaloniaProperty.Register<MaskedInput, IRevealSource?>(nameof(RevealSource));

    /// <summary>Whether its own eye shows inside its end; off where the row's slot holds the eye.</summary>
    internal static readonly StyledProperty<bool> ShowsEyeProperty =
        AvaloniaProperty.Register<MaskedInput, bool>(nameof(ShowsEye), true);

    /// <summary>Whether an empty field stands for a value it keeps, such as an item's password being edited, so it shows that value's mask.</summary>
    internal static readonly StyledProperty<bool> KeepsMaskProperty =
        AvaloniaProperty.Register<MaskedInput, bool>(nameof(KeepsMask));

    private RevealedValue? _revealed;
    private RevealButton? _eye;
    private TextBlock? _dots;
    private Control? _shown;
    private Border? _caret;
    private IRevealSource? _sinkReveal;


    /// <summary>How many characters the buffer holds, which is all this control knows.</summary>
    internal static readonly StyledProperty<int> MaskedLengthProperty =
        AvaloniaProperty.Register<MaskedInput, int>(nameof(MaskedLength));

    /// <summary>The dots the template draws. Derived; never the password.</summary>
    internal static readonly StyledProperty<string> DisplayProperty =
        AvaloniaProperty.Register<MaskedInput, string>(nameof(Display), string.Empty);

    /// <summary>What the field draws in place of its dots, when its sink says what may be shown, such as a variable's name before its masked value; empty draws dots.</summary>
    /// <remarks>Drawn by <see cref="DrawnText"/>, which publishes nothing, and never a value.</remarks>
    internal static readonly StyledProperty<string?> ShownProperty =
        AvaloniaProperty.Register<MaskedInput, string?>(nameof(Shown));

    /// <summary>Where the characters go, when the field is bound to one.</summary>
    /// <remarks>
    /// Bound rather than subscribed, so a field inside a <c>DataTemplate</c> can have one; a field
    /// its view reaches with <c>FindControl</c>, such as a master password's, uses the events below
    /// instead.
    /// </remarks>
    internal static readonly StyledProperty<ISecretSink?> SinkProperty =
        AvaloniaProperty.Register<MaskedInput, ISecretSink?>(nameof(Sink));

    /// <summary>What the empty field says, in words, never a value.</summary>
    internal static readonly StyledProperty<string?> PlaceholderTextProperty =
        AvaloniaProperty.Register<MaskedInput, string?>(nameof(PlaceholderText));

    /// <summary>Whether this field answers the platform's paste gesture.</summary>
    /// <remarks>
    /// Default false, so a field pastes only where its view says so. A field bound to a
    /// <see cref="Sink"/> pastes through it; a master-password field, reached by the events below,
    /// pastes through <see cref="Pasting"/>.
    /// </remarks>
    internal static readonly StyledProperty<bool> AllowsPasteProperty =
        AvaloniaProperty.Register<MaskedInput, bool>(nameof(AllowsPaste));

    static MaskedInput() => FocusableProperty.OverrideDefaultValue<MaskedInput>(true);

    /// <summary>Raised once per character the user typed or pasted.</summary>
    internal event EventHandler<char>? CharacterTyped;

    internal event EventHandler? BackspacePressed;

    /// <summary>Raised on escape.</summary>
    internal event EventHandler? ClearRequested;

    /// <summary>Raised on enter.</summary>
    internal event EventHandler? Submitted;

    internal int MaskedLength
    {
        get => GetValue(MaskedLengthProperty);
        set => SetValue(MaskedLengthProperty, value);
    }

    internal string Display
    {
        get => GetValue(DisplayProperty);
        private set => SetValue(DisplayProperty, value);
    }

    internal string? PlaceholderText
    {
        get => GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    internal string? Shown
    {
        get => GetValue(ShownProperty);
        set => SetValue(ShownProperty, value);
    }

    internal ISecretSink? Sink
    {
        get => GetValue(SinkProperty);
        set => SetValue(SinkProperty, value);
    }

    internal bool AllowsPaste
    {
        get => GetValue(AllowsPasteProperty);
        set => SetValue(AllowsPasteProperty, value);
    }

    internal IRevealSource? RevealSource
    {
        get => GetValue(RevealSourceProperty);
        set => SetValue(RevealSourceProperty, value);
    }

    internal bool ShowsEye
    {
        get => GetValue(ShowsEyeProperty);
        set => SetValue(ShowsEyeProperty, value);
    }

    internal bool KeepsMask
    {
        get => GetValue(KeepsMaskProperty);
        set => SetValue(KeepsMaskProperty, value);
    }

    /// <summary>The cell its eye shows the value in.</summary>
    internal RevealedValue? RevealCell => _revealed;

    /// <summary>Its own eye, inside its end.</summary>
    internal RevealButton? Eye => _eye;

    /// <summary>What its eye shows: <see cref="RevealSource"/>, or what was typed into the sink.</summary>
    private IRevealSource? Revealing => RevealSource ?? (_sinkReveal ??= Sink?.RevealEntered());

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnApplyTemplate(e);
        _revealed = e.NameScope.Find<RevealedValue>("PART_Revealed");
        _eye = e.NameScope.Find<RevealButton>("PART_Eye");
        _dots = e.NameScope.Find<TextBlock>("Dots");
        _shown = e.NameScope.Find<Control>("PART_Shown");
        _caret = e.NameScope.Find<Border>("PART_Caret");
        AimEye();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        PlaceCaret();
        return arranged;
    }

    /// <summary>Puts the caret one pixel after what the field draws: its dots, the words its sink shows, or its start while empty.</summary>
    /// <remarks>Moved by a transform rather than a margin, so placing it never asks for another layout pass.</remarks>
    private void PlaceCaret()
    {
        if (_caret is null || _dots?.TextLayout is not { } layout)
        {
            return;
        }

        var line = layout.HitTestTextPosition(_dots.IsVisible ? Display.Length : 0).Translate(_dots.Bounds.Position);
        var x = _shown is { IsVisible: true } shown ? shown.DesiredSize.Width : line.X;

        if (_caret.Height != line.Height)
        {
            _caret.Height = line.Height;
        }

        _caret.RenderTransform = new Avalonia.Media.TranslateTransform(x + 1, line.Y);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RevealedValue.ShownChanged += OnShownChanged;
        OnShownChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        RevealedValue.ShownChanged -= OnShownChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnShownChanged() => PseudoClasses.Set(":revealed", _revealed is not null && ReferenceEquals(RevealedValue.Shown, _revealed));

    private void AimEye()
    {
        if (_revealed is not null)
        {
            _revealed.Source = Revealing;
        }

        if (_eye is not null)
        {
            _eye.Target = _revealed;
            _eye.Subject = AutomationProperties.GetName(this);
            _eye.IsVisible = ShowsEye && Revealing is not null;
        }
    }

    private void ShowMask() =>
        Display = new string('•', MaskedLength > 0 ? MaskedLength : KeepsMask ? RevealedValue.MaskDots : 0);

    /// <summary>What the paste gesture runs for a field with no <see cref="Sink"/>, or null for nothing.</summary>
    /// <remarks>Not a styled property: it holds a delegate, never anything the field was given.</remarks>
    internal Func<Task>? Pasting { get; set; }

    /// <summary>The paste this control last started, for a test to await.</summary>
    /// <remarks>
    /// <see cref="OnKeyDown"/> returns <c>void</c>, so the task the sink hands back has to be kept
    /// somewhere or it is dropped, and in the headless test harness an unobserved task lets
    /// assertions run after nobody is watching. A test presses the gesture and awaits this before it asserts anything.
    /// </remarks>
    internal Task PasteCompleted { get; private set; } = Task.CompletedTask;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MaskedLengthProperty || change.Property == KeepsMaskProperty)
        {
            ShowMask();
        }
        else if (change.Property == SinkProperty)
        {
            _sinkReveal = null;
            AimEye();
        }
        else if (change.Property == RevealSourceProperty || change.Property == ShowsEyeProperty || change.Property == AutomationProperties.NameProperty)
        {
            AimEye();
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (e.Text is { Length: > 0 } text)
        {
            foreach (var c in text)
            {
                // Control characters arrive here on some platforms; they are keystrokes, not
                // password characters, and a tab that became part of a master password would be
                // impossible to reproduce on another machine.
                if (!char.IsControl(c))
                {
                    CharacterTyped?.Invoke(this, c);
                    Sink?.Type(c);
                }
            }
        }

        e.Handled = true;
        base.OnTextInput(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        switch (e.Key)
        {
            case Key.V when e.KeyModifiers == CommandModifier() && CanPaste:
                Paste();
                e.Handled = true;
                break;

            case Key.Back:
                BackspacePressed?.Invoke(this, EventArgs.Empty);
                Sink?.Backspace();
                e.Handled = true;
                break;

            case Key.Escape:
                // Left unhandled so that it reaches the form around the field, whose Cancel it also is.
                ClearRequested?.Invoke(this, EventArgs.Empty);
                Sink?.Clear();
                break;

            case Key.Enter:
                Submitted?.Invoke(this, EventArgs.Empty);
                e.Handled = Submitted is not null;

                if (Sink is ISubmittingSink submitting)
                {
                    PasteCompleted = submitting.Submit();
                    e.Handled = true;
                }

                break;

            default:
                break;
        }

        base.OnKeyDown(e);
    }

    /// <summary>Whether the paste gesture would paste here.</summary>
    internal bool CanPaste => AllowsPaste && PasteTarget() is not null;

    /// <summary>Pastes as the paste gesture does, for the Edit menu, which takes that gesture on macOS before the field sees it.</summary>
    internal void Paste()
    {
        if (AllowsPaste && PasteTarget() is { } paste)
        {
            PasteCompleted = paste();
        }
    }

    private Func<Task>? PasteTarget() => Sink is { } sink ? sink.Paste : Pasting;

    /// <summary>
    /// The modifier this platform uses for editing commands: Cmd on macOS, Ctrl elsewhere.
    /// </summary>
    /// <remarks>
    /// Asked of the platform rather than written down. Spelling it <c>Control or Meta</c> would
    /// accept Win+V on Windows, which is the key that opens clipboard history — the one place a
    /// person's previous secrets are listed.
    /// </remarks>
    private static KeyModifiers CommandModifier() =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers
            ?? KeyModifiers.Control;

    /// <summary>
    /// A peer with no value pattern, which is the entire point of this control.
    /// </summary>
    /// <remarks>
    /// <see cref="ControlAutomationPeer"/> reports a control that can be focused and named. It has
    /// no <c>IValueProvider</c>, so there is no accessibility path that returns text — and since
    /// this control never holds the password, there would be nothing to return in any case.
    /// </remarks>
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

}
