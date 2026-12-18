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

    /// <summary>The clock <see cref="CheckShownFor"/> runs on, inherited so a test can set it on a window.</summary>
    internal static readonly AttachedProperty<TimeProvider> ClockProperty =
        AvaloniaProperty.RegisterAttached<CopyableValue, Control, TimeProvider>("Clock", TimeProvider.System, inherits: true);

    /// <summary>The clipboard copies go through, inherited from the shell, so the check shows only once a copy reached it.</summary>
    internal static readonly AttachedProperty<ClipboardCountdown?> ClipboardProperty =
        AvaloniaProperty.RegisterAttached<CopyableValue, Control, ClipboardCountdown?>("Clipboard", null, inherits: true);

    private readonly Button _copy;
    private readonly RevealButton _reveal;
    private readonly Button _open;
    private readonly KpIcon _copyGlyph = new() { Name = "CopyGlyph", Icon = "copy", Size = 14 };
    private readonly KpIcon _copiedGlyph = new() { Name = "CopiedGlyph", Icon = "check", Size = 14, IsVisible = false };
    private ClipboardCountdown? _clipboard;
    private ITimer? _check;

    // Whether the cell is too narrow for the words, so the hover buttons show their icons only; their names and tooltips keep the words.
    private bool _tight;

    // The actions' width with their words, measured while they last showed.
    private double _wordsWidth;

    // The value cell's padding and edge on both sides (Groups.axaml, FieldCell).
    private const double _valueInset = 18;

    // The spacing between the slot's columns: 4 between icons, and 1 between buttons with words, which the hidden one of Reveal and Open doubles to the design's 2.
    private const double _iconsSpacing = 4;
    private const double _wordsSpacing = 1;

    // The space before a key hint, as its stack and the slot's columns lay it.
    private const double _hintGap = 6;

    public CopyableValue()
    {
        _reveal = new RevealButton { Name = "RevealToggle", Classes = { "icon", "ghost", "sm" }, IsVisible = false };
        _open = new Button { Name = "OpenButton", Classes = { "icon", "ghost", "sm" }, IsVisible = false, Content = new KpIcon { Icon = "external-link", Size = 14 } };
        _glyphs = new Panel { Children = { _copyGlyph, _copiedGlyph } };
        _copy = new Button { Name = "CopyButton", Classes = { "icon", "ghost", "sm" }, Content = _glyphs };
        _copiedGlyph.Bind(KpIcon.ForegroundProperty, _copiedGlyph.GetResourceObservable("KpSuccess"));
        Grid.SetColumn(_copy, 1);

        // Copy keeps the slot's end whatever comes before it, so it is always in the same place.
        Actions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("24,24"),
            ColumnSpacing = _iconsSpacing,
            Children = { _reveal, _open, _copy, _editHint },
        };
        Grid.SetColumn(_editHint, 3);

        _copy.Click += OnCopyClicked;
        _open.Click += OnOpenClicked;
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
        _check?.Dispose();
        _check = null;
        Listen(null);
        HideCheck();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == SubjectProperty || change.Property == CopyTipProperty || change.Property == ClickVerbProperty)
        {
            NameIcons();
        }
        else if (change.Property == WordsProperty)
        {
            _tight = false;
            DressButtons();
            ShowOpen();
        }
        else if (change.Property == ClickIconProperty || change.Property == CopyWordProperty || change.Property == ClickVerbProperty || change.Property == KeyHintsProperty)
        {
            _tight = false;
            DressButtons();
        }
        else if (change.Property == ContentProperty || change.Property == MaskedProperty)
        {
            AimReveal();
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

        if (_clipboard is not null)
        {
            _clipboard.Landed += OnLanded;
        }
    }

    // A copy lands under the label it was made with, which is the field's own, so whichever route copied it the field's icon says so.
    private void OnLanded(string label)
    {
        if (Subject is { Length: > 0 } subject && string.Equals(label, subject, StringComparison.Ordinal))
        {
            Dispatcher.UIThread.Post(ShowCheck);
        }
    }

    private void ShowCheck()
    {
        PseudoClasses.Set(":copied", true);
        _copyGlyph.IsVisible = false;
        _copiedGlyph.IsVisible = true;
        _copyWord.Text = Strings.Copied;
        _check?.Dispose();
        _check = GetValue(ClockProperty).CreateTimer(
            _ => Dispatcher.UIThread.Post(HideCheck),
            null,
            CheckShownFor,
            Timeout.InfiniteTimeSpan);
    }

    private void HideCheck()
    {
        PseudoClasses.Set(":copied", false);
        _copyGlyph.IsVisible = true;
        _copiedGlyph.IsVisible = false;
        _copyWord.Text = CopyWord ?? Strings.Copy;
    }

    private readonly TextBlock _copyWord = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };

    // Return, drawn as the icon library's return, since neither bundled face has the return arrow and a system font's would differ on each system.
    private readonly KpIcon _copyHint = new() { Classes = { "key-hint" }, Icon = "return" };

    private readonly TextBlock _editHint = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Classes = { "key-hint" }, IsVisible = false };

    /// <summary>Whether the row holds the keyboard, so its buttons show with their keys: Reveal ⌘R, Copy Return, and Edit ⌘E or Return twice.</summary>
    internal static readonly StyledProperty<bool> KeyHintsProperty =
        AvaloniaProperty.Register<CopyableValue, bool>(nameof(KeyHints));

    internal bool KeyHints
    {
        get => GetValue(KeyHintsProperty);
        set => SetValue(KeyHintsProperty, value);
    }
    private readonly Panel _glyphs;

    /// <summary>Gives the hover buttons' words up for their icons while the words would not fit beside the value, and takes them back once they do.</summary>
    /// <remarks>Decided on the width the cell is given, not the one it is offered while measured, which can be wider.</remarks>
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Words && Actions is Control actions)
        {
            if (!_tight)
            {
                _wordsWidth = actions.DesiredSize.Width;
            }

            // Beside the value, not merely inside the cell. A hidden value keeps the room a long secret takes whether or not it
            // is shown, so the buttons never change as a reveal starts or ends: what they look like and what they publish says nothing of the value's length.
            var value = (Content as Control)?.GetSelfAndVisualDescendants().OfType<RevealedValue>().FirstOrDefault() is { } masked
                ? masked.RoomForASecret
                : 0;
            // The keys a focused row adds after the words never take the words away: they are counted out.
            var hints = KeyHints ? _reveal.HintWidth + (_copyHint.Parent is null ? 0 : _copyHint.DesiredSize.Width + _hintGap) + (_editHint.IsVisible ? _editHint.DesiredSize.Width + _hintGap : 0) : 0;
            var tight = _wordsWidth - hints + SlotSpacing + value + _valueInset > finalSize.Width;

            // Dressing them again invalidates the measure, so the layout pass runs once more with the new buttons before anything is drawn.
            if (tight != _tight)
            {
                _tight = tight;
                DressButtons();
            }
        }

        return base.ArrangeOverride(finalSize);
    }

    /// <summary>Draws the buttons as faint icons, or as DESIGN's hover buttons with their words, icons only while the words don't fit.</summary>
    private void DressButtons()
    {
        var words = Words && !_tight;
        Classes.Set("words", Words);
        _reveal.ShowsWord = words;
        var openIcon = new KpIcon { Icon = ClickIcon, Size = 14 };
        _open.Content = words
            ? new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { openIcon, new TextBlock { Text = ClickVerb ?? Strings.Open, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } } }
            : openIcon;
        _copyWord.Text = _copiedGlyph.IsVisible ? Strings.Copied : CopyWord ?? Strings.Copy;
        _copy.Content = null;
        (_glyphs.Parent as StackPanel)?.Children.Clear();
        var hints = words && KeyHints;
        (_copyHint.Parent as StackPanel)?.Children.Remove(_copyHint);
        _copy.Content = words
            ? hints
                ? new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { _glyphs, _copyWord, _copyHint } }
                : new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { _glyphs, _copyWord } }
            : _glyphs;
        _reveal.KeyHint = hints ? Platform.ShortcutText.Chord("R") : null;
        _editHint.Text = Platform.ShortcutText.EditHint;
        _editHint.IsVisible = hints;

        foreach (var button in new Button[] { _reveal, _open, _copy })
        {
            button.Classes.Set("icon", !words);
            button.Classes.Set("hover-button", words);
        }

        // Words lay Reveal, Open and Copy side by side, the design's 2 apart, which is the hidden one of Reveal and Open's column and two
        // spacings of 1; icons share the slot's first place, as only one of the eye and open shows.
        ((Grid)Actions!).ColumnDefinitions = new ColumnDefinitions(words ? "Auto,Auto,Auto,Auto" : "24,24,0");
        ((Grid)Actions!).ColumnSpacing = words ? _wordsSpacing : _iconsSpacing;
        Grid.SetColumn(_open, words ? 1 : 0);
        Grid.SetColumn(_copy, words ? 2 : 1);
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

    // A masked value opens only through DESIGN's hover buttons, as a Note's Open does; its text is never clicked.
    private void ShowOpen() => _open.IsVisible = (!Masked || Words) && CommandClick?.CanExecute(null) == true;

    private void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Copy();
    }

    private void OnOpenClicked(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (CommandClick is { } open && open.CanExecute(null))
        {
            open.Execute(null);
        }
    }

    // A ⌘-click on the text opens what it names, as a link would; any other click is the text's own, to select.
    private void OnReleasedOverText(object? sender, PointerReleasedEventArgs e)
    {
        if (CommandClick is { } open
            && e.InitialPressMouseButton == MouseButton.Left
            && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
            && e.Source is Visual source
            && (source as SelectableTextBlock ?? source.FindAncestorOfType<SelectableTextBlock>()) is { } text
            && this.IsVisualAncestorOf(text)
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
                ? item.CopyCountedAsync(clipboard, () => clipboard.CopyAsync(selection, Subject ?? Strings.Selection))
                : clipboard.CopyAsync(selection, Subject ?? Strings.Selection);
        }
    }
}
