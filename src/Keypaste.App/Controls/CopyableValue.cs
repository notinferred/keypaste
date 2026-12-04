using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.App.Clipboard;
using Keypaste.App.Resources;

namespace Keypaste.App.Controls;

/// <summary>
/// A field's value with its copy icon at its end, and for a masked value its reveal eye before it. The icons show while the
/// pointer is over the row or the keyboard is in it, take Tab, and are named by their action and the field's label, never the
/// value. A click on the value's text selects it, as in any text view; only the copy icon, the Copy command on a selection
/// and the row's menu copy.
/// </summary>
/// <remarks>
/// <para>
/// A plain value is a <see cref="SelectableValueText"/>, and a selection copied out of it goes through
/// <see cref="ClipboardProperty"/>'s countdown as every copy does. A masked value is a <see cref="RevealedValue"/>, which draws
/// the characters itself and publishes nothing, and is never selectable text.
/// </para>
/// <para>
/// The copy icon runs <see cref="Command"/>, the row's existing copy command, so the clipboard clears as it always has, and
/// gives way to a check for <see cref="CheckShownFor"/> once the copy reached the clipboard, beside the clipboard's toast.
/// </para>
/// </remarks>
internal sealed class CopyableValue : ContentControl
{
    internal static readonly TimeSpan CheckShownFor = TimeSpan.FromSeconds(1.2);

    /// <summary>What the copy icon runs.</summary>
    internal static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<CopyableValue, ICommand?>(nameof(Command));

    /// <summary>The field's label, which the icons' names and tooltips say after their action: never the value.</summary>
    internal static readonly StyledProperty<string?> SubjectProperty =
        AvaloniaProperty.Register<CopyableValue, string?>(nameof(Subject));

    /// <summary>What the copy icon's tooltip says, such as its shortcut; its name and the subject when unset.</summary>
    internal static readonly StyledProperty<string?> CopyTipProperty =
        AvaloniaProperty.Register<CopyableValue, string?>(nameof(CopyTip));

    /// <summary>Whether its value is masked, so the reveal eye shows before the copy icon.</summary>
    internal static readonly StyledProperty<bool> MaskedProperty =
        AvaloniaProperty.Register<CopyableValue, bool>(nameof(Masked));

    /// <summary>What a ⌘-click on the value's text, or a Ctrl-click off macOS, runs, such as opening a website.</summary>
    internal static readonly StyledProperty<ICommand?> CommandClickProperty =
        AvaloniaProperty.Register<CopyableValue, ICommand?>(nameof(CommandClick));

    /// <summary>The clock <see cref="CheckShownFor"/> runs on, inherited so a test can set it on a window.</summary>
    internal static readonly AttachedProperty<TimeProvider> ClockProperty =
        AvaloniaProperty.RegisterAttached<CopyableValue, Control, TimeProvider>("Clock", TimeProvider.System, inherits: true);

    /// <summary>The clipboard copies are judged by, inherited from the shell, so the check shows only once a copy reached it.</summary>
    internal static readonly AttachedProperty<ClipboardCountdown?> ClipboardProperty =
        AvaloniaProperty.RegisterAttached<CopyableValue, Control, ClipboardCountdown?>("Clipboard", null, inherits: true);

    /// <summary>The room its value has, for a masked value drawn at a width a reveal cannot change.</summary>
    internal static readonly DirectProperty<CopyableValue, double> ValueWidthProperty =
        AvaloniaProperty.RegisterDirect<CopyableValue, double>(nameof(ValueWidth), control => control.ValueWidth);

    private Button? _copy;
    private RevealButton? _reveal;
    private Control? _value;
    private ITimer? _check;
    private double _valueWidth;

