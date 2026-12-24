using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A field's value in its cell, with its icons in the slot at the row's end: for a masked value its eye, for a web address its open
/// icon, then copy. The icons are faint at rest and full while the pointer is over the row or the keyboard is in it, take Tab, and are
/// named by their action and the field's label, never the value. A click on the value's text selects it, as in any text view; only
/// the copy icon, the Copy command on a selection, the row's menu and the copy shortcuts copy.
/// </summary>
/// <remarks>
/// <para>
/// A plain value is a <see cref="SelectableValueText"/>, and a selection copied out of it goes through
/// <see cref="ClipboardProperty"/>'s countdown as every copy does. A masked value is a <see cref="RevealedValue"/>, which draws
/// the characters itself and publishes nothing, and is never selectable text.
/// </para>
/// <para>
/// The copy icon runs <see cref="Command"/>, the row's existing copy command, so the clipboard clears as it always has. Whichever way
/// the field was copied, by its icon, the menus, a shortcut or a selection, its copy lands under the field's label, and the icon gives
/// way to a check for <see cref="CheckShownFor"/> beside the clipboard's toast naming the field.
/// </para>
/// </remarks>
internal sealed class CopyableValue : FieldCell
{
    internal static readonly TimeSpan CheckShownFor = TimeSpan.FromSeconds(1.2);

    /// <summary>What the copy icon runs.</summary>
    internal static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<CopyableValue, ICommand?>(nameof(Command));

    /// <summary>The field's label, which the icons' names and tooltips say after their action and its copies land under: never the value.</summary>
    internal static readonly StyledProperty<string?> SubjectProperty =
        AvaloniaProperty.Register<CopyableValue, string?>(nameof(Subject));

    /// <summary>What the copy icon's tooltip says, such as its shortcut; its name and the subject when unset.</summary>
    internal static readonly StyledProperty<string?> CopyTipProperty =
        AvaloniaProperty.Register<CopyableValue, string?>(nameof(CopyTip));

    /// <summary>Whether its value is masked, so the reveal eye shows before the copy icon.</summary>
    internal static readonly StyledProperty<bool> MaskedProperty =
        AvaloniaProperty.Register<CopyableValue, bool>(nameof(Masked));

    /// <summary>What a ⌘-click on the value's text, a Ctrl-click off macOS, or the open icon before copy runs, such as opening a website.</summary>
    internal static readonly StyledProperty<ICommand?> CommandClickProperty =
        AvaloniaProperty.Register<CopyableValue, ICommand?>(nameof(CommandClick));

    /// <summary>The icon of the button that runs <see cref="CommandClick"/>: <c>external-link</c> to open, <c>mail</c> to write.</summary>
    internal static readonly StyledProperty<string> ClickIconProperty =
        AvaloniaProperty.Register<CopyableValue, string>(nameof(ClickIcon), "external-link");

    /// <summary>What that button does, its name and tooltip before the subject: Open by default, Write for an email address.</summary>
    internal static readonly StyledProperty<string?> ClickVerbProperty =
        AvaloniaProperty.Register<CopyableValue, string?>(nameof(ClickVerb));

    /// <summary>
    /// Whether its actions are DESIGN's hover buttons, an icon and a word each, such as Reveal and Copy, shown only while the row is pointed at
    /// or holds the keyboard (DESIGN, Hover buttons; Field row); otherwise faint icons in the slot.
    /// </summary>
    internal static readonly StyledProperty<bool> WordsProperty =
        AvaloniaProperty.Register<CopyableValue, bool>(nameof(Words));

    /// <summary>The copy button's word in <see cref="Words"/>, such as Copy code for a one-time code; Copy by default.</summary>
    internal static readonly StyledProperty<string?> CopyWordProperty =
        AvaloniaProperty.Register<CopyableValue, string?>(nameof(CopyWord));

    /// <summary>A control after its own actions, such as the field's ⋯ menu.</summary>
    internal static readonly StyledProperty<Control?> MoreProperty =
        AvaloniaProperty.Register<CopyableValue, Control?>(nameof(More));

    /// <summary>The clock <see cref="CheckShownFor"/> and a revealed value's time run on, inherited so a test can set it on a window.</summary>
    internal static readonly AttachedProperty<TimeProvider> ClockProperty =
        AvaloniaProperty.RegisterAttached<CopyableValue, Control, TimeProvider>("Clock", TimeProvider.System, inherits: true);

