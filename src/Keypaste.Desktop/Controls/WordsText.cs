using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Keypaste.Access;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>A line of keypaste's words with the names in it drawn apart, in the monospace, and read out as one line.</summary>
internal sealed class WordsText : TextBlock
{
    internal static readonly StyledProperty<IReadOnlyList<Word>?> WordsProperty =
        AvaloniaProperty.Register<WordsText, IReadOnlyList<Word>?>(nameof(Words));

    internal static readonly StyledProperty<bool> SetsNamesApartProperty =
        AvaloniaProperty.Register<WordsText, bool>(nameof(SetsNamesApart));

    internal static readonly StyledProperty<string> StrongProperty =
        AvaloniaProperty.Register<WordsText, string>(nameof(Strong), defaultValue: string.Empty);

    internal static readonly StyledProperty<string> BesideProperty =
        AvaloniaProperty.Register<WordsText, string>(nameof(Beside), defaultValue: string.Empty);

    /// <summary>What is drawn behind the part of a command that gives a secret away.</summary>
    public static readonly AttachedProperty<IBrush?> RevealedGroundProperty =
        AvaloniaProperty.RegisterAttached<WordsText, TextBlock, IBrush?>("RevealedGround");

    /// <summary>The line under it.</summary>
    public static readonly AttachedProperty<IBrush?> RevealedLineProperty =
        AvaloniaProperty.RegisterAttached<WordsText, TextBlock, IBrush?>("RevealedLine");

    private readonly List<(int Start, int Length)> _revealed = [];

    static WordsText()
    {
        AffectsRender<WordsText>(RevealedGroundProperty, RevealedLineProperty);
        StrongProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());
        BesideProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());
        WordsProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());
        SetsNamesApartProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());
    }

    /// <summary>The words.</summary>
    internal IReadOnlyList<Word>? Words
    {
        get => GetValue(WordsProperty);
        set => SetValue(WordsProperty, value);
    }

    /// <summary>Whether a word after a name stands three spaces from it and not one, as a project and its environment do in a row.</summary>
    internal bool SetsNamesApart
    {
        get => GetValue(SetsNamesApartProperty);
        set => SetValue(SetsNamesApartProperty, value);
    }

    /// <summary>The part of keypaste's own words that stands out, or nothing.</summary>
    internal string Strong
    {
        get => GetValue(StrongProperty);
        set => SetValue(StrongProperty, value);
    }

    /// <summary>Quiet words after the line, or nothing.</summary>
    internal string Beside
    {
        get => GetValue(BesideProperty);
        set => SetValue(BesideProperty, value);
    }

    public static IBrush? GetRevealedGround(TextBlock line) => line.GetValue(RevealedGroundProperty);

    public static void SetRevealedGround(TextBlock line, IBrush? brush) => line.SetValue(RevealedGroundProperty, brush);

    public static IBrush? GetRevealedLine(TextBlock line) => line.GetValue(RevealedLineProperty);

    public static void SetRevealedLine(TextBlock line, IBrush? brush) => line.SetValue(RevealedLineProperty, brush);

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        foreach (var line in _revealed.SelectMany(part => TextLayout.HitTestTextRange(part.Start, part.Length)))
        {
            var box = line.Translate(origin).Inflate(Token.Of<Thickness>("KpRevealMarkRoom"));
            context.DrawRectangle(GetRevealedGround(this), null, new RoundedRect(box, Token.Of<CornerRadius>("KpRevealMarkRadius")));
            context.DrawRectangle(GetRevealedLine(this), null, new Rect(box.BottomLeft - new Point(0, 1), box.BottomRight));
        }

        base.RenderTextLayout(context, origin);
    }

    // A line doesn't break inside the dashes an option of a command starts with.
    private static string KeepsOptions(string text) =>
        text.Replace(" -", " -\u2060", StringComparison.Ordinal).Replace("\u2060-", "\u2060-\u2060", StringComparison.Ordinal);

    private void Draw()
    {
        var words = Words ?? [];
        InlineCollection runs = [];
        var length = 0;
        _revealed.Clear();

        foreach (var (index, word) in words.Index())
        {
            var isApart = SetsNamesApart && index > 0 && words[index - 1].IsName && word.Text is [' ', ..];
            var text = isApart ? "  " + word.Text : word.StaysWithName ? word.Text.Replace(' ', '\u00A0') : word.IsName ? KeepsOptions(word.Text) : word.Text;

            if (word.Reveals)
            {
                AddRoom();
                _revealed.Add((length, text.Length));
                Add(text, "reveals");
                AddRoom();
            }
            else if (!word.IsName && Strong.Length > 0 && text.IndexOf(Strong, StringComparison.Ordinal) is var at and >= 0)
            {
                Add(text[..at], string.Empty);
                Add(Strong, "strong");
                Add(text[(at + Strong.Length)..], string.Empty);
            }
            else
            {
                Add(text, word.IsName ? "mono" : string.Empty);
            }
        }

        if (Beside.Length > 0)
        {
            Add("   ", string.Empty);
            Add(Beside, "muted");
        }

        Inlines = runs;
        AutomationProperties.SetName(this, Beside.Length > 0 ? $"{Word.Join(words)}, {Beside}" : Word.Join(words));
        AutomationProperties.SetHelpText(this, UseText.Marked(words) is { Length: > 0 } marked ? marked : null);

        // A small space that no line breaks at, for the mark to reach into.
        void AddRoom()
        {
            runs.Add(new Run("\u00A0") { FontSize = Token.Of<double>("KpRevealMarkBesideSize") });
            length++;
        }

        void Add(string text, string look)
        {
            length += text.Length;

            if (text.Length > 0)
            {
                Run run = new(text);

                if (look.Length > 0)
                {
                    run.Classes.Add(look);
                }

                runs.Add(run);
            }
        }
    }
}
