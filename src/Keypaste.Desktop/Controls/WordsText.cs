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

    internal static readonly StyledProperty<double> NameRoomProperty =
        AvaloniaProperty.Register<WordsText, double>(nameof(NameRoom));

    static WordsText()
    {
        WordsProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());
        NameRoomProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());
    }

    /// <summary>The words.</summary>
    internal IReadOnlyList<Word>? Words
    {
        get => GetValue(WordsProperty);
        set => SetValue(WordsProperty, value);
    }

    /// <summary>How much more than a space stands between a name and a word after it, as a project and its environment stand apart in a row.</summary>
    internal double NameRoom
    {
        get => GetValue(NameRoomProperty);
        set => SetValue(NameRoomProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    private void Draw()
    {
        var words = Words ?? [];
        InlineCollection runs = [];

        foreach (var (index, word) in words.Index())
        {
            var text = word.Text;

            if (NameRoom > 0 && index > 0 && words[index - 1].IsName && text is [' ', ..])
            {
                runs.Add(new Run(" ") { LetterSpacing = NameRoom });
                text = text[1..];
            }

            Run run = new(text);
            run.Classes.Set("mono", word.IsName);
            runs.Add(run);
        }

        Inlines = runs;
        AutomationProperties.SetName(this, Word.Join(words));
    }
}