    /// <summary>The clipboard copies go through, inherited from the shell, so the check shows only once a copy reached it.</summary>
    internal static readonly AttachedProperty<ClipboardCountdown?> ClipboardProperty =
        AvaloniaProperty.RegisterAttached<CopyableValue, Control, ClipboardCountdown?>("Clipboard", null, inherits: true);

    private readonly FieldActionButton _copy;
    private readonly RevealButton _reveal;
    private readonly FieldActionButton _open;
    private readonly KpIcon _copyGlyph = new() { Name = "CopyGlyph", Icon = "copy", Classes = { "small" } };
    private readonly KpIcon _copiedGlyph = new() { Name = "CopiedGlyph", Icon = "check", Classes = { "small" }, IsVisible = false };
    private ClipboardCountdown? _clipboard;
    private ITimer? _check;
    private long _ignoreThrough;
    private long _feedbackVersion;
    private IPointer? _pressedPointer;
    private SelectableTextBlock? _pressedText;

    private readonly KpIcon _openGlyph = new() { Icon = "external-link", Classes = { "small" } };
    private readonly TextBlock _openWord = new() { Text = Strings.Open, Classes = { "gives-way" } };
    private readonly TextBlock _copyWord = new() { Text = Strings.Copy, Classes = { "gives-way" } };

    private readonly KpIcon _copyHint = new() { Classes = { "key-hint" }, Icon = Platform.ShortcutText.ReturnIcon };

    public CopyableValue()
    {
        _reveal = new RevealButton { Name = "RevealToggle", IsVisible = false };
        _open = new FieldActionButton
        {
            Name = "OpenButton",
            IsVisible = false,
            Content = new StackPanel { Classes = { "action-words" }, Children = { _openGlyph, _openWord } },
        };
        _copy = new FieldActionButton
        {
            Name = "CopyButton",
            Content = new StackPanel
            {
                Classes = { "action-words" },
                Children = { new Panel { Children = { _copyGlyph, _copiedGlyph } }, _copyWord, _copyHint },
            },
        };
        _copiedGlyph.Bind(KpIcon.ForegroundProperty, _copiedGlyph.GetResourceObservable("KpSuccess"));
        Actions = new StackPanel { Classes = { "slot-buttons" }, Children = { _reveal, _open, _copy } };
        DressButtons();

        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnReleasedOverText, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(SelectableTextBlock.CopyingToClipboardEvent, OnCopyingSelection, RoutingStrategies.Bubble);
        NameIcons();
    }

    protected override Type StyleKeyOverride => typeof(FieldCell);

    internal ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    internal string? Subject
    {
        get => GetValue(SubjectProperty);
        set => SetValue(SubjectProperty, value);
    }

    internal string? CopyTip
    {
        get => GetValue(CopyTipProperty);
        set => SetValue(CopyTipProperty, value);
    }

    internal bool Words
    {
        get => GetValue(WordsProperty);
        set => SetValue(WordsProperty, value);
    }

    internal Control? More
    {
        get => GetValue(MoreProperty);
        set => SetValue(MoreProperty, value);
    }

    internal string? CopyWord
    {
        get => GetValue(CopyWordProperty);
        set => SetValue(CopyWordProperty, value);
    }

    internal string ClickIcon
    {
        get => GetValue(ClickIconProperty);
        set => SetValue(ClickIconProperty, value);
    }

    internal string? ClickVerb
    {
        get => GetValue(ClickVerbProperty);
        set => SetValue(ClickVerbProperty, value);
    }

    internal bool Masked
    {
        get => GetValue(MaskedProperty);
        set => SetValue(MaskedProperty, value);
    }

    internal ICommand? CommandClick
    {
        get => GetValue(CommandClickProperty);
        set => SetValue(CommandClickProperty, value);
    }

    /// <summary>The copy icon, which takes Tab.</summary>
    internal Button CopyButton => _copy;

    /// <summary>The reveal eye, shown for a masked value.</summary>
    internal RevealButton RevealToggle => _reveal;

    /// <summary>The open icon, shown for a value its <see cref="CommandClick"/> opens.</summary>
    internal Button OpenButton => _open;

    /// <summary>Whether the copy icon shows its check.</summary>
    internal bool ShowsCheck => _copiedGlyph.IsVisible;

    protected override bool SaysCopied => ShowsCheck;

