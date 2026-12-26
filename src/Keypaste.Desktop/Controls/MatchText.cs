using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Keypaste.Core;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A line of text with the places a search found in it marked: in the match colours, accent-text on no ground as DESIGN draws matched
/// characters, or bold where <see cref="Bolds"/> asks.
/// </summary>
/// <remarks>A type of its own to the styles, for the reason <see cref="RowGrid"/> is: only <c>:is(TextBlock)</c> reaches it.</remarks>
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
            var bold = new Run(found);
            bold.Bind(TextElement.FontWeightProperty, this.GetResourceObservable("KpWeightStrong"));
            return bold;
        }

        // The mark's letters alone, so a marked line is as wide as the same line unmarked, as the drawings set it.
        var marked = new Run(found);
        marked.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("KpMatch"));
        marked.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("KpOnMatch"));
        return marked;
    }

    /// <summary>What a screen reader reads: the whole line, unmarked.</summary>
    public override string ToString() => Whole ?? string.Empty;
}
