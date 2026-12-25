using System.Globalization;

namespace Keypaste.Core.Agents;

/// <summary>The quiet line that says who sees a new value, by its icon.</summary>
public enum AskHint
{
    /// <summary>There is none.</summary>
    None = 0,

    /// <summary>The agent isn't shown it.</summary>
    NotShown = 1,

    /// <summary>The agent sent it, so it knows it.</summary>
    SentByAgent = 2,

    /// <summary>A service issues it.</summary>
    IssuedBy = 3,
}

/// <summary>A fact behind Details, each whole.</summary>
/// <param name="Label">What it is.</param>
/// <param name="Text">The fact.</param>
/// <param name="IsName">Whether it is a name, a command or an address.</param>
public sealed record AskFact(string Label, string Text, bool IsName);

/// <summary>What a request's card says before it is answered, made from the request alone.</summary>
/// <param name="Question">What it asks.</param>
/// <param name="Lines">What for, at most two lines.</param>
/// <param name="Hint">Who sees the value.</param>
/// <param name="HintText">The same in words.</param>
/// <param name="Reason">The agent's words, which nothing checks.</param>
/// <param name="Facts">What is behind Details.</param>
/// <param name="IsCut">Whether a line leaves out part of what a yes covers, so Details is open from the start.</param>
public sealed record AskWords(string Question, IReadOnlyList<IReadOnlyList<Word>> Lines, AskHint Hint, string HintText, string Reason, IReadOnlyList<AskFact> Facts, bool IsCut)
{
    /// <summary>The most characters a line has room for in the monospace.</summary>
    internal const int LineLength = 42;

    private const int _agentLength = 24;
    private const int _projectLength = 24;
    private const int _environmentLength = 16;
    private const int _shortest = 12;
    private const int _reasonLength = 2000;

    /// <summary>What a request's card says.</summary>
    /// <param name="ask">The request.</param>
    /// <returns>The words.</returns>
    public static AskWords Of(AgentAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var agent = AgentName(ask.Agent);
        var what = DisplayTextSanitizer.SanitizeWhole(ask.What).Replace('\n', ' ').Replace('\t', ' ').Trim();
        IReadOnlyList<Word> run = ask.For == AskedFor.WebRequest ? [new Word("To call "), Name(what)] : [new Word("To run "), Name(what)];
        IReadOnlyList<Word> with = [new Word("with "), .. Names([.. ask.Keys.Select(key => key.Name)], LineLength)];
        var key = ask.Keys.Count > 0 ? ask.Keys[0] : new AskedKey(string.Empty, string.Empty, null, RequestSubject.OfField("password"), new RuledType(FieldType.Secret));
        var (hint, hintText) = HintOf(ask, agent);

        (string Question, IReadOnlyList<IReadOnlyList<Word>> Lines) said = ask.For switch
        {
            AskedFor.Command or AskedFor.WebRequest => (UseOf(ask, key), [run, with]),
            AskedFor.Read => ($"Show {agent} this value?", [Beside(key.Name, " from ", At(ask, key)), [new Word("It goes into the conversation.")]]),
            AskedFor.Make => ($"Make {ShownName.Of(key.Name)}?", [[new Word("in "), .. At(ask, key)]]),
            AskedFor.Add => ($"Add {ShownName.Of(key.Name)}", [[new Word("to "), .. At(ask, key)]]),
            AskedFor.Save when ask.IsOverAKey => ($"Replace {ShownName.Of(key.Name)}?", [[new Word("in "), .. At(ask, key)]]),
            AskedFor.Save => ($"Save {ShownName.Of(key.Name)}?", [[new Word("to "), .. At(ask, key)]]),
            AskedFor.Rename => ("Rename this item?", [Renamed(key.Title, what), [new Word("in "), .. Within(ask, key)]]),
            AskedFor.Edit => ("Edit this item?", [Beside(key.Title, " in ", Within(ask, key)), [Name(what)]]),
            AskedFor.Trash => ("Move this item to Trash?", [Beside(key.Title, " in ", Within(ask, key))]),
            AskedFor.DeleteForever => ("Delete this item forever?", [Beside(key.Title, " in ", Within(ask, key)), [new Word("Nothing brings it back.")]]),
            AskedFor.MoveIn => ($"Move {ShownName.Of(key.Title)} into {AtText(ask)}?", [[new Word($"{agent} could then use it without asking.")]]),
            AskedFor.Replace => ($"Switch to the new {ShownName.Of(key.Name)}?", [[new Word("in "), .. At(ask, key)]]),
            AskedFor.Setting => ("Change a setting?", []),
            _ => ("Which one should it use?", []),
        };

        var facts = FactsOf(ask, what);
        return new AskWords(said.Question, said.Lines, hint, hintText, ShownReason(ask.Reason), facts, IsLeftOut(ask, what, said.Question, said.Lines));
    }

