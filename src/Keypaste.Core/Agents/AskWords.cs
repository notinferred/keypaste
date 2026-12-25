using System.Globalization;
using Keypaste.Core.Requests;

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
/// <param name="Label">What it is, or the key it is about.</param>
/// <param name="Text">The fact.</param>
/// <param name="IsKey">Whether the label is a key's name.</param>
public sealed record AskFact(string Label, IReadOnlyList<Word> Text, bool IsKey = false);

/// <summary>What a request's card says before it is answered, made from the request alone.</summary>
/// <param name="Question">What it asks.</param>
/// <param name="Lines">What for, at most two lines.</param>
/// <param name="Hint">Who sees the value.</param>
/// <param name="HintText">The same in words.</param>
/// <param name="Reason">The agent's words, which nothing checks.</param>
/// <param name="Warning">What a command's keys change besides being used, or nothing.</param>
/// <param name="Facts">What is behind Details.</param>
/// <param name="IsCut">Whether a line leaves out part of what a yes covers, so Details is open from the start.</param>
public sealed record AskWords(string Question, IReadOnlyList<IReadOnlyList<Word>> Lines, AskHint Hint, string HintText, string Reason, IReadOnlyList<Word> Warning, IReadOnlyList<AskFact> Facts, bool IsCut)
{
    /// <summary>The most characters a line has room for in the monospace.</summary>
    internal const int LineLength = 42;

    private const int _agentLength = 24;
    private const int _projectLength = 24;
    private const int _environmentLength = 16;
    private const int _shortest = 12;

    // Two places in a question, which has two lines for all of it.
    private const int _bothLength = 62;
    private const int _shortProjectLength = 16;
    private const int _reasonLength = 2000;

    /// <summary>What a request's card says.</summary>
    /// <param name="ask">The request.</param>
    /// <returns>The words.</returns>
    public static AskWords Of(AgentAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var agent = AgentName(ask.Agent);
        var what = DisplayTextSanitizer.SanitizeWhole(ask.What).Replace('\n', ' ').Replace('\t', ' ').Trim();
        IReadOnlyList<Word> run = ask.For == AskedFor.WebCall ? [new Word("To call "), Name(what)] : [new Word("To run "), Name(what)];
        IReadOnlyList<Word> names = Names([.. ask.Keys.Select(NameOf)], LineLength);
        var key = ask.Keys.Count > 0 ? ask.Keys[0] : new AskedKey(string.Empty, string.Empty, null, RequestSubject.OfField("password"), new RuledType(FieldType.Secret));
        var (hint, hintText) = HintOf(ask, agent);

        (string Question, IReadOnlyList<IReadOnlyList<Word>> Lines) said = ask.For switch
        {
            AskedFor.Command or AskedFor.WebCall => (UseOf(ask, key), IsOneFile(ask) ? [run, [new Word("with "), .. Beside(NameOf(key), " from ", At(ask, key), LineLength - 5)]] : ask.IsMixed ? [run] : [run, [new Word("with "), .. names]]),
            AskedFor.Read when ask.Keys.Count > 1 => (string.Create(CultureInfo.InvariantCulture, $"Show {agent} these {ask.Keys.Count} values?"), [names, [new Word("They go into the conversation.")]]),
            AskedFor.Read => ($"Show {agent} this {(IsOneFile(ask) ? "file" : "value")}?", [Beside(NameOf(key), " from ", At(ask, key)), [new Word("It goes into the conversation.")]]),
            AskedFor.Make => ($"Make {ShownName.Of(key.Name)}?", [[new Word("in "), .. At(ask, key)]]),
            AskedFor.Add => ($"Add {ShownName.Of(key.Name)}", [[new Word("to "), .. At(ask, key)]]),
            AskedFor.Save when ask.IsOverAKey => ($"Replace {ShownName.Of(key.Name)}?", [[new Word("in "), .. At(ask, key)]]),
            AskedFor.Save => ($"Save {ShownName.Of(key.Name)}?", [[new Word("to "), .. At(ask, key)]]),
            AskedFor.Rename => ("Rename this item?", [Renamed(key.Title, what), [new Word("in "), .. Within(ask, key)]]),
            AskedFor.Edit => ("Edit this item?", [Beside(key.Title, " in ", Within(ask, key)), [Name(what)]]),
            AskedFor.Trash => ("Move this item to Trash?", [[Name(key.Title, LineLength)], [new Word("in "), .. Within(ask, key)]]),
            AskedFor.DeleteForever => ("Delete this item forever?", [[Name(key.Title, LineLength)], [new Word("You can’t get it back.")]]),
            AskedFor.Expire => ($"Mark {ShownName.Of(key.Name)} as expired{(ask.Expires is { } day ? $" on {day.ToString(day.Year == ask.At.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture)}" : string.Empty)}?", [[new Word("in "), .. At(ask, key)]]),
            AskedFor.MoveIn => ($"Move {ShownName.Of(key.Title)} into {AtText(ask)}?", [[new Word($"{agent} could then use it without asking.")]]),
            AskedFor.Replace => ($"Switch to the new {ShownName.Of(key.Name)}?", [[new Word("in "), .. At(ask, key)]]),
            AskedFor.Setting => ("Change a setting?", []),
            _ => ("Which one should it use?", []),
        };

        var isLeftOut = IsLeftOut(ask, what, said.Question, said.Lines);
        return new AskWords(said.Question, said.Lines, hint, hintText, ShownReason(ask.Reason), WarningOf(ask), FactsOf(ask, what, said.Question, said.Lines), isLeftOut);
    }