    private SelectableTextBlock? TextCell =>
        Content is SelectableTextBlock cell ? cell : (Content as ILogical)?.GetLogicalDescendants().OfType<SelectableTextBlock>().FirstOrDefault();

    /// <summary>The masked cell it holds, which the eye shows and hides.</summary>
    private RevealedValue? MaskedCell =>
        Content is RevealedValue cell ? cell : (Content as ILogical)?.GetLogicalDescendants().OfType<RevealedValue>().FirstOrDefault();

    public static ClipboardCountdown? GetClipboard(Control control) => control.GetValue(ClipboardProperty);

    public static void SetClipboard(Control control, ClipboardCountdown? value) => control.SetValue(ClipboardProperty, value);

    /// <summary>Runs the copy icon's command; its check shows once the copy reached the clipboard.</summary>
    internal void Copy()
    {
        if (Command is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Listen(GetValue(ClipboardProperty));

        // A value built inside its content after the content was set, as a template's is, is found once it is in the tree.
        AimReveal();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Listen(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == DataContextProperty || change.Property == CommandProperty
            || change.Property == CommandClickProperty || change.Property == SubjectProperty)
        {
            ResetField();
        }

        if (change.Property == SubjectProperty || change.Property == CopyTipProperty || change.Property == ClickVerbProperty)
        {
            NameIcons();
        }

        if (change.Property == WordsProperty)
        {
            DressButtons();
            ShowOpen();
        }
        else if (change.Property == KeyHintsProperty)
        {
            _reveal.KeyHint = KeyHints ? Platform.ShortcutText.Chord("R") : null;
        }
        else if (change.Property == MoreProperty)
        {
            var buttons = (StackPanel)Actions!;

            if (change.OldValue is Control before)
            {
                buttons.Children.Remove(before);
            }

            if (change.NewValue is Control more)
            {
                buttons.Children.Add(more);
            }
        }
        else if (change.Property == ClickIconProperty)
        {
            _openGlyph.Icon = ClickIcon;
        }
        else if (change.Property == CopyWordProperty || change.Property == ClickVerbProperty)
        {
            _openWord.Text = ClickVerb ?? Strings.Open;
            UpdateCopyWord();
        }
        else if (change.Property == ContentProperty || change.Property == MaskedProperty)
        {
            AimReveal();
        }
        else if (change.Property == CommandProperty)
        {
            _copy.Command = Command;
        }
        else if (change.Property == CommandClickProperty)
        {
            if (change.OldValue is ICommand old)
            {
                old.CanExecuteChanged -= OnOpenChanged;
            }

            if (change.NewValue is ICommand opens)
            {
                opens.CanExecuteChanged += OnOpenChanged;
            }

            _open.Command = CommandClick;
            ShowOpen();
        }
        else if (change.Property == ClipboardProperty && this.IsAttachedToVisualTree())
        {
            Listen(change.GetNewValue<ClipboardCountdown?>());
        }
    }

    private void Listen(ClipboardCountdown? clipboard)
    {
        if (_clipboard is not null)
        {
            _clipboard.Landed -= OnLanded;
        }

        _clipboard = clipboard;
        ResetField();

        if (_clipboard is not null)
        {
            _clipboard.Landed += OnLanded;
        }
    }

    private void ResetField()
    {
        // A release or an unfinished selection belongs to the item where it started.
        if (_pressedPointer?.Captured is Visual target && this.IsVisualAncestorOf(target))
        {
            _pressedPointer.Capture(null);
        }

        _pressedPointer = null;
        _pressedText = null;
        _copy.CancelPress();
        _reveal.CancelPress();
        _open.CancelPress();
        if (TextCell is { } text)
        {
            text.SelectionStart = 0;
            text.SelectionEnd = 0;
        }

        _ignoreThrough = _clipboard?.CopyRequests ?? 0;
        _feedbackVersion++;
        ClearCheck();
    }

    private void ClearCheck()
    {
        _check?.Dispose();
        _check = null;
        if (ShowsCheck)
        {
            HideCheck();
        }
    }

    // A menu, shortcut or selection can also send a copy under this field's label.
    private void OnLanded(string label, long request, CopySource? source)
    {
        if (request <= _ignoreThrough)
        {
            return;
        }

        // A later success supersedes even a check still waiting for the UI thread.
        var version = ++_feedbackVersion;
        var matches = Subject is { Length: > 0 } subject && string.Equals(label, subject, StringComparison.Ordinal)
            && ReferenceEquals(source, (DataContext as ICountsCopies)?.CopySource);
        if (matches || ShowsCheck)
        {
            Dispatcher.UIThread.Post(() => UpdateCheck(version, matches));
        }
    }

    private void UpdateCheck(long version, bool matches)
    {
        if (_feedbackVersion != version)
        {
            return;
        }

        if (!matches)
        {
            ClearCheck();
            return;
        }

        PseudoClasses.Set(":copied", true);
        _copyGlyph.IsVisible = false;
        _copiedGlyph.IsVisible = true;
        UpdateCopyWord();
        _check?.Dispose();
        _check = GetValue(ClockProperty).CreateTimer(
            _ => Dispatcher.UIThread.Post(() =>
            {
                if (_feedbackVersion == version)
                {
                    HideCheck();
                }
            }),
            null,
            CheckShownFor,
            Timeout.InfiniteTimeSpan);
    }

    private void HideCheck()
    {
        PseudoClasses.Set(":copied", false);
        _copyGlyph.IsVisible = true;
        _copiedGlyph.IsVisible = false;
        UpdateCopyWord();
    }

    private void UpdateCopyWord()
    {
        _copyWord.Text = ShowsCheck ? Strings.Copied : CopyWord ?? Strings.Copy;
        RemeasureWords();
    }

    private void DressButtons()
    {
        Classes.Set("words", Words);
        _reveal.ShowsWord = Words;

        foreach (var button in new Button[] { _reveal, _open, _copy })
        {
            button.Classes.Set("icon", !Words);
            button.Classes.Set("ghost", !Words);
            button.Classes.Set("sm", !Words);
            button.Classes.Set("hover-button", Words);
        }
    }

    private void NameIcons()
    {
        var subject = Subject is { Length: > 0 } said ? said : null;
        var copy = subject is null ? Strings.Copy : UseText.Copy(subject);
        AutomationProperties.SetName(_copy, copy);
        ToolTip.SetTip(_copy, CopyTip ?? copy);
        var open = ClickVerb is { Length: > 0 } verb ? subject is null ? verb : $"{verb} {subject}"
            : subject is null ? Strings.Open : UseText.Open(subject);
        AutomationProperties.SetName(_open, open);
        ToolTip.SetTip(_open, open);
        _reveal.Subject = subject;
    }

    private void AimReveal()
    {
        _reveal.Target = Masked ? MaskedCell : null;
        _reveal.IsVisible = Masked;
        ShowOpen();
    }

    private void OnOpenChanged(object? sender, EventArgs e) => ShowOpen();

    // A masked value opens only through its explicit hover button. Its text is never clicked.
    private void ShowOpen()
    {
        _open.IsVisible = (!Masked || Words) && CommandClick?.CanExecute(null) == true;
        RemeasureWords();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            _pressedPointer = e.Pointer;
            _pressedText = source.FindAncestorOfType<SelectableTextBlock>(includeSelf: true);
        }
    }

