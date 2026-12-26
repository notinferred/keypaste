using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A form's password field: a frame, its eye, and inside it the one <see cref="SecretEditor"/>, masked unless <see cref="ShowsWhileInFront"/>, that every secret is typed into.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not <c>TextBox</c> with a <c>PasswordChar</c>.</b> Avalonia's <c>TextBoxAutomationPeer</c> implements <c>IValueProvider</c> and
/// returns <c>Owner.Text</c>, so a master password typed into a <c>TextBox</c> is readable over AT-SPI or UI Automation by another process
/// of the person's, and its undo stack keeps every partial password as a string nobody can wipe (THREATS T-22).
/// </para>
/// <para>
/// <b>It holds no password.</b> The editor sends each key to the <see cref="Sink"/>, a buffer that zeroes what it frees, and draws one
/// dot per character with its caret among them; the arrows, Home, End and a click move the caret, and typing, Backspace, Delete and paste
/// replace a selection or act where it stands. Cut, Copy and undo stay disabled even when the eye is on.
/// Neither this field's peer nor the editor's has a value pattern.
/// </para>
/// <para>
/// <b>Its eye.</b> Every hidden input has an eye inside its end (DESIGN Interaction 9). It shows the value through a
/// <see cref="RevealedValue"/> asking <see cref="RevealSource"/>, or the sink's own entered characters, only while shown.
/// With <see cref="ShowsWhileInFront"/> there is none: the value shows as an item's secrets do in Edit, and hides as they do.
/// </para>
/// <para>
/// <b>Focus.</b> The editor takes the keyboard: focusing this field, from code or a click on its frame, hands it on, and the field is no
/// tab stop of its own, so Tab reaches the editor once.
/// </para>
/// </remarks>
internal sealed class MaskedInput : TemplatedControl
{
    /// <summary>Where the characters go.</summary>
    internal static readonly StyledProperty<ICaretSink?> SinkProperty =
        AvaloniaProperty.Register<MaskedInput, ICaretSink?>(nameof(Sink));

    /// <summary>How many characters the sink holds, which is all this field knows; the editor draws again as it changes.</summary>
    internal static readonly StyledProperty<int> MaskedLengthProperty =
        AvaloniaProperty.Register<MaskedInput, int>(nameof(MaskedLength));

    /// <summary>What the empty field says, in words, never a value.</summary>
    internal static readonly StyledProperty<string?> PlaceholderTextProperty =
        AvaloniaProperty.Register<MaskedInput, string?>(nameof(PlaceholderText));

    /// <summary>What the eye shows, read only while shown; the sink's entered characters when unset.</summary>
    internal static readonly StyledProperty<IRevealSource?> RevealSourceProperty =
        AvaloniaProperty.Register<MaskedInput, IRevealSource?>(nameof(RevealSource));

    /// <summary>Whether the field stays masked, with no eye, as the unlock card's master password does (DESIGN, browser-field).</summary>
    internal static readonly StyledProperty<bool> StaysMaskedProperty =
        AvaloniaProperty.Register<MaskedInput, bool>(nameof(StaysMasked));

    /// <summary>Whether a shown value wraps to its lines, as a secret in Edit does, rather than staying on one.</summary>
    internal static readonly StyledProperty<bool> DrawsLinesProperty =
        SecretEditor.DrawsLinesProperty.AddOwner<MaskedInput>();

    /// <summary>Whether the value shows while it is typed, as an item's secrets do in Edit, instead of behind an eye.</summary>
    internal static readonly StyledProperty<bool> ShowsWhileInFrontProperty =
        SecretEditor.ShowsWhileInFrontProperty.AddOwner<MaskedInput>();

    /// <summary>Whether a value shown while typed is hidden for now.</summary>
    internal static readonly StyledProperty<bool> MaskedProperty =
        SecretEditor.MaskedProperty.AddOwner<MaskedInput>();

    private SecretEditor? _editor;
    private RevealedValue? _revealed;
    private RevealButton? _eye;

    static MaskedInput()
    {
        FocusableProperty.OverrideDefaultValue<MaskedInput>(true);
        KeyboardNavigation.IsTabStopProperty.OverrideDefaultValue<MaskedInput>(false);
    }

    public MaskedInput() => FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;

    /// <summary>Raised on Return, which the field leaves to the form when nobody listens.</summary>
    internal event EventHandler? Submitted;

    internal ICaretSink? Sink
    {
        get => GetValue(SinkProperty);
        set => SetValue(SinkProperty, value);
    }

    internal int MaskedLength
    {
        get => GetValue(MaskedLengthProperty);
        set => SetValue(MaskedLengthProperty, value);
    }