    /// <summary>What an agent is called: the name keypaste knows its tool by, or the one it gave itself, which is never taken for keypaste's.</summary>
    /// <param name="agent">The name.</param>
    /// <returns>The name as shown.</returns>
    public static string AgentName(string agent) => string.IsNullOrWhiteSpace(agent) ? "An agent" : ShownName.OfAgent(agent, _agentLength);

    /// <summary>The place a request is about in a question, such as <c>shopfront dev</c>.</summary>
    internal static string AtText(AgentAsk ask) => ask.Places switch
    {
        [] => "your vault",
        [var one, var other] when Both(one, other, _projectLength, _environmentLength) is var both => both.Length <= _bothLength ? both : Both(one, other, _shortProjectLength, _shortest),
        [var at, ..] => $"{ShownName.Of(at.Project, _projectLength)} {ShownName.Of(at.Environment)}",
    };

    // What the two have in common is said once.
    private static string Both(AskedPlace one, AskedPlace other, int project, int environment)
    {
        var (first, second) = (ShownName.Of(one.Project, project), ShownName.Of(other.Project, project));
        var (at, otherAt) = (ShownName.Of(one.Environment, environment), ShownName.Of(other.Environment, environment));
        return one.ProjectId == other.ProjectId ? $"{first} {at} and {otherAt}"
            : one.Environment == other.Environment ? $"{first} and {second} {at}"
            : $"{first} {at} and {second} {otherAt}";
    }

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
    private static IReadOnlyList<Word> Beside(string name, string join, IReadOnlyList<Word> place, int room = LineLength) =>
        [Name(name, Math.Max(_shortest, room - place.Sum(word => word.Text.Length))), new Word(join), .. place];

    // Each name takes what the other leaves of the line, and half of it when both are long.
    private static IReadOnlyList<Word> Renamed(string name, string to)
    {
        const int room = LineLength - 4;
        return [Name(name, Math.Max(room / 2, room - to.Length)), new Word(" to "), Name(to, Math.Max(room / 2, room - name.Length))];
    }

    // A key that is released only by naming it is asked for by its own name, since its environment says nothing of it.
    private static string UseOf(AgentAsk ask, AskedKey key) => ask switch
    {
        _ when IsOneFile(ask) => "Use this file?",
        { IsMixed: true } when ask.Keys.All(each => ask.PlaceOf(each) is not null) => ask.Places.DistinctBy(at => at.ProjectId, StringComparer.Ordinal).Count() is > 1 and var projects
            ? string.Create(CultureInfo.InvariantCulture, $"Use keys from {projects} projects?")
            : string.Create(CultureInfo.InvariantCulture, $"Use keys from {ask.Places.Count} environments?"),
        { Places.Count: > 0, IsMixed: false } when !ask.Keys.Any(each => each.Kind.NamedOnly) => $"Use your {AtText(ask)} keys?",
        { Keys.Count: 1 } => $"Use your {ShownName.Of(key.Title)}?",
        _ => string.Create(CultureInfo.InvariantCulture, $"Use these {ask.Keys.Count} keys?"),
    };

    private static bool IsOneFile(AgentAsk ask) => ask.Keys is [{ Field.IsAttachment: true }];

    // A file goes by its own name and not by that of the variable a command gets it in.
    private static string NameOf(AskedKey key) => key.Field.IsAttachment ? key.Field.Name : key.Name;

    private static IReadOnlyList<Word> WarningOf(AgentAsk ask)
    {
        List<string> changing = ask.For == AskedFor.Command ? [.. ask.Keys.Select(key => key.Name).Where(RunRequestRules.ChangesHowProgramsStart)] : [];
        return changing.Count == 0 ? [] : [.. Names(changing, LineLength), new Word(changing.Count == 1 ? " changes how programs start" : " change how programs start")];
    }

