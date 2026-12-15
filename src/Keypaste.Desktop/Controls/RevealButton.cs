using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The toggle beside a masked value: pressing it, by pointer, Space, Enter or a screen reader's activation,
/// shows the value in <see cref="Target"/>, and pressing it again hides it.
/// </summary>
/// <remarks>
/// It says which it will do, in its icon, its word, its tooltip and its accessible name, and names the thing
/// from <see cref="Subject"/>. It asks the cell to reveal and never sees the value, so nothing it says can
/// hold one (T-22).
/// </remarks>
internal sealed class RevealButton : Button
{
    /// <summary>The cell it shows.</summary>
    internal static readonly StyledProperty<RevealedValue?> TargetProperty =
        AvaloniaProperty.Register<RevealButton, RevealedValue?>(nameof(Target));

    /// <summary>The row whose drawn cell it shows, for a button outside that cell's template; <see cref="Target"/> wins when both are set.</summary>
    internal static readonly StyledProperty<IRevealSource?> TargetSourceProperty =
        AvaloniaProperty.Register<RevealButton, IRevealSource?>(nameof(TargetSource));

    /// <summary>What it reveals, in words that come after "Reveal" or "Hide": a name, never a value.</summary>
    internal static readonly StyledProperty<string?> SubjectProperty =
        AvaloniaProperty.Register<RevealButton, string?>(nameof(Subject));

    /// <summary>Whether its word shows beside its icon; an icon alone leaves it to the tooltip.</summary>
    internal static readonly StyledProperty<bool> ShowsWordProperty =
        AvaloniaProperty.Register<RevealButton, bool>(nameof(ShowsWord));

    /// <summary>The key that reveals from the keyboard, shown dim after the word while its row holds the keyboard, such as ⌘R; null for none.</summary>
    internal static readonly StyledProperty<string?> KeyHintProperty =
        AvaloniaProperty.Register<RevealButton, string?>(nameof(KeyHint));

    private readonly KpIcon _icon = new() { Size = 14 };

    private readonly TextBlock _hint = new() { VerticalAlignment = VerticalAlignment.Center, Classes = { "key-hint" } };

    private readonly ToggleWord _word = new() { VerticalAlignment = VerticalAlignment.Center };

    public RevealButton()
    {
        Content = _icon;
        Say();
    }

    internal RevealedValue? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    internal IRevealSource? TargetSource
    {
        get => GetValue(TargetSourceProperty);
        set => SetValue(TargetSourceProperty, value);
    }

    internal string? Subject
    {
        get => GetValue(SubjectProperty);
        set => SetValue(SubjectProperty, value);
    }

    internal string? KeyHint
    {
        get => GetValue(KeyHintProperty);
        set => SetValue(KeyHintProperty, value);
    }

    internal bool ShowsWord
    {
        get => GetValue(ShowsWordProperty);
        set => SetValue(ShowsWordProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    private bool IsShowing =>
        RevealedValue.Shown is { } shown && (Target is { } target ? ReferenceEquals(shown, target) : ReferenceEquals(shown.Source, TargetSource));

    /// <summary>How much room its key hint takes after its word, with the gap before it; 0 while it shows none.</summary>
    internal double HintWidth => _hint.Parent is null ? 0 : _hint.DesiredSize.Width + 6;

    /// <summary>Shows or hides its value as a click does, for its row's ⌘R.</summary>
    internal void Toggle() => OnClick();

    protected override void OnClick()
    {
        base.OnClick();
        (Target ?? CellAsking(TargetSource))?.ToggleReveal();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RevealedValue.ShownChanged += Say;
        Say();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        RevealedValue.ShownChanged -= Say;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == ShowsWordProperty || change.Property == KeyHintProperty)
        {
            _icon.Size = ShowsWord ? 14 : 13;
            _hint.Text = KeyHint;
            Content = null;
            // The icon and word leave their old stack at once, since the button can take its word back within one layout pass.
            (_icon.Parent as StackPanel)?.Children.Clear();
            Content = ShowsWord
                ? KeyHint is { Length: > 0 }
                    ? new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _icon, _word, _hint } }
                    : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _icon, _word } }
                : _icon;
        }
        else if (change.Property == TargetProperty || change.Property == TargetSourceProperty || change.Property == SubjectProperty)
        {
            Say();
        }
    }

    private void Say()
    {
        var showing = IsShowing;
        var word = showing ? Strings.Hide : Strings.Reveal;

        _icon.Icon = showing ? "eye-off" : "eye";
        _word.Text = word;
        AutomationProperties.SetName(this, Subject is { Length: > 0 } subject ? $"{word} {subject}" : word);
        ToolTip.SetTip(this, word);
        (Parent as Control)?.Classes.Set("shows-value", showing);
    }

    /// <summary>The nearest drawn cell asking <paramref name="source"/>, looked for from the button's closest ancestor outward.</summary>
    private RevealedValue? CellAsking(IRevealSource? source)
    {
        if (source is null)
        {
            return null;
        }

        foreach (var ancestor in this.GetVisualAncestors())
        {
            if (ancestor.GetVisualDescendants().OfType<RevealedValue>().FirstOrDefault(cell => ReferenceEquals(cell.Source, source)) is { } cell)
            {
                return cell;
            }
        }

        return null;
    }

    /// <summary>The toggle's word, as wide as the wider of Reveal and Hide in the face it is drawn in, so its neighbours stay where they are when it changes.</summary>
    private sealed class ToggleWord : TextBlock
    {
        protected override Type StyleKeyOverride => typeof(TextBlock);

        protected override Size MeasureOverride(Size availableSize)
        {
            var said = base.MeasureOverride(availableSize);
            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            var widest = new[] { Strings.Reveal, Strings.Hide }.Max(word =>
            {
                using var layout = new TextLayout(word, typeface, FontSize, Foreground);
                return layout.WidthIncludingTrailingWhitespace + Padding.Left + Padding.Right;
            });

            return said.WithWidth(Math.Max(said.Width, widest));
        }
    }
}