    public CopyableValue()
    {
        AddHandler(PointerReleasedEvent, OnReleasedOverText, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(SelectableTextBlock.CopyingToClipboardEvent, OnCopyingSelection, RoutingStrategies.Bubble);
    }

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

    internal double ValueWidth
    {
        get => _valueWidth;
        private set => SetAndRaise(ValueWidthProperty, ref _valueWidth, value);
    }

    /// <summary>The copy icon, which takes Tab.</summary>
    internal Button? CopyButton => _copy;

    /// <summary>The reveal eye, shown for a masked value.</summary>
    internal RevealButton? RevealToggle => _reveal;

    /// <summary>The masked cell it holds, which the eye shows and hides.</summary>
    private RevealedValue? MaskedCell =>
        Content is RevealedValue cell ? cell : (Content as ILogical)?.GetLogicalDescendants().OfType<RevealedValue>().FirstOrDefault();

    public static ClipboardCountdown? GetClipboard(Control control) => control.GetValue(ClipboardProperty);

    public static void SetClipboard(Control control, ClipboardCountdown? value) => control.SetValue(ClipboardProperty, value);

    /// <summary>Runs the copy icon's command, and shows its check once the copy reached the clipboard.</summary>
    internal void Copy()
    {
        if (Command is not { } command || !command.CanExecute(null))
        {
            return;
        }

        var clipboard = GetValue(ClipboardProperty);
        var landedBefore = clipboard?.Landings;
        command.Execute(null);

        if (clipboard is not null && command is IAsyncRelayCommand { ExecutionTask: { } copying })
        {
            _ = ShowCheckOnceCopiedAsync(copying, clipboard, landedBefore);
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnApplyTemplate(e);

        if (_copy is not null)
        {
            _copy.Click -= OnCopyClicked;
        }

        _copy = e.NameScope.Find<Button>("CopyButton");
        _reveal = e.NameScope.Find<RevealButton>("RevealToggle");
        if (_value is not null)
        {
            _value.SizeChanged -= OnValueSized;
        }

        // The value's own column, which the grid sizes after the icons and the gap between them.
        _value = e.NameScope.Find<Control>("Value");

        if (_value is not null)
        {
            _value.SizeChanged += OnValueSized;
        }

        if (_copy is not null)
        {
            _copy.Click += OnCopyClicked;
        }

        NameIcons();
        AimReveal();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == SubjectProperty || change.Property == CopyTipProperty)
        {
            NameIcons();
        }
        else if (change.Property == ContentProperty || change.Property == MaskedProperty)
        {
            AimReveal();
        }
    }

    private void OnValueSized(object? sender, SizeChangedEventArgs e) => MeasureValue();

    // A value takes the whole column, so every row's value ends on one edge and the icons lie over its end.
    private void MeasureValue() => ValueWidth = Math.Max(0, _value?.Bounds.Width ?? 0);

    private void NameIcons()
    {
        var subject = Subject is { Length: > 0 } said ? said : null;

        if (_copy is not null)
        {
            var name = subject is null ? Strings.Copy : ViewModels.UseText.Copy(subject);
            AutomationProperties.SetName(_copy, name);
            ToolTip.SetTip(_copy, CopyTip ?? name);
        }

        _reveal?.Subject = subject;
    }

    private void AimReveal() => _reveal?.Target = Masked ? MaskedCell : null;

    private void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Copy();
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
            _ = DataContext is ViewModels.ICountsCopies item
                ? item.CopyCountedAsync(clipboard, () => clipboard.CopyAsync(selection, Subject ?? Strings.Selection))
                : clipboard.CopyAsync(selection, Subject ?? Strings.Selection);
        }
    }

    private async Task ShowCheckOnceCopiedAsync(Task copying, ClipboardCountdown clipboard, int? landedBefore)
    {
        await Task.WhenAny(copying).ConfigureAwait(true);

        if (!copying.IsCompletedSuccessfully || clipboard.Landings == landedBefore)
        {
            return;
        }

        PseudoClasses.Set(":copied", true);
        _check?.Dispose();
        _check = GetValue(ClockProperty).CreateTimer(
            _ => Dispatcher.UIThread.Post(() => PseudoClasses.Set(":copied", false)),
            null,
            CheckShownFor,
            Timeout.InfiniteTimeSpan);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _check?.Dispose();
        _check = null;
        PseudoClasses.Set(":copied", false);
        base.OnDetachedFromVisualTree(e);
    }
}