    // A ⌘-click on the text opens what it names, as a link would; any other click is the text's own, to select.
    private void OnReleasedOverText(object? sender, PointerReleasedEventArgs e)
    {
        var pressed = _pressedText;
        var samePointer = ReferenceEquals(_pressedPointer, e.Pointer);
        _pressedPointer = null;
        _pressedText = null;
        if (samePointer && pressed is not null && CommandClick is { } open
            && e.InitialPressMouseButton == MouseButton.Left
            && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
            && e.Source is Visual source
            && ReferenceEquals(pressed, source.FindAncestorOfType<SelectableTextBlock>(includeSelf: true))
            && this.IsVisualAncestorOf(pressed)
            && new Rect(pressed.Bounds.Size).Contains(e.GetPosition(pressed))
            && open.CanExecute(null))
        {
            open.Execute(null);
        }
    }

    private void OnCopyingSelection(object? sender, RoutedEventArgs e)
    {
        if (e.Source is SelectableTextBlock { SelectedText: { Length: > 0 } selection } && GetValue(ClipboardProperty) is { } clipboard)
        {
            e.Handled = true;
            _ = DataContext is ICountsCopies item
                ? item.CopyCountedAsync(clipboard, () => clipboard.CopyAsync(selection, Subject ?? Strings.Selection, item.CopySource))
                : clipboard.CopyAsync(selection, Subject ?? Strings.Selection);
        }
    }
}
