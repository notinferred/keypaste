using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Keypaste.Core.Agents;

namespace Keypaste.Desktop.Controls;

/// <summary>A line of keypaste's words with the names in it drawn apart, in the monospace, and read out as one line.</summary>
internal sealed class WordsText : TextBlock
{
    internal static readonly StyledProperty<IReadOnlyList<Word>?> WordsProperty =
        AvaloniaProperty.Register<WordsText, IReadOnlyList<Word>?>(nameof(Words));

    internal static readonly StyledProperty<bool> SetsNamesApartProperty =
        AvaloniaProperty.Register<WordsText, bool>(nameof(SetsNamesApart));

    static WordsText()
    {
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

    protected override Type StyleKeyOverride => typeof(TextBlock);

    private void Draw()
    {
        var words = Words ?? [];
        InlineCollection runs = [];

        foreach (var (index, word) in words.Index())
        {
            var isApart = SetsNamesApart && index > 0 && words[index - 1].IsName && word.Text is [' ', ..];
            Run run = new(isApart ? "  " + word.Text : word.StaysWithName ? word.Text.Replace(' ', '\u00A0') : word.Text);
            run.Classes.Set("mono", word.IsName);
            runs.Add(run);
        }

        Inlines = runs;
        AutomationProperties.SetName(this, Word.Join(words));
    }
}