    private static IReadOnlyList<Word> At(AgentAsk ask, AskedKey key) => ask.PlaceOf(key) is { } at
        ? [new Word(ShownName.Of(at.Project, _projectLength), IsName: true), new Word($" {ShownName.Of(at.Environment, _environmentLength)}")]
        : Within(ask, key);

    private static IReadOnlyList<Word> Within(AgentAsk ask, AskedKey key) => ask.PlaceOf(key) is { } at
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
            AskedFor.Command or AskedFor.WebCall => ask.Keys.Select(NameOf).Append(what),
            AskedFor.Read => ask.Keys.Select(NameOf),
            AskedFor.Rename or AskedFor.Edit => ask.Keys.Select(key => key.Title).Append(what),
            AskedFor.Trash or AskedFor.DeleteForever => ask.Keys.Select(key => key.Title),
            _ => [],
        };
        return names.Any(name => !shown.Contains(name)) || lines.SelectMany(line => line).Select(word => word.Text).Append(question).Any(text => text.Contains('…', StringComparison.Ordinal));
    }

    // A command's say what its card doesn't: whatever was cut, which item a key is and where when the card can't, and the folder it runs in.
    private static List<AskFact> FactsOf(AgentAsk ask, string what, string question, IReadOnlyList<IReadOnlyList<Word>> lines)
    {
        List<AskFact> facts = [];
        var isPick = ask.For == AskedFor.Pick;

        if (ask.For == AskedFor.Command)
        {
            var isWhole = lines[0].Any(word => word.IsName && string.Equals(word.Text, what, StringComparison.Ordinal));
            var saysWhere = IsOneFile(ask) || (ask.Places.Count == 1 ? !ask.Keys.Any(key => key.Kind.NamedOnly) : ask.Places.Count == 0 && ask.Keys.All(key => key.Where.Length == 0));
            var saysKeys = saysWhere && !IsLeftOut(ask with { What = string.Empty }, string.Empty, question, [.. lines.Skip(1), [new Word(string.Empty, IsName: true)]])
                && ask.Keys.All(key => string.Equals(NameOf(key), key.Title, StringComparison.Ordinal));
            Add("Command", isWhole ? string.Empty : what, isName: true);
            facts.AddRange(saysKeys ? [] : ask.Keys.Select(OfKey));
            Add("Folder", ask.Folder, isName: true);
            Add("Agent", AgentName(ask.Agent).Contains('…', StringComparison.Ordinal) ? ask.Agent : string.Empty, isName: false);
            return facts;
        }

        Add(ask.For switch { AskedFor.WebCall => "Request", AskedFor.Rename => "New name", _ => "Change" }, what, isName: true);

        if (isPick)
        {
            // Values of one key are told apart by their places, which a row may cut.
            facts.AddRange(ask.Keys.Count > 1 && ask.Keys.Select(each => each.Name).Distinct(StringComparer.Ordinal).Count() == 1 ? ask.Keys.Select(OfKey) : []);
        }
        else
        {
            facts.AddRange(ask.Keys.Count > 1 ? ask.Keys.Select(OfKey) : []);
            Add("Key", ask.Keys is [var key] ? NameOf(key) : string.Empty, isName: true);
            Add("Item", string.Join('\n', ask.Keys.Select(each => Line(each.Title)).Distinct(StringComparer.Ordinal)), isName: false);
        }

        if (ask.Places is [var at])
        {
            facts.Add(new AskFact("Project", Whole(at)));
        }

        Add("Kept in", !isPick && ask is { Places.Count: 0, Keys: [var held] } ? held.Where : string.Empty, isName: true);
        Add("Agent", ask.Who.Name ?? "It has no name of its own", isName: false);
        return facts;

        static string Line(string text) => DisplayTextSanitizer.SanitizeWhole(text).Replace('\n', ' ').Replace('\t', ' ');

        static IReadOnlyList<Word> Whole(AskedPlace at) => [new Word(Line(at.Project), IsName: true), new Word($" {Line(at.Environment)}")];

        AskFact OfKey(AskedKey key)
        {
            IReadOnlyList<Word> place = ask.PlaceOf(key) is { } at ? Whole(at) : key.Where.Length > 0 ? [new Word(Line(key.Where), IsName: true)] : [new Word("your vault")];
            return new(Line(NameOf(key)), string.Equals(NameOf(key), key.Title, StringComparison.Ordinal) ? place : [new Word(Line(key.Title), IsName: true), new Word(" in "), .. place], IsKey: true);
        }

        void Add(string label, string text, bool isName)
        {
            if (text.Length > 0)
            {
                facts.Add(new AskFact(label, [new Word(string.Join('\n', text.Split('\n').Select(Line)), isName)]));
            }
        }
    }
}