    internal string? PlaceholderText
    {
        get => GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    internal IRevealSource? RevealSource
    {
        get => GetValue(RevealSourceProperty);
        set => SetValue(RevealSourceProperty, value);
    }

    internal bool StaysMasked
    {
        get => GetValue(StaysMaskedProperty);
        set => SetValue(StaysMaskedProperty, value);
    }

    internal bool DrawsLines
    {
        get => GetValue(DrawsLinesProperty);
        set => SetValue(DrawsLinesProperty, value);
    }

    internal bool ShowsWhileInFront
    {
        get => GetValue(ShowsWhileInFrontProperty);
        set => SetValue(ShowsWhileInFrontProperty, value);
    }

    internal bool Masked
    {
        get => GetValue(MaskedProperty);
        set => SetValue(MaskedProperty, value);
    }

    /// <summary>The editor the characters are typed into.</summary>
    internal SecretEditor? Editor => _editor;

    /// <summary>The cell its eye shows the value in.</summary>
    internal RevealedValue? RevealCell => _revealed;

    /// <summary>Its own eye, inside its end.</summary>
    internal RevealButton? Eye => _eye;

    /// <summary>Whether the paste gesture would paste here.</summary>
    internal bool CanPaste => _editor?.CanPaste == true;

    /// <summary>The paste this field last started, for a test to await.</summary>
    internal Task PasteCompleted => _editor?.PasteCompleted ?? Task.CompletedTask;

    /// <summary>What its eye shows: <see cref="RevealSource"/>, or what was typed into the sink; nothing where the field stays masked or needs no eye.</summary>
    private IRevealSource? Revealing => StaysMasked || ShowsWhileInFront ? null : RevealSource ?? Sink?.RevealEntered();

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnApplyTemplate(e);
        _editor = e.NameScope.Find<SecretEditor>("PART_Editor");
        _revealed = e.NameScope.Find<RevealedValue>("PART_Revealed");
        _eye = e.NameScope.Find<RevealButton>("PART_Eye");
        NameEditor();
        AimEye();
        OnShownChanged();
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == SinkProperty || change.Property == RevealSourceProperty || change.Property == StaysMaskedProperty || change.Property == ShowsWhileInFrontProperty)
        {
            AimEye();
        }
        else if (change.Property == MaskedLengthProperty)
        {
            OnShownChanged();
        }
        else if (change.Property == AutomationProperties.NameProperty || change.Property == AutomationProperties.LabeledByProperty)
        {
            NameEditor();
            AimEye();
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnGotFocus(e);

        if (ReferenceEquals(e.Source, this))
        {
            _editor?.Focus(e.NavigationMethod, e.KeyModifiers);
        }
        else if (ReferenceEquals(e.Source, _editor))
        {
            // A refused submission hands the keyboard back without a navigation method.
            PseudoClasses.Set(":keyboard-edit", e.NavigationMethod != NavigationMethod.Pointer);
            OnShownChanged();
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        PseudoClasses.Set(":keyboard-edit", false);
        OnShownChanged();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerPressed(e);

        // A press on the frame around the editor, rather than on it, puts the caret at the end.
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && _editor is { } editor)
        {
            editor.Focus(NavigationMethod.Pointer);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        switch (e.Key)
        {
            // Left unhandled so that it reaches the form around the field, whose Cancel it also is.
            case Key.Escape:
                Sink?.Clear();
                break;

            case Key.Enter:
                Submitted?.Invoke(this, EventArgs.Empty);
                e.Handled = Submitted is not null;
                break;

            default:
                break;
        }

        base.OnKeyDown(e);
    }

    private void OnShownChanged()
    {
        var shown = _revealed is not null && ReferenceEquals(RevealedValue.Shown, _revealed);
        // The eye owns the reveal. While typing, the editor must draw the same glyphs it hit-tests, and only the editor draws lines.
        var editing = shown && _editor is { Sink.Length: > 0 } editor && (editor.IsFocused || DrawsLines);
        _editor?.ShowFromEye(editing ? _revealed : null);
        PseudoClasses.Set(":revealed", shown && !editing);
        PseudoClasses.Set(":editing-reveal", editing);
    }

    // The editor is what has the keyboard, so a screen reader names it as it names the field.
    private void NameEditor()
    {
        if (_editor is not null)
        {
            AutomationProperties.SetName(_editor, AutomationProperties.GetName(this));
            AutomationProperties.SetLabeledBy(_editor, AutomationProperties.GetLabeledBy(this));
        }
    }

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
            _eye.IsVisible = Revealing is not null;
        }
    }

    /// <summary>A peer with a name and no value pattern: nothing on the accessibility bus returns what is typed here.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);
}
