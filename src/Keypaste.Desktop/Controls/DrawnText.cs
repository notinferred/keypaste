using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>One line of text drawn by the control itself, so no accessibility path publishes it (T-22).</summary>
/// <remarks>
/// For what a field shows of a secret being entered, such as the name before a pasted line's masked value: a
/// <see cref="TextBlock"/>'s peer would publish its text as its name. The line is cut with an ellipsis at the control's width.
/// </remarks>
internal sealed class DrawnText : Control
{
    internal static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<DrawnText, string?>(nameof(Text));

    internal static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextBlock.FontFamilyProperty.AddOwner<DrawnText>();

    internal static readonly StyledProperty<double> FontSizeProperty =
        TextBlock.FontSizeProperty.AddOwner<DrawnText>();

    internal static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextBlock.ForegroundProperty.AddOwner<DrawnText>();

    static DrawnText()
    {
        AffectsMeasure<DrawnText>(TextProperty, FontFamilyProperty, FontSizeProperty);
        AffectsRender<DrawnText>(TextProperty, FontFamilyProperty, FontSizeProperty, ForegroundProperty);
    }

    internal string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    internal FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    internal double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    internal IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var text = Layout();
        return new Size(Math.Min(text.WidthIncludingTrailingWhitespace, availableSize.Width), text.Height);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var text = Layout();
        text.MaxLineCount = 1;
        text.MaxTextWidth = Math.Max(1, Bounds.Width);
        text.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(text, default);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new NoneAutomationPeer(this);

    private FormattedText Layout() =>
        new(Text ?? string.Empty, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily), FontSize, Foreground);
}