    /// <summary>What an agent is called: the name keypaste knows its tool by, or the one it gave itself, which is never taken for keypaste's.</summary>
    /// <param name="agent">The name.</param>
    /// <returns>The name as shown.</returns>
    public static string AgentName(string agent) => string.IsNullOrWhiteSpace(agent) ? "An agent" : ShownName.OfAgent(agent, _agentLength);

    /// <summary>The place a request is about in a question, such as <c>shopfront dev</c>.</summary>
    internal static string AtText(AgentAsk ask) => ask.In is { } at ? $"{ShownName.Of(at.Project, _projectLength)} {ShownName.Of(at.Environment)}" : "your vault";

    /// <summary>Names in a sentence, as many as the line has room for and then how many more, so a list is never cut without saying so.</summary>
    internal static IReadOnlyList<Word> Names(IReadOnlyList<string> names, int room)
    {
        List<string> shown = [];

        foreach (var name in names.Select(name => ShownName.Of(name)))
        {
            if (shown.Count == 3 || (shown.Count > 0 && shown.Sum(each => each.Length + 2) + name.Length > room - (names.Count > shown.Count + 1 ? 11 : 4)))
            {
                break;
            }

            shown.Add(name);
        }

        var more = names.Count - shown.Count;
        List<Word> words = [];

        for (var index = 0; index < shown.Count; index++)
        {
            if (index > 0)
            {
                words.Add(new Word(index == shown.Count - 1 && more == 0 ? " and " : ", "));
            }

            words.Add(new Word(shown[index], IsName: true));
        }

        if (more > 0)
        {
            words.Add(new Word(string.Create(CultureInfo.InvariantCulture, $" and {more} more")));
        }

        return words;
    }

    private static Word Name(string name, int room = LineLength - 6) => new(ShownName.Cut(name.Length == 0 ? "nothing" : DisplayTextSanitizer.SanitizeLine(name), room), IsName: true);

    // The place ends the line, so a long name gives way to it and never pushes it out of sight.
    private static IReadOnlyList<Word> Beside(string name, string join, IReadOnlyList<Word> place) =>
        [Name(name, Math.Max(_shortest, LineLength - place.Sum(word => word.Text.Length))), new Word(join), .. place];

    // Each name takes what the other leaves of the line, and half of it when both are long.
    private static IReadOnlyList<Word> Renamed(string name, string to)
    {
        const int room = LineLength - 4;
        return [Name(name, Math.Max(room / 2, room - to.Length)), new Word(" to "), Name(to, Math.Max(room / 2, room - name.Length))];
    }

    // A key that is released only by naming it is asked for by its own name, since its environment says nothing of it.
    private static string UseOf(AgentAsk ask, AskedKey key) => ask switch
    {
        { In: not null } when !ask.Keys.Any(each => each.Kind.NamedOnly) => $"Use your {AtText(ask)} keys?",
        { Keys.Count: 1 } => $"Use your {ShownName.Of(key.Title)}?",
        _ => string.Create(CultureInfo.InvariantCulture, $"Use these {ask.Keys.Count} keys?"),
    };

