using System.Globalization;

namespace Keypaste.Core.Agents;

/// <summary>A row of a card's second step.</summary>
public enum YesPart
{
    /// <summary>What it covers.</summary>
    Covers = 0,

    /// <summary>What else it covers, a switch.</summary>
    Also = 1,

    /// <summary>Whether it covers private keys and passkeys, a switch.</summary>
    PrivateKeys = 2,

    /// <summary>The answer it changes, for a suggested setting.</summary>
    Answer = 3,

    /// <summary>Who it is for.</summary>
    For = 4,

    /// <summary>When it ends.</summary>
    Until = 5,
}

/// <summary>One row of a card's second step.</summary>
/// <param name="Part">Which it is.</param>
/// <param name="Label">Its heading.</param>
/// <param name="Value">What it says; nothing for a switch.</param>
/// <param name="IsOn">Whether the switch is on, or null for a row that isn't one.</param>
public sealed record YesRow(YesPart Part, string Label, IReadOnlyList<Word> Value, bool? IsOn = null)
{
    /// <summary>What a switch is about.</summary>
    public AccessActions Action { get; init; }

    /// <summary>The answer it is about, for the row that is one, or null.</summary>
    public AccessRule? Answer { get; init; }

    /// <summary>What it said until now, for the answer a suggested setting changes, or nothing.</summary>
    public string Was { get; init; } = string.Empty;

    /// <summary>What isn't covered inside it, or nothing.</summary>
    public string Except { get; init; } = string.Empty;
}

/// <summary>What a yes covers in words, read from the sentences it writes and never from the choices that made them.</summary>
public static class YesWords
{
    /// <summary>The rows of the card's second step.</summary>
    /// <param name="terms">What the yes comes to.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<YesRow> Rows(YesTerms terms, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(terms);

        var (first, ask) = (terms.Sentences[0], terms.Yes.Ask);
        List<YesRow> rows = [new YesRow(YesPart.Covers, SettingWords.Action(first.Actions & ask.Lasting), Covers(terms)) { Except = Except(terms.Still) }];

        if (ask.For == AskedFor.Setting)
        {
            rows.Add(new YesRow(YesPart.Answer, "Answer", [new Word(SettingWords.Answer(first.Answer))]) { Answer = first.Answer, Was = terms.Was is { } was && was != first.Answer ? SettingWords.Answer(was) : string.Empty });
        }

        rows.AddRange(terms.Switches.Select(action => new YesRow(YesPart.Also, SettingWords.Action(action), [], first.Actions.HasFlag(action)) { Action = action }));

        if (terms.OffersPrivateKeys)
        {
            rows.Add(new YesRow(YesPart.PrivateKeys, SettingWords.PrivateKeys, [], terms.Sentences.Any(sentence => sentence.Kind is not null && sentence.Place == first.Place && first.Kind is null)));
        }

        rows.Add(new YesRow(YesPart.For, "For", For(first.Who, ask.Agent)));
        rows.Add(new YesRow(YesPart.Until, "Until", [new Word(SettingWords.Until(first.End, now))]));
        return rows;
    }

    /// <summary>The line Activity gets when it is given, which says all the rows do.</summary>
    /// <param name="terms">What the yes comes to.</param>
    /// <param name="now">The time, whose offset is the person's.</param>
    /// <returns>The line.</returns>
    public static IReadOnlyList<Word> Logged(YesTerms terms, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(terms);

        var rows = Rows(terms, now);
        List<Word> line = [.. rows.Single(row => row.Part == YesPart.For).Value, new Word(terms.Sentences[0].Answer switch { AccessRule.Block => " can never: ", AccessRule.Ask => " asks to: ", _ => " can without asking: " })];
        var covers = rows[0];
        line.Add(new Word($"{Lower(covers.Label)} "));
        line.AddRange(covers.Value.Select((word, index) => index == 0 && !word.IsName ? new Word(Lower(word.Text)) : word));

        if (covers.Except.Length > 0)
        {
            line.Add(new Word($", {covers.Except}"));
        }

        line.AddRange(rows.Where(row => row.IsOn is not null).Select(row => new Word($", {Lower(row.Label)} {(row.IsOn == true ? "too" : "still asks")}")));
        line.Add(new Word($"; until {rows.Single(row => row.Part == YesPart.Until).Value[0].Text}"));
        return line;
    }

    /// <summary>A size as the menu offers it, with <paramref name="terms"/> what it would come to.</summary>
    /// <param name="terms">What a yes of that size comes to.</param>
    /// <returns>The words.</returns>
    public static IReadOnlyList<Word> Choice(YesTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return terms.Yes.Size == YesSize.Key
            ? [new Word((terms.Yes.Ask.Lasting == AccessActions.Edit, terms.Yes.Ask.Keys.Count) switch { (true, _) => "This item only", (_, 1) => "This key only", _ => "These keys only" })]
            : SettingWords.Place(terms.Sentences[0].Place);
    }

    /// <summary>Who a yes is for.</summary>
    internal static IReadOnlyList<Word> For(Who who, string agent) => [new Word(who.Kind == AskerKind.AllAgents ? "All agents" : AskWords.AgentName(agent))];

    private static IReadOnlyList<Word> Covers(YesTerms terms)
    {
        var ask = terms.Yes.Ask;
        var asked = terms.Sentences.TakeWhile(sentence => sentence.Actions.HasFlag(ask.Lasting) && sentence.Answer == terms.Yes.Answer);

        if (terms.Sentences[0].Place.Item is not null)
        {
            return AskWords.Names([.. asked.Select(sentence => NameOf(ask, sentence.Place))], AskWords.LineLength);
        }

        var place = terms.Sentences[0].Place;
        var words = SettingWords.Place(place);
        return (ask.Lasting, place.Names) switch
        {
            (AccessActions.Use or AccessActions.Read, { Stage: not null }) => [.. words, new Word(" keys")],
            (AccessActions.Edit, { Stage: null }) => [words[0]],
            _ => words,
        };
    }

    private static string NameOf(AgentAsk ask, AccessPlace place)
    {
        var key = ask.Keys.First(key => string.Equals(key.Item, place.Item, StringComparison.OrdinalIgnoreCase) && (place.Field is null || place.Field == key.Field));
        return ask.In is null || place.Field is null ? key.Title : key.Name;
    }

    private static string Except(IReadOnlyList<AskedPlace> still) => still.Count switch
    {
        0 => string.Empty,
        1 => $"except {ShownName.Of(still[0].Project)} {ShownName.Of(still[0].Environment)}",
        _ => $"except {still.Count.ToString(CultureInfo.InvariantCulture)} environments",
    };

    private static string Lower(string text) => text.Length == 0 ? text : string.Concat(char.ToLowerInvariant(text[0]).ToString(), text.AsSpan(1));
}
