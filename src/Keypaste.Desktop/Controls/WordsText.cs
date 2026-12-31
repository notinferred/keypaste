using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Keypaste.Access;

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

    static WordsText()
    {
        StrongProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());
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

    protected override Type StyleKeyOverride => typeof(TextBlock);

    private void Draw()
    {
        var words = Words ?? [];
        InlineCollection runs = [];

        foreach (var (index, word) in words.Index())
        {
            var isApart = SetsNamesApart && index > 0 && words[index - 1].IsName && word.Text is [' ', ..];
            var text = isApart ? "  " + word.Text : word.StaysWithName ? word.Text.Replace(' ', '\u00A0') : word.Text;

            if (!word.IsName && Strong.Length > 0 && text.IndexOf(Strong, StringComparison.Ordinal) is var at and >= 0)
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

        Inlines = runs;
        AutomationProperties.SetName(this, Word.Join(words));

        void Add(string text, string look)
        {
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
