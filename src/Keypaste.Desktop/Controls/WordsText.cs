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

    static WordsText() => WordsProperty.Changed.AddClassHandler<WordsText>((line, _) => line.Draw());

    /// <summary>The words.</summary>
    internal IReadOnlyList<Word>? Words
    {
        get => GetValue(WordsProperty);
        set => SetValue(WordsProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    private void Draw()
    {
        var words = Words ?? [];
        InlineCollection runs = [];

        foreach (var word in words)
        {
            Run run = new(word.Text);
            run.Classes.Set("mono", word.IsName);
            runs.Add(run);
        }

        Inlines = runs;
        AutomationProperties.SetName(this, Word.Join(words));
    }
}