    private static IReadOnlyList<Word> At(AgentAsk ask, AskedKey key) => ask.In is { } at
        ? [new Word(ShownName.Of(at.Project, _projectLength), IsName: true), new Word($" {ShownName.Of(at.Environment, _environmentLength)}")]
        : Within(ask, key);

    private static IReadOnlyList<Word> Within(AgentAsk ask, AskedKey key) => ask.In is { } at
        ? [new Word(ShownName.Of(at.Project, _projectLength), IsName: true)]
        : [key.Where.Length > 0 ? new Word(ShownName.Of(key.Where), IsName: true) : new Word("your vault")];

    private static (AskHint, string) HintOf(AgentAsk ask, string agent) => ask switch
    {
        { For: AskedFor.Save } => (AskHint.SentByAgent, $"Sent by {agent}"),
        { For: AskedFor.Add, IssuedBy: { } service } => (AskHint.IssuedBy, $"{ShownName.Of(service)} issues this one"),

        // Another environment's value may have been shown before, so nothing is promised of it.
        { For: AskedFor.Add, AlsoIn: not null } => (AskHint.None, string.Empty),
        { For: AskedFor.Make or AskedFor.Add } => (AskHint.NotShown, $"Not shown to {agent}"),
        _ => (AskHint.None, string.Empty),
    };

    private static string ShownReason(string reason)
    {
        var line = DisplayTextSanitizer.SanitizeWhole(reason).Replace('\n', ' ').Replace('\t', ' ').Replace('“', '\'').Replace('”', '\'').Trim();
        return ShownName.Cut(line, _reasonLength);
    }

    private static bool IsLeftOut(AgentAsk ask, string what, string question, IReadOnlyList<IReadOnlyList<Word>> lines)
    {
        var shown = lines.SelectMany(line => line).Where(word => word.IsName).Select(word => word.Text).ToHashSet(StringComparer.Ordinal);
        var names = ask.For switch
        {
            AskedFor.Command or AskedFor.WebRequest => ask.Keys.Select(key => key.Name).Append(what),
            AskedFor.Rename or AskedFor.Edit => ask.Keys.Select(key => key.Title).Append(what),
            AskedFor.Trash or AskedFor.DeleteForever => ask.Keys.Select(key => key.Title),
            _ => [],
        };
        return names.Any(name => !shown.Contains(name)) || lines.SelectMany(line => line).Select(word => word.Text).Append(question).Any(text => text.Contains('…', StringComparison.Ordinal));
    }

    private static List<AskFact> FactsOf(AgentAsk ask, string what)
    {
        List<AskFact> facts = [];
        Add(ask.For switch { AskedFor.Command => "Command", AskedFor.WebRequest => "Request", AskedFor.Rename => "New name", _ => "Change" }, what, isName: true);
        Add(ask.Keys.Count == 1 ? "Key" : "Keys", ask.For == AskedFor.Pick ? string.Empty : string.Join('\n', ask.Keys.Select(key => Line(key.Name))), isName: true);
        Add("Item", ask.For == AskedFor.Pick ? string.Empty : string.Join('\n', ask.Keys.Select(key => Line(key.Title)).Distinct(StringComparer.Ordinal)), isName: false);
        Add("Project", ask.In is { } at ? $"{Line(at.Project)} {Line(at.Environment)}" : string.Empty, isName: true);
        Add("Agent", Line(ask.Who.Name ?? "It has no name of its own"), isName: false);
        return facts;

        static string Line(string text) => DisplayTextSanitizer.SanitizeWhole(text).Replace('\n', ' ').Replace('\t', ' ');

        void Add(string label, string text, bool isName)
        {
            if (text.Length > 0)
            {
                facts.Add(new AskFact(label, text, isName));
            }
        }
    }
}
