using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>What a search found a row by, such as "fields Region code, Region", and where its words lie in it.</summary>
/// <param name="Text">The words the row says; empty when there is nothing to say.</param>
/// <param name="Marks">Where the search found its words in <paramref name="Text"/>, in order.</param>
internal sealed record FoundReason(string Text, IReadOnlyList<TextSpan> Marks)
{
    private const string _between = ", ";

    internal static FoundReason None { get; } = new(string.Empty, []);

    /// <summary>A sentence ending in the names it lists, each marked at its own place, whatever another name or the sentence's own words spell.</summary>
    /// <param name="sentence">Writes the names, joined by commas, at the sentence's end.</param>
    /// <param name="names">Each name as drawn, and where the search found its words in it.</param>
    internal static FoundReason Naming(Func<IReadOnlyList<string>, string> sentence, IReadOnlyList<(string Name, IReadOnlyList<TextSpan> Spans)> names)
    {
        if (names.Count == 0)
        {
            return None;
        }

        var listed = Joined([.. names.Select(name => new FoundReason(name.Name, name.Spans))]);
        var text = sentence([.. names.Select(name => name.Name)]);
        return new(text, [.. Moved(listed.Marks, text.LastIndexOf(listed.Text, StringComparison.Ordinal))]);
    }

    /// <summary>Several reasons as one, those with nothing to say left out.</summary>
    /// <param name="reasons">The reasons, in the order they are said.</param>
    internal static FoundReason Joined(IReadOnlyList<FoundReason> reasons)
    {
        List<TextSpan> marks = [];
        var at = 0;
        var said = reasons.Where(reason => reason.Text.Length > 0).ToList();

        foreach (var reason in said)
        {
            marks.AddRange(Moved(reason.Marks, at));
            at += reason.Text.Length + _between.Length;
        }

        return new(string.Join(_between, said.Select(reason => reason.Text)), marks);
    }

    private static IEnumerable<TextSpan> Moved(IReadOnlyList<TextSpan> marks, int by) => marks.Select(mark => mark with { Start = mark.Start + by });
}
