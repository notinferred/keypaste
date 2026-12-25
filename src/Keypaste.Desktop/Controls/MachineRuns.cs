using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Sets what is machine-readable inside a sentence in the system's monospace, and the part that stands out in the ink, as runs of the same text.
/// </summary>
/// <remarks>
/// <see cref="InTextProperty"/> finds what has a machine's shape, for sentences that come from core and the system: a path, a flag, a scope, a tag or a
/// keypaste command. <see cref="WordsProperty"/> names what has no such shape: a key, an item's path or a command with arguments, each set where it first
/// appears as a whole word outside the longer ones. <see cref="TextBlock.Text"/> keeps the whole sentence, which is what a screen reader and a test read.
/// </remarks>
internal sealed partial class MachineRuns : AvaloniaObject
{
    public static readonly AttachedProperty<bool> InTextProperty =
        AvaloniaProperty.RegisterAttached<MachineRuns, TextBlock, bool>("InText");

    /// <summary>The words, separated by <c>|</c>. A word that itself holds one is set in its parts, the bar staying sans.</summary>
    public static readonly AttachedProperty<string?> WordsProperty =
        AvaloniaProperty.RegisterAttached<MachineRuns, TextBlock, string?>("Words");

    /// <summary>The part of the sentence that stands out in the ink, such as the address a link was sent to; the rest keeps the block's colour.</summary>
    public static readonly AttachedProperty<string?> InkProperty =
        AvaloniaProperty.RegisterAttached<MachineRuns, TextBlock, string?>("Ink");

    /// <summary>The weight of <see cref="InkProperty"/>'s part, the block's own unless set.</summary>
    public static readonly AttachedProperty<FontWeight?> InkWeightProperty =
        AvaloniaProperty.RegisterAttached<MachineRuns, TextBlock, FontWeight?>("InkWeight");

    static MachineRuns()
    {
        InkProperty.Changed.AddClassHandler<TextBlock>((block, _) => Split(block));
        InkWeightProperty.Changed.AddClassHandler<TextBlock>((block, _) => Split(block));
        InTextProperty.Changed.AddClassHandler<TextBlock>((block, _) => Split(block));
        WordsProperty.Changed.AddClassHandler<TextBlock>((block, _) => Split(block));
        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((block, _) => Split(block));
    }

    private MachineRuns()
    {
    }

    public static bool GetInText(TextBlock block) => block.GetValue(InTextProperty);

    public static void SetInText(TextBlock block, bool value) => block.SetValue(InTextProperty, value);

    public static string? GetWords(TextBlock block) => block.GetValue(WordsProperty);

    public static void SetWords(TextBlock block, string? value) => block.SetValue(WordsProperty, value);

    public static string? GetInk(TextBlock block) => block.GetValue(InkProperty);

    public static void SetInk(TextBlock block, string? value) => block.SetValue(InkProperty, value);

    public static FontWeight? GetInkWeight(TextBlock block) => block.GetValue(InkWeightProperty);

    public static void SetInkWeight(TextBlock block, FontWeight? value) => block.SetValue(InkWeightProperty, value);

    /// <summary>
    /// A path from the root, the home or a drive, a flag, a scope, a tag or a keypaste command, without the punctuation that ends a sentence. A space stays in
    /// a path when what follows it goes on being one: it holds a separator or ends in a file's extension (Application Support/Claude, my vault.kdbx).
    /// </summary>
    [GeneratedRegex(@"(?<![\w/.~:\\-])(?:(?:~?/|~\\|[A-Za-z]:\\)(?:[^\s,;]|(?<![.:)]) (?=[^\s,;]*[/\\]|[^\s,;/\\]+\.[A-Za-z0-9]{1,8}\b))*[^\s,;.:)]|(?:read:|env:|tag:|--[a-z])[^\s,;]*[^\s,;.:)]|keypaste (?:mcp|run|log verify)\b)")]
    private static partial Regex Machine();

    /// <summary>A flag, which a word joiner after each hyphen keeps on one line; a line may otherwise end at <c>--</c>.</summary>
    [GeneratedRegex(@"(?<!\S)--\S+", RegexOptions.CultureInvariant)]
    private static partial Regex Flag();

    private static void Split(TextBlock block)
    {
        var words = GetWords(block);

        var ink = GetInk(block);

        if (!GetInText(block) && string.IsNullOrEmpty(words) && string.IsNullOrEmpty(ink))
        {
            return;
        }

        var text = block.Text ?? string.Empty;
        var found = (GetInText(block) ? Machine().Matches(text).Select(match => (match.Index, match.Length)) : [])
            .Concat(Named(text, words))
            .OrderBy(span => span.Index)
            .ThenByDescending(span => span.Length)
            .ToList();

        var inkFrom = string.IsNullOrEmpty(ink) ? -1 : text.LastIndexOf(ink, StringComparison.Ordinal);
        var inkTo = inkFrom < 0 ? -1 : inkFrom + ink!.Length;

        if (found.Count == 0 && inkFrom < 0)
        {
            block.Inlines = null;
            return;
        }

        var mono = Application.Current?.FindResource("KpMono") as FontFamily;
        var runs = new InlineCollection();
        var at = 0;

        foreach (var (index, length) in found)
        {
            if (index < at)
            {
                continue;
            }

            if (index > at)
            {
                Add(at, index, null);
            }

            Add(index, index + length, mono ?? FontFamily.Default);
            at = index + length;
        }

        if (at < text.Length)
        {
            Add(at, text.Length, null);
        }

        block.Inlines = runs;

        // One run for each stretch in one family, in or out of the ink's part.
        void Add(int from, int to, FontFamily? family)
        {
            foreach (var (start, end) in new[] { (from, Math.Min(to, inkFrom)), (Math.Max(from, inkFrom), Math.Min(to, inkTo)), (Math.Max(from, inkTo), to) })
            {
                if (start >= end)
                {
                    continue;
                }

                var stretch = text[start..end];
                var run = new Run(family is null ? stretch : Flag().Replace(stretch, flag => flag.Value.Replace("-", "-\u2060", StringComparison.Ordinal)));

                if (family is not null)
                {
                    run.FontFamily = family;
                }

                if (start >= inkFrom && end <= inkTo && inkFrom >= 0)
                {
                    run.Bind(TextElement.ForegroundProperty, block.GetResourceObservable("KpInk"));

                    if (GetInkWeight(block) is { } weight)
                    {
                        run.FontWeight = weight;
                    }
                }

                runs.Add(run);
            }
        }
    }

    private static List<(int Index, int Length)> Named(string text, string? words)
    {
        List<(int Index, int Length)> found = [];

        foreach (var word in (words ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(word => word.Length))
        {
            if (Regex.Matches(text, $@"(?<![\w]){Regex.Escape(word)}(?![\w])", RegexOptions.CultureInvariant)
                .FirstOrDefault(match => !found.Exists(longer => match.Index >= longer.Index && match.Index < longer.Index + longer.Length)) is { } first)
            {
                found.Add((first.Index, first.Length));
            }
        }

        return found;
    }
}
