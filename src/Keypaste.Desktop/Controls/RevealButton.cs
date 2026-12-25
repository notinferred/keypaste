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
internal sealed class RevealButton : FieldActionButton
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

    private readonly KpIcon _icon = new() { Classes = { "small" } };

    private readonly TextBlock _hint = new() { VerticalAlignment = VerticalAlignment.Center, Classes = { "key-hint" } };

    private readonly TextBlock _word = new() { Classes = { "gives-way" } };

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

    /// <summary>What a press does now: shows the value, or hides the one it shows.</summary>
    internal string Word => IsShowing ? Strings.Hide : Strings.Reveal;

    internal bool IsShowing =>
        RevealedValue.Shown is { } shown && (Target is { } target ? ReferenceEquals(shown, target) : ReferenceEquals(shown.Source, TargetSource));

    /// <summary>Shows or hides its value as a click does, for its row's ⌘R.</summary>
    internal void Toggle() => OnClick();

    protected override void Activate()
    {
        base.Activate();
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
            _hint.Text = KeyHint;
            Content = null;
            (_icon.Parent as Panel)?.Children.Clear();
            Content = ShowsWord
                ? new OneWidth(_word, KeyHint is { Length: > 0 }
                    ? new StackPanel { Classes = { "action-words" }, Children = { _icon, _word, _hint } }
                    : new StackPanel { Classes = { "action-words" }, Children = { _icon, _word } })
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
        var word = Word;

        _icon.Icon = showing ? "eye-off" : "eye";
        _word.Text = word;
        AutomationProperties.SetName(this, Subject is { Length: > 0 } subject ? $"{word} {subject}" : word);
        BoxMenu.SetTip(this, word);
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

    /// <summary>
    /// Room for the wider of Reveal and Hide in the face the word is drawn in, with the icon and the word centred together in it, so
    /// its neighbours stay where they are when the word changes. An icon whose word gives way takes only its own.
    /// </summary>
    private sealed class OneWidth : Decorator
    {
        private readonly TextBlock _word;

        internal OneWidth(TextBlock word, Control content)
        {
            _word = word;
            content.HorizontalAlignment = HorizontalAlignment.Center;
            Child = content;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var size = base.MeasureOverride(availableSize);

            if (!_word.IsVisible)
            {
                return size;
            }

            var typeface = new Typeface(_word.FontFamily, _word.FontStyle, _word.FontWeight, _word.FontStretch);
            var widest = new[] { Strings.Reveal, Strings.Hide }.Max(word =>
            {
                using var layout = new TextLayout(word, typeface, _word.FontSize, _word.Foreground);
                return layout.WidthIncludingTrailingWhitespace;
            });

            return size.WithWidth(size.Width + Math.Max(0, widest - _word.DesiredSize.Width));
        }
    }
}
