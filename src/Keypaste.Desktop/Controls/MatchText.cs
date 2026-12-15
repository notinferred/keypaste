using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Keypaste.Core;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A line of text with the places a search found in it marked: in yellow and padded, dark text on it in both themes, or bold where
/// <see cref="Bolds"/> asks, as the search's dropdown marks the typed part.
/// </summary>
internal sealed class MatchText : TextBlock
{
    internal static readonly StyledProperty<string?> WholeProperty =
        AvaloniaProperty.Register<MatchText, string?>(nameof(Whole));

    internal static readonly StyledProperty<IReadOnlyList<TextSpan>?> SpansProperty =
        AvaloniaProperty.Register<MatchText, IReadOnlyList<TextSpan>?>(nameof(Spans));

    internal static readonly StyledProperty<bool> BoldsProperty =
        AvaloniaProperty.Register<MatchText, bool>(nameof(Bolds));

    static MatchText()
    {
        WholeProperty.Changed.AddClassHandler<MatchText>((text, _) => text.Compose());
        SpansProperty.Changed.AddClassHandler<MatchText>((text, _) => text.Compose());
        BoldsProperty.Changed.AddClassHandler<MatchText>((text, _) => text.Compose());
    }

    /// <summary>What pads the mark at each side: a thin space, drawn on the mark's yellow.</summary>
    internal const string Pad = " ";

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>The line.</summary>
    internal string? Whole
    {
        get => GetValue(WholeProperty);
        set => SetValue(WholeProperty, value);
    }

    /// <summary>Where the search found its words in the line, in order and apart; nothing marked when empty or absent.</summary>
    internal IReadOnlyList<TextSpan>? Spans
    {
        get => GetValue(SpansProperty);
        set => SetValue(SpansProperty, value);
    }

    /// <summary>Whether the marks are bold rather than yellow.</summary>
    internal bool Bolds
    {
        get => GetValue(BoldsProperty);
        set => SetValue(BoldsProperty, value);
    }

    private void Compose()
    {
        var whole = Whole ?? string.Empty;
        List<TextSpan> spans = [.. (Spans ?? []).Where(span => span.Length > 0 && span.Start >= 0 && span.Start + span.Length <= whole.Length).OrderBy(span => span.Start)];
        Inlines?.Clear();

        if (spans.Count == 0)
        {
            Text = whole;
            return;
        }

        Text = null;
        Inlines ??= [];
        var at = 0;

        foreach (var span in spans)
        {
            if (span.Start < at)
            {
                continue;
            }

            Inlines.Add(new Run(whole[at..span.Start]));
            Inlines.Add(Marked(whole.Substring(span.Start, span.Length)));
            at = span.Start + span.Length;
        }

        Inlines.Add(new Run(whole[at..]));
    }

    private Run Marked(string found)
    {
        if (Bolds)
        {
            return new Run(found) { FontWeight = FontWeight.SemiBold };
        }

        // A thin space each side pads the mark, so it reads as a mark round its letters rather than a sliver over them; a run can hold no padding of its own.
        var marked = new Run(string.Concat(Pad, found, Pad));
        marked.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("KpMatch"));
        marked.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("KpOnMatch"));
        return marked;
    }

    /// <summary>What a screen reader reads: the whole line, unmarked.</summary>
    public override string ToString() => Whole ?? string.Empty;
}
