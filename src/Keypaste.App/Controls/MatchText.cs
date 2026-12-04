using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;

namespace Keypaste.App.Controls;

/// <summary>A line of text with the first place a search found in it marked in yellow, dark text on it in both themes.</summary>
internal sealed class MatchText : TextBlock
{
    internal static readonly StyledProperty<string?> WholeProperty =
        AvaloniaProperty.Register<MatchText, string?>(nameof(Whole));

    internal static readonly StyledProperty<string?> MatchProperty =
        AvaloniaProperty.Register<MatchText, string?>(nameof(Match));

    static MatchText()
    {
        WholeProperty.Changed.AddClassHandler<MatchText>((text, _) => text.Compose());
        MatchProperty.Changed.AddClassHandler<MatchText>((text, _) => text.Compose());
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>The line.</summary>
    internal string? Whole
    {
        get => GetValue(WholeProperty);
        set => SetValue(WholeProperty, value);
    }

    /// <summary>What the search found, marked where it first appears in any case; nothing marked when empty or absent.</summary>
    internal string? Match
    {
        get => GetValue(MatchProperty);
        set => SetValue(MatchProperty, value);
    }

    private void Compose()
    {
        var whole = Whole ?? string.Empty;
        var match = Match ?? string.Empty;
        var at = match.Length == 0 ? -1 : whole.IndexOf(match, StringComparison.OrdinalIgnoreCase);
        Inlines?.Clear();

        if (at < 0)
        {
            Text = whole;
            return;
        }

        Text = null;
        var marked = new Run(whole.Substring(at, match.Length));
        marked.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("KpMatch"));
        marked.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("KpOnMatch"));
        Inlines ??= [];
        Inlines.Add(new Run(whole[..at]));
        Inlines.Add(marked);
        Inlines.Add(new Run(whole[(at + match.Length)..]));
    }

    /// <summary>What a screen reader reads: the whole line, unmarked.</summary>
    public override string ToString() => Whole ?? string.Empty;
}
